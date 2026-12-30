using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CinemaManagement.Data;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CinemaManagement.Services
{
    public class TicketEmailQueueService : BackgroundService, ITicketEmailQueue
    {
        private sealed record TicketEmailJob(int BookingOrderId, bool ForceResend, int Attempts, int AgeSeconds);

        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<TicketEmailQueueService> _logger;

        public TicketEmailQueueService(IServiceScopeFactory scopeFactory, ILogger<TicketEmailQueueService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public void EnqueueOrder(int bookingOrderId, bool forceResend = false)
        {
            if (bookingOrderId <= 0) return;
            // Initial delivery is written by the order transaction, even if the process exits
            // before this wake-up. Only an explicit resend may revive an exhausted job.
            if (forceResend)
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
                db.Database.ExecuteSqlInterpolated($"""
                    INSERT INTO "TicketEmailOutbox" ("OrderId", "ForceResend") VALUES ({bookingOrderId}, true)
                    ON CONFLICT ("OrderId") DO UPDATE
                    SET "ForceResend" = true, "Attempts" = 0, "NextAttempt" = now(), "QueuedAt" = now()
                    WHERE "TicketEmailOutbox"."Attempts" >= 6 AND "TicketEmailOutbox"."NextAttempt" <= now()
                    """);
            }
            try { _wake.Release(); }
            catch (SemaphoreFullException) { /* a wake-up is already pending */ }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (await TryDeliverAsync(stoppingToken)) continue;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Lỗi xử lý hàng đợi email vé");
                }
                await _wake.WaitAsync(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }

        private async Task<bool> TryDeliverAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
            // Claim one job without keeping a transaction open during SMTP. A crash leaves
            // a time-limited lease so another worker can pick it up after a restart.
            var jobs = await db.Database.SqlQueryRaw<TicketEmailJob>("""
                UPDATE "TicketEmailOutbox" SET "Attempts" = "Attempts" + 1,
                    "NextAttempt" = now() + interval '5 minutes'
                WHERE "OrderId" = (SELECT "OrderId" FROM "TicketEmailOutbox"
                    WHERE "Attempts" < 6 AND "NextAttempt" <= now()
                    ORDER BY "NextAttempt" LIMIT 1 FOR UPDATE SKIP LOCKED)
                RETURNING "OrderId" AS "BookingOrderId", "ForceResend", "Attempts",
                    extract(epoch from now() - "QueuedAt")::int AS "AgeSeconds"
                """).ToListAsync(ct);
            var job = jobs.SingleOrDefault();
            if (job == null) return false;
            if (job.AgeSeconds > 300)
                _logger.LogWarning("Ticket email {OrderId} pending for {Seconds}s", job.BookingOrderId, job.AgeSeconds);

            if (await SendAsync(scope.ServiceProvider, db, job, ct))
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM "TicketEmailOutbox" WHERE "OrderId" = {job.BookingOrderId} AND "Attempts" = {job.Attempts}
                    """, ct);
            }
            else
            {
                int delay = job.Attempts switch { 1 => 5, 2 => 20, 3 => 60, 4 => 300, 5 => 600, _ => 0 };
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "TicketEmailOutbox" SET "NextAttempt" = now() + {delay} * interval '1 second'
                    WHERE "OrderId" = {job.BookingOrderId} AND "Attempts" = {job.Attempts}
                    """, ct);
                if (job.Attempts >= 6)
                    _logger.LogError("Ticket email for order {OrderId} requires manual retry", job.BookingOrderId);
            }
            return true;
        }

        private async Task<bool> SendAsync(IServiceProvider services, CinemaDbContext db, TicketEmailJob job, CancellationToken ct)
        {
            var qrService = services.GetRequiredService<IQrTicketService>();
            var emailService = services.GetRequiredService<IEmailService>();

            var order = await db.BookingOrders
                .AsSplitQuery()
                .Include(o => o.User)
                .Include(o => o.Payment)
                .Include(o => o.Showtime)
                    .ThenInclude(s => s.Movie)
                .Include(o => o.Showtime)
                    .ThenInclude(s => s.Room)
                        .ThenInclude(r => r.Theater)
                .Include(o => o.Tickets)
                    .ThenInclude(t => t.Seat)
                .Include(o => o.Combos)
                    .ThenInclude(c => c.ComboItem)
                .FirstOrDefaultAsync(o => o.BookingOrderId == job.BookingOrderId, ct);

            if (order == null || order.Status != StatusConstants.Order.Completed)
                return true;

            if (!job.ForceResend && order.TicketEmailSentAt.HasValue)
                return true; // Chống gửi trùng giữa ReturnUrl và IPN

            var toEmail = !string.IsNullOrWhiteSpace(order.CustomerEmail)
                ? order.CustomerEmail.Trim()
                : order.BookingChannel == StatusConstants.BookingChannel.POS ? null : order.User?.Email?.Trim();

            if (string.IsNullOrWhiteSpace(toEmail) || !toEmail.Contains('@'))
            {
                _logger.LogInformation("Đơn {Code} không có địa chỉ Gmail/Email hợp lệ, bỏ qua gửi vé.", order.BookingCode);
                return true;
            }

            var qrPayload = qrService.BuildQrPayload(order.BookingCode, order.QrSignature);
            var qrPng = qrService.GenerateQrPngBytes(qrPayload, pixelsPerModule: 8);

            var seatLabels = order.Tickets
                .Where(t => t.Status == StatusConstants.Ticket.Booked && t.Seat != null)
                .OrderBy(t => t.Seat.RowIndex)
                .ThenBy(t => t.Seat.ColIndex)
                .Select(t => $"{t.Seat.SeatNumber} ({t.Seat.SeatType})")
                .ToList();

            var dto = new TicketEmailDto
            {
                BookingOrderId = order.BookingOrderId,
                ToEmail = toEmail,
                CustomerName = !string.IsNullOrWhiteSpace(order.CustomerName)
                    ? order.CustomerName!
                    : (order.User?.FullName ?? order.User?.Username ?? "Quý khách"),
                BookingCode = order.BookingCode,
                MovieTitle = order.Showtime?.Movie?.Title ?? "Phim CinemaHub",
                AgeRating = order.Showtime?.Movie?.AgeRating ?? StatusConstants.AgeRating.P,
                TheaterName = order.Showtime?.Room?.Theater?.TheaterName ?? "CinemaHub",
                TheaterAddress = order.Showtime?.Room?.Theater?.Address,
                RoomName = order.Showtime?.Room?.RoomName ?? "Phòng chiếu",
                RoomType = order.Showtime?.Room?.RoomType ?? StatusConstants.RoomType.Standard2D,
                StartTime = order.Showtime?.StartTime ?? default,
                SeatLabels = seatLabels,
                Combos = order.Combos.Select(c => new OrderComboSummaryDto
                {
                    ComboItemId = c.ComboItemId,
                    Name = c.ComboItem?.Name ?? $"Combo #{c.ComboItemId}",
                    Quantity = c.Quantity,
                    UnitPrice = c.UnitPrice
                }).ToList(),
                TotalAmount = order.TotalAmount,
                PaymentMethod = order.Payment?.Method ?? StatusConstants.PaymentMethod.VnPay,
                QrPngBytes = qrPng
            };

            bool sent = await emailService.SendTicketConfirmationEmailAsync(dto);
            if (sent)
            {
                order.TicketEmailSentAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            return sent;
        }
    }
}
