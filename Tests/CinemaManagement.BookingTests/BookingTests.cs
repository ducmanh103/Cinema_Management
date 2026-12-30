using System.Security.Claims;
using System.Text.Json;
using CinemaManagement.Areas.Admin.Controllers;
using CinemaManagement.Controllers;
using CinemaManagement.Data;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using S = CinemaManagement.Models.StatusConstants;

sealed class BookingTests(IServiceProvider services, TestEvents events, string signingKey)
{
    private readonly User customer = new() { Username = "customer1" };
    private readonly User other = new() { Username = "customer2" };
    private readonly User staff = new() { Username = "staff1" };
    private readonly User colleague = new() { Username = "staff2" };
    private readonly List<Showtime> shows = [];
    private int[] seats = [];

    public async Task RunAsync()
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
        var roles = await db.Roles.ToDictionaryAsync(r => r.RoleName, r => r.RoleId);
        customer.RoleId = other.RoleId = roles["Customer"];
        staff.RoleId = colleague.RoleId = roles["Staff"];
        db.Users.AddRange(customer, other, staff, colleague);
        var room = await db.Seats.Where(s => s.SeatType == "Standard").MinAsync(s => s.RoomId);
        seats = await db.Seats.Where(s => s.RoomId == room && s.SeatType == "Standard")
            .OrderBy(s => s.RowIndex).ThenBy(s => s.ColIndex).Take(2).Select(s => s.SeatId).ToArrayAsync();
        var movie = await db.Movies.MinAsync(m => m.MovieId);
        for (var i = 0; i < 9; i++)
            shows.Add(new Showtime { RoomId = room, MovieId = movie, StartTime = DateTime.UtcNow.AddDays(i + 2), Price = 90000 });
        db.Showtimes.AddRange(shows);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

