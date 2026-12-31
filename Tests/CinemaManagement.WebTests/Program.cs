using System.Net;
using System.Text.Json;
using CinemaManagement.Helpers;
using Microsoft.Extensions.Caching.Memory;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using CinemaManagement.Data;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CINEMA_TEST_POSTGRES"));
if (connection.Host != "127.0.0.1" || connection.Username != "cinema_booking_test" ||
    connection.Database != "postgres" || string.IsNullOrEmpty(connection.Password))
    throw new InvalidOperationException("Only the local disposable PostgreSQL service is allowed.");
connection.Pooling = false;
await using var root = new NpgsqlConnection(connection.ConnectionString);
await root.OpenAsync();
string database = "cinema_web_" + Guid.NewGuid().ToString("N");
string password = Guid.NewGuid().ToString("N");
var work = Directory.CreateTempSubdirectory("cinema-http-");
var cwd = Directory.GetCurrentDirectory();
await new NpgsqlCommand($"CREATE DATABASE {database}", root).ExecuteNonQueryAsync();
try
{
    Directory.SetCurrentDirectory(work.FullName);
    connection.Database = database;
    await using (var pg = new NpgsqlConnection(connection.ConnectionString))
    {
        await pg.OpenAsync();
        await using var verify = new NpgsqlCommand("""
            SELECT current_database() = @expected
               AND NOT EXISTS (SELECT FROM pg_tables WHERE schemaname = 'public')
            """, pg);
        verify.Parameters.AddWithValue("expected", database);
        if (!Equals(await verify.ExecuteScalarAsync(), true))
            throw new InvalidOperationException("Test setup requires a newly created empty database.");
        string sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "schema.sql"));
        await new NpgsqlCommand(sql, pg).ExecuteNonQueryAsync();
    }
    Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
    Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Testing");
    Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", connection.ConnectionString);
    Environment.SetEnvironmentVariable("ADMIN_INITIAL_PASSWORD", password);
    Environment.SetEnvironmentVariable("VnPay__BaseUrl", "https://payments.invalid/test");
    Environment.SetEnvironmentVariable("VnPay__TmnCode", "TESTONLY");
    string[] keys = ["Security__PiiMasterKey", "Security__QrSecret", "VnPay__HashSecret"];
    foreach (string key in keys) Environment.SetEnvironmentVariable(key, Guid.NewGuid().ToString("N"));
    string webRoot = Path.GetFullPath("../../../../../", AppContext.BaseDirectory);
    Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_CINEMA_MANAGEMENT", webRoot);
    var fake = new TestProviders();
    await using var host = new WebApplicationFactory<CinemaDbContext>().WithWebHostBuilder(builder =>
        builder.UseContentRoot(webRoot).UseEnvironment("Testing").ConfigureServices(services => services
            .AddSingleton<IRecaptchaService>(fake).AddSingleton<IEmailService>(fake)
            .AddSingleton<ISecurityAlertService>(fake)));
    HttpClient Client() => host.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost")
    });

    await using var scope = host.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
    Check(db.Database.GetDbConnection().Database == database, "Dedicated database");
    var roles = await db.Roles.ToDictionaryAsync(r => r.RoleName, r => r.RoleId);
    User Account(string name, string role) => new()
    {
        Username = name, RoleId = roles[role], PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, 5),
        FullName = name, Email = name + "@example.invalid", EmailConfirmed = true
    };
    var owner = Account("guestA", "Customer");
    db.AddRange(owner, Account("guestB", "Customer"), Account("operator1", "Staff"));
    await db.SaveChangesAsync();
    var show = await db.Showtimes.OrderByDescending(s => s.StartTime).FirstAsync();
    var seat = await db.Seats.FirstAsync(s => s.RoomId == show.RoomId && s.Status == "Active");
    var qr = scope.ServiceProvider.GetRequiredService<IQrTicketService>();
    var order = new BookingOrder
    {
        User = owner, BookingCode = "CH-WEB-TEST", QrSignature = qr.ComputeSignature("CH-WEB-TEST"),
        Showtime = show, TotalAmount = 95000, HeldUntil = DateTime.UtcNow.AddMinutes(5),
        CustomerEmail = owner.Email, Payment = new Payment { Amount = 95000, Method = "VnPay" }
    };
    order.Tickets.Add(new Ticket { User = owner, Showtime = show, Seat = seat, Status = "Pending",
        HeldUntil = order.HeldUntil, UnitPrice = 95000 });
    db.Add(order);
    await db.SaveChangesAsync();

    async Task<HttpResponseMessage> PostForm(HttpClient client, string html, string action, Dictionary<string,string> data)
    {
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Check(token.Success, "Form token for " + action);
        data["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value);
        return await client.PostAsync(action, new FormUrlEncodedContent(data));
    }
    var privateValues = new List<string> { password, owner.Email! };
    async Task Login(HttpClient client, string name, bool mfa)
    {
        var login = mfa ? "/Admin/Account/Login" : "/Account/Login";
        var response = await PostForm(client, await client.GetStringAsync(login), login, new() { ["Username"] = name, ["Password"] = password });
        Check(response.StatusCode == HttpStatusCode.Found, "Login " + name);
        if (mfa)
        {
            const string verify = "/Admin/Account/VerifyMfa";
            Check(response.Headers.Location?.ToString().Contains(verify) == true, "MFA required");
            Check(Denied(await client.GetAsync("/Admin/Pos")), "POS denied before MFA");
            var code = await fake.Otp.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            privateValues.Add(code);
            // Both forms belong to the same anonymous session until MFA succeeds.
            // Reuse the antiforgery token instead of fetching another login form.
            var form = await response.RequestMessage!.Content!.ReadAsStringAsync();
            var token = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(form)["__RequestVerificationToken"].ToString();
            response = await client.PostAsync(verify, new FormUrlEncodedContent(new Dictionary<string,string>
            {
                ["OtpCode"] = code, ["__RequestVerificationToken"] = token
            }));
        }
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(".CinemaHub.Auth="));
        Check(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase)
            && cookie.Contains("secure", StringComparison.OrdinalIgnoreCase), "D1 cookie");
        privateValues.Add(cookie.Split(';')[0]);
    }

    using var a = Client();
    using var b = Client();
    using var staff = Client();
    using var admin = Client();
    var tomorrow = VietnamTime.Today.AddDays(1);
    var session = await db.Showtimes.AsNoTracking().Where(s => s.StartTime >= tomorrow)
        .OrderBy(s => s.StartTime).ThenBy(s => s.ShowtimeId)
        .Select(s => new { s.MovieId, s.ShowtimeId, s.Room.TheaterId, s.StartTime }).FirstAsync();
    using var homeResponse = await a.GetAsync("/");
    var home = await homeResponse.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
    var policy = homeResponse.Headers.GetValues("Content-Security-Policy").Single();
    Check(policy.Split(';').Any(entry => entry.TrimStart().StartsWith("form-action ")
        && entry.Split(' ').Contains("https://sandbox.vnpaytest.vn")), "VNPay Sandbox checkout redirect");
    var data = Regex.Match(home, """id="quickData"[^>]*>([^<]+)</script>""");
    Check(data.Success && home.Contains("marquee-session"), "Quick booking on the home page");
    using (var choices = JsonDocument.Parse(data.Groups[1].Value))
    {
        var dates = choices.RootElement.GetProperty(session.MovieId.ToString()).EnumerateArray()
            .Single(t => t.GetProperty("id").GetInt32() == session.TheaterId)
            .GetProperty("dates").EnumerateArray();
        var times = dates.Single(d => d.GetProperty("date").GetString() == session.StartTime.ToString("dd/MM/yyyy"))
            .GetProperty("times").EnumerateArray();
        Check(times.Any(t => t.GetProperty("id").GetInt32() == session.ShowtimeId), "Quick booking uses the actual session");
    }
    var schedule = await a.GetStringAsync($"/Showtimes?movieId={session.MovieId}&theaterId={session.TheaterId}&date={session.StartTime:yyyy-MM-dd}");
    Check(schedule.Contains($"/Booking/SelectSeat/{session.ShowtimeId}\"")
        && schedule.Contains("aria-current=\"date\""), "Selected cinema and day");
    var details = await a.GetStringAsync($"/Movies/Details/{session.MovieId}");
    Check(details.Contains("id=\"filmSessions\"") && details.Contains("/Booking/SelectSeat/")
        && !details.Contains("IMDb"), "Film sessions and viewer ratings");
    Check((await a.GetStringAsync("/Home/Theaters")).Contains($"/Showtimes?theaterId={session.TheaterId}"),
        "Cinema directory links to its schedule");

    const string wallet = "/Booking/MyTickets";
    const string image = "/Booking/QrCode?code=CH-WEB-TEST";
    const string resume = "/Payment/ResumePendingPayment";
    Check(Denied(await a.GetAsync(wallet)) && Denied(await a.GetAsync(image)), "Q1 anonymous");
    await Login(a, "guestA", false);
    await Login(b, "guestB", false);
    var seatPage = await b.GetStringAsync($"/Booking/SelectSeat/{show.ShowtimeId}");
    Check(seatPage.Contains("id=\"adultCount\"") && seatPage.Contains("id=\"u22Count\"")
        && Regex.Matches(seatPage, "name=\"adjacentCount\"").Count == 4
        && seatPage.Contains("/js/seat-groups.js") && seatPage.Contains("/js/seat-picker.js"), "Group size controls");
    var pendingButton = Regex.Match(seatPage, $"<button[^>]*id=\"seat-btn-{seat.SeatId}\"[^>]*>");
    Check(pendingButton.Success && pendingButton.Value.Contains("data-seat-state=\"Pending\"")
        && pendingButton.Value.Contains("disabled"), "A held seat cannot be selected by another customer");
    var ownerWallet = await a.GetStringAsync(wallet);
    var otherWallet = await b.GetStringAsync(wallet);
    Check(ownerWallet.Contains(order.BookingCode) && !otherWallet.Contains(order.BookingCode), "Q1 wallet");
    Check((await a.GetAsync(image)).Content.Headers.ContentType?.MediaType == "image/png" &&
          Denied(await b.GetAsync(image)), "Q1 QR");
    Check((await PostForm(a, ownerWallet, resume, new())).Headers.Location?.Host == "payments.invalid", "Q1 resume owner");
    Check((await PostForm(b, otherWallet, resume, new())).Headers.Location?.ToString().Contains("Showtimes") == true,
        "Q1 resume other customer");
    await db.Entry(order).ReloadAsync();
    Check(order.Status == "Pending" && order.UserId == owner.UserId, "Q1 unchanged");
    Check(Denied(await a.GetAsync("/Admin/Pos")), "Q2 customer");
    await Login(staff, "operator1", true);
    var pos = await staff.GetStringAsync("/Admin/Pos");
    Check(pos.Contains("src=\"https://cdn.jsdelivr.net/npm/@microsoft/signalr@"), "SignalR browser script URL");
    Check(Denied(await staff.GetAsync("/Admin/AuditLogs")),
        "Q2 staff");
    await Login(admin, "admin", true);
    Check((await admin.GetAsync("/Admin/AuditLogs")).IsSuccessStatusCode, "Q2 admin");

    order.Status = "Completed";
    order.Payment!.Status = "Completed";
    order.Tickets.Single().Status = "Booked";
    await db.SaveChangesAsync();
    Check(await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM "TicketEmailOutbox" """).SingleAsync() == 1,
        "Outbox created in the same transaction");
    scope.ServiceProvider.GetRequiredService<ITicketEmailQueue>().EnqueueOrder(order.BookingOrderId);
    var sent = await fake.Tickets.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    Check(sent.BookingOrderId == order.BookingOrderId && sent.QrPngBytes.Length > 0, "Delivery to fake mailbox");
    for (int i = 0; i < 50; i++)
    {
        await db.Entry(order).ReloadAsync();
        if (order.TicketEmailSentAt.HasValue) break;
        await Task.Delay(100);
    }
    Check(order.TicketEmailSentAt.HasValue, "Delivery persisted");
    Check((await admin.GetAsync("/Admin/Revenue")).IsSuccessStatusCode, "Revenue report with paid tickets");
    Check((await admin.GetAsync("/Admin/CheckIn")).IsSuccessStatusCode, "Check-in page");
    // Only the disposable database is used here. Empty calendars must not advertise tickets.
    await db.Rooms.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsActive, false));
    var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();
    cache.Remove("cinema.public.week");
    cache.Remove("cinema_all_movies_v1");
    var empty = await a.GetStringAsync("/");
    Check(empty.Contains("week-empty") && !empty.Contains("quickData") && !empty.Contains("marquee-session")
        && !empty.Contains("class=\"value-shows\""), "No quick booking or prices without available seats");
    Check(!(await a.GetStringAsync("/Movies")).Contains("/Showtimes?movieId="), "No inactive sessions on cards");
    Check((await a.GetStringAsync("/Showtimes")).Contains("guide-empty"), "Schedule empty state");
    Console.WriteLine("[PASS] Quick booking, schedules, seat picker, held seats and unavailable sessions");

    var logs = Directory.GetFiles(work.FullName, "*.log", SearchOption.AllDirectories);
    Check(logs.Length > 0, "D1 log created");
    foreach (var path in logs)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var content = await reader.ReadToEndAsync();
        Check(!privateValues.Any(v => content.Contains(v)) && !keys.Any(k => content.Contains(Environment.GetEnvironmentVariable(k)!)),
            "D1 log redaction");
    }
    Console.WriteLine("[PASS] Q1 Q2 D1 and transactional email delivery");
}
finally
{
    Directory.SetCurrentDirectory(cwd);
    await new NpgsqlCommand($"DROP DATABASE {database}", root).ExecuteNonQueryAsync();
    work.Delete(recursive: true);
}

static bool Denied(HttpResponseMessage response) =>
    response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
    || response.StatusCode == HttpStatusCode.Found && response.Headers.Location is { } uri &&
       (uri.ToString().Contains("AccessDenied") || uri.ToString().Contains("Login"));

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("Test failed: " + name);
}

sealed class TestProviders : IRecaptchaService, IEmailService, ISecurityAlertService
{
    public Channel<string> Otp { get; } = Channel.CreateUnbounded<string>();
    public Channel<TicketEmailDto> Tickets { get; } = Channel.CreateUnbounded<TicketEmailDto>();
    public string GetSiteKey() => "local";
    public Task<(bool IsValid, string? ErrorMessage)> VerifyAsync(string? response, string? ip)
        => Task.FromResult<(bool, string?)>((true, null));
    public Task<bool> SendAdminMfaOtpEmailAsync(string email, string name, string code, string ip)
        => Task.FromResult(Otp.Writer.TryWrite(code));
    public Task<bool> SendTicketConfirmationEmailAsync(TicketEmailDto dto) => Task.FromResult(Tickets.Writer.TryWrite(dto));
    public Task SendPasswordResetEmailAsync(string email, string name, string url) => throw new NotSupportedException();
    public Task<bool> SendRegistrationVerificationEmailAsync(string email, string name, string otp, string url) => throw new NotSupportedException();
    public void EnqueueAlert(SecurityAlert alert) { }
    public void RecordRateLimitRejection(string path, string ip, string? name) { }
}