        await CompeteForSeat(db, shows[0], pos: false);
        await CompeteForSeat(db, shows[1], pos: true);
        await ValidatePayment(db, shows[2]);
        await DuplicatePayments(db, shows[3], shows[4]);
        await ExpireAndResell(db, shows[5], shows[4]);
        await CheckIn(db, shows[6], shows[7]);
        await CleanupDuringPayment(db, shows[8]);
    }

    // Keep both requests in flight until PostgreSQL reports two distinct sessions
    // waiting for locks. This also exercises stale reads on an unprotected build.
    private static async Task<T[]> Race<T>(CinemaDbContext db, string table, Func<Task<T>> first, Func<Task<T>> second)
    {
        await using var blocker = await db.Database.BeginTransactionAsync();
        if (table == "Tickets")
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "Tickets" IN SHARE MODE""");
        else
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "Payments" IN SHARE MODE""");

        var requests = Task.WhenAll(first(), second());
        var waiting = 0;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        try
        {
            while (waiting < 2 && DateTime.UtcNow < deadline && !requests.IsCompleted)
            {
                await db.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()");
                waiting = await db.Database.SqlQueryRaw<int>("""
                    SELECT count(DISTINCT pid)::int AS "Value" FROM pg_locks
                    WHERE NOT granted AND pid IN (SELECT pid FROM pg_stat_activity WHERE datname = current_database())
                    """).SingleAsync();
                if (waiting < 2) await Task.Delay(20);
            }
        }
        finally
        {
            await blocker.RollbackAsync();
        }
        var results = await requests;
        Require(waiting == 2, "Both independent PostgreSQL sessions must overlap.");
        return results;
    }

    private async Task CompeteForSeat(CinemaDbContext db, Showtime show, bool pos)
    {
        async Task<bool> Attempt(User user, bool atCounter)
        {
            try
            {
                if (atCounter) await Sell(show);
                else await Hold(show, user);
                return true;
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Ghế "))
            {
                return false;
            }
        }
        var results = await Race(db, "Tickets", () => Attempt(customer, false), () => Attempt(other, pos));
        Require(results.Count(x => x) == 1, "G1 must have exactly one winner.");
        var winner = await ReadOrder(db, show);
        var sold = pos && results[1];
        Require(await db.Tickets.CountAsync(t => t.ShowtimeId == show.ShowtimeId) == 1 &&
            winner.UserId == (sold ? staff : results[0] ? customer : other).UserId &&
            winner.Status == (sold ? S.Order.Completed : S.Order.Pending) &&
            winner.Tickets.Single().Status == (sold ? S.Ticket.Booked : S.Ticket.Pending) &&
            winner.Payment!.Status == (sold ? S.Payment.Completed : S.Payment.Pending) &&
            winner.Payment.Amount == winner.TotalAmount, "G1 inconsistent seat or revenue.");
        Console.WriteLine($"PASS G1 online vs {(pos ? "POS" : "online")}");
    }

    private async Task ValidatePayment(CinemaDbContext db, Showtime show)
    {
        var hold = await Hold(show, customer);
        Require(hold.Amount > 0 && hold.Amount == (await ReadOrder(db, show)).Tickets.Single().UnitPrice,
            "T1 server price mismatch.");
        Require(await Callback(hold, invalidSignature: true) == "97", "T1 IPN signature.");
        Require(await Callback(hold, browser: true, invalidSignature: true) == "PaymentFail", "T1 Return signature.");
        Require(await Callback(hold, status: "02") == "99", "T1 inconsistent transaction status.");
        Require(await Callback(hold, transaction: "0") == "01", "T1 invalid transaction ID.");
        Require(await Callback(hold with { Amount = hold.Amount + 0.01m }) == "04", "T1 amount mismatch.");
        Require(await Callback(hold with { PaymentId = int.MaxValue }) == "01", "T1 unknown payment.");
        var pending = await ReadOrder(db, show);
        Require(pending.Status == S.Order.Pending && pending.Payment!.Status == S.Payment.Pending &&
            pending.Tickets.Single().Status == S.Ticket.Pending && !events.Emails.Contains(hold.OrderId),
            "T1 invalid callback issued a ticket.");
        Require(await Callback(hold) == "00", "T1 valid payment.");
        await AssertPaid(db, show, hold);
        Console.WriteLine("PASS T1 signature, amount, payment reference and valid payment");
    }

    private async Task DuplicatePayments(CinemaDbContext db, Showtime first, Showtime second)
    {
        var hold = await Hold(first, customer, twoSeats: true);
        var results = await Race(db, "Payments", () => Callback(hold), () => Callback(hold));
        Require(results.All(code => code == "00") && await Callback(hold, browser: true) == "PaymentSuccess",
            "T2 concurrent IPN before Return.");
        await AssertPaid(db, first, hold, 2);
        var redeemed = hold.TransactionId;
        hold = await Hold(second, customer);
        Require(await Callback(hold, transaction: redeemed) == "01" &&
            (await ReadOrder(db, second)).Status == S.Order.Pending, "T2 transaction reused on another order.");
        Require(await Callback(hold, browser: true) == "PaymentSuccess" &&
            await Callback(hold) == "00" && await Callback(hold) == "00", "T2 Return before IPN.");
        await AssertPaid(db, second, hold);
        Console.WriteLine("PASS T2 concurrent IPN, IPN before/after Return, repeated IPN");
    }

    private async Task<Reservation> ExpiredHold(CinemaDbContext db, Showtime show)
    {
        var hold = await Hold(show, customer);
        var past = DateTime.UtcNow.AddMinutes(-1);
        await db.BookingOrders.Where(o => o.BookingOrderId == hold.OrderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.HeldUntil, past));
        await db.Tickets.Where(t => t.BookingOrderId == hold.OrderId).ExecuteUpdateAsync(s => s.SetProperty(t => t.HeldUntil, past));
        return hold;
    }

    private async Task CleanupDuringPayment(CinemaDbContext db, Showtime show)
    {
        var hold = await ExpiredHold(db, show);
        var cleanup = services.GetRequiredService<PendingBookingCleanupService>();
        var results = await Race(db, "Payments",
            async () => { await cleanup.CleanupExpiredPendingBookingsAsync(); return true; },
            async () => await Callback(hold) == "00");
        Require(results[1], "G2 IPN not acknowledged during cleanup.");
        await AssertPaid(db, show, hold);
        Console.WriteLine("PASS G2/T2 payment during hold cleanup");
    }

    private async Task ExpireAndResell(CinemaDbContext db, Showtime show, Showtime paidShow)
    {
        var hold = await ExpiredHold(db, show);
        var paid = await ReadOrder(db, paidShow);
        await services.GetRequiredService<PendingBookingCleanupService>().CleanupExpiredPendingBookingsAsync();
        var expired = await ReadOrder(db, show);
        Require(expired.Status == S.Order.Expired && expired.Payment!.Status == S.Payment.Failed &&
            expired.Tickets.Single().Status == S.Ticket.Expired, "G2 expired hold still active.");
        await AssertPaid(db, paidShow, new(paid.BookingOrderId, paid.Payment!.PaymentId, paid.TotalAmount));
        var resale = await Hold(show, other);
        Require(await Callback(resale) == "00", "G2 resale.");
        Require(await Callback(hold) == "00" && await Callback(hold) == "00", "T2 late IPN acknowledgment.");
        var conflict = await db.BookingOrders.Include(o => o.Payment).Include(o => o.Tickets)
            .SingleAsync(o => o.BookingOrderId == hold.OrderId);
        Require(conflict.Status == S.Order.NeedsRefund && conflict.Payment!.Status == S.Payment.PaidButExpired &&
            conflict.Payment.TransactionId == hold.TransactionId && conflict.Tickets.Single().Status == S.Ticket.Expired &&
            !events.Emails.Contains(hold.OrderId) && events.Alerts.Count(a => a.Category == "VNPAY_LATE_IPN_CONFLICT") == 1,
            "T2 missing or duplicated refund record.");
        await AssertPaid(db, show, resale);
        await using var scope = services.CreateAsyncScope();
        var refund = Controller<CheckInController>(scope.ServiceProvider);
        await refund.MarkRefunded(hold.OrderId);
        Require(refund.TempData.ContainsKey("Success") && await Callback(hold) == "00" &&
            await db.Payments.AnyAsync(p => p.PaymentId == hold.PaymentId && p.Status == S.Payment.Refunded),
            "T2 duplicate IPN reopened a settled refund.");
        await AssertPaid(db, show, resale);
        Console.WriteLine("PASS G2 cleanup and resale, T2 late IPN refund");
    }

    private async Task CheckIn(CinemaDbContext db, Showtime show, Showtime cancelledShow)
    {
        var sale = await Sell(show);
        var id = sale.BookingOrderId;
        var admitted = await Race(db, "Tickets", () => Admit(staff, id), () => Admit(colleague, id));
        var ticket = (await ReadOrder(db, show)).Tickets.Single();
        var log = await db.AuditLogs.SingleAsync(a => a.Action == "CHECK_IN_ORDER" && a.EntityId == id.ToString());
        Require(admitted.Count(x => x) == 1 && ticket.CheckedInAt != null &&
            ticket.CheckedInByUserId == (admitted[0] ? staff : colleague).UserId && log.ActorUserId == ticket.CheckedInByUserId,
            "V1 expected one admission and one matching audit entry.");
        var cancelled = await Sell(cancelledShow);
        await using var scope = services.CreateAsyncScope();
        var tickets = scope.ServiceProvider.GetRequiredService<ITicketService>();
        Require(!await tickets.CancelTicketAsync(ticket.TicketId, staff.UserId), "V1 checked-in ticket was cancelled.");
        var result = await tickets.CancelOrderAsync(cancelled.BookingOrderId, staff.UserId, isStaffOverride: true);
        Require(result.Success && !await Admit(colleague, cancelled.BookingOrderId) &&
            (await ReadOrder(db, cancelledShow)).Tickets.Single().CheckedInAt == null, "V1 cancelled order admitted.");
        Console.WriteLine("PASS V1 concurrent check-in and cancelled ticket");
    }

    private async Task AssertPaid(CinemaDbContext db, Showtime show, Reservation hold, int count = 1)
    {
        var paid = await db.BookingOrders.Include(o => o.Payment).Include(o => o.Tickets)
            .SingleAsync(o => o.ShowtimeId == show.ShowtimeId && o.Status == S.Order.Completed);
        Require(paid.BookingOrderId == hold.OrderId && paid.Payment!.PaymentId == hold.PaymentId &&
            paid.Payment.Status == S.Payment.Completed && paid.Payment.TransactionId == hold.TransactionId &&
            paid.Payment.Amount == hold.Amount && paid.Tickets.Count == count &&
            paid.Tickets.All(t => t.Status == S.Ticket.Booked && t.HeldUntil == null) &&
            events.Emails.Count(id => id == hold.OrderId) == 1, "Expected a single paid order and ticket email.");
    }

    private static Task<BookingOrder> ReadOrder(CinemaDbContext db, Showtime show) =>
        db.BookingOrders.Include(o => o.Payment).Include(o => o.Tickets).SingleAsync(o => o.ShowtimeId == show.ShowtimeId);

    private async Task<Reservation> Hold(Showtime show, User user, bool twoSeats = false)
    {
        await using var scope = services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ITicketService>()
            .CreatePendingOrderAsync(user.UserId, new() { ShowtimeId = show.ShowtimeId, SeatIds = twoSeats ? [.. seats] : [seats[0]] });
        return new(result.Order.BookingOrderId, result.PaymentId, result.Order.TotalAmount);
    }

    private async Task<BookingOrderDto> Sell(Showtime show)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITicketService>()
            .CreatePosBookingAsync(staff.UserId, new() { ShowtimeId = show.ShowtimeId, SeatIds = [seats[0]] });
    }

    private async Task<string> Callback(Reservation hold, bool browser = false, bool invalidSignature = false,
        string status = "00", string? transaction = null)
    {
        await using var scope = services.CreateAsyncScope();
        var controller = Controller<PaymentController>(scope.ServiceProvider);
        var payload = $"vnp_Amount={(long)(hold.Amount * 100)}&vnp_ResponseCode=00&vnp_TmnCode=TESTONLY" +
            $"&vnp_TransactionNo={transaction ?? hold.TransactionId}&vnp_TransactionStatus={status}&vnp_TxnRef={hold.PaymentId}_20260101000000";
        var signature = VnPayLibrary.HmacSHA512(invalidSignature ? "invalid" : signingKey, payload);
        controller.Request.QueryString = new QueryString($"?{payload}&vnp_SecureHash={signature}");
        if (browser) return ((ViewResult)await controller.VnpayReturn()).ViewName!;
        var json = (JsonResult)await controller.VnpayIpn();
        return JsonSerializer.SerializeToElement(json.Value).GetProperty("RspCode").GetString()!;
    }

    private async Task<bool> Admit(User actor, int orderId)
    {
        await using var scope = services.CreateAsyncScope();
        var controller = Controller<CheckInController>(scope.ServiceProvider);
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, actor.UserId.ToString()),
            new Claim(ClaimTypes.Name, actor.Username), new Claim(ClaimTypes.Role, "Staff")], "test"));
        await controller.ConfirmEntry(orderId);
        return controller.TempData.ContainsKey("Success");
    }

    private T Controller<T>(IServiceProvider scope) where T : Controller
    {
        var controller = scope.GetRequiredService<T>();
        var context = new DefaultHttpContext { RequestServices = scope };
        controller.ControllerContext = new ControllerContext { HttpContext = context, RouteData = new(), ActionDescriptor = new() };
        controller.Url = new UrlHelper(controller.ControllerContext);
        controller.TempData = new TempDataDictionary(context, events);
        return controller;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record Reservation(int OrderId, int PaymentId, decimal Amount)
    {
        public string TransactionId => $"900{PaymentId}";
    }
}
