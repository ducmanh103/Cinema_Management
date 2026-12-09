using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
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
        private readonly record struct TicketEmailJob(int BookingOrderId, bool ForceResend);

        private readonly Channel<TicketEmailJob> _channel;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<TicketEmailQueueService> _logger;

        public TicketEmailQueueService(
            IServiceScopeFactory scopeFactory,
            ILogger<TicketEmailQueueService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _channel = Channel.CreateBounded<TicketEmailJob>(new BoundedChannelOptions(500)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
        }

        public void EnqueueOrder(int bookingOrderId, bool forceResend = false)
        {
            if (bookingOrderId <= 0) return;
            _channel.Writer.TryWrite(new TicketEmailJob(bookingOrderId, forceResend));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("📧 TicketEmailQueueService background worker started.");

            await foreach (var job in _channel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessJobAsync(job, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Lỗi không mong muốn khi xử lý job gửi email vé đơn #{OrderId}", job.BookingOrderId);
                }
            }
        }

        private async Task ProcessJobAsync(TicketEmailJob job, CancellationToken ct)
        {
            int[] retryDelaysSec = { 0, 5, 20 };

            for (int attempt = 0; attempt < retryDelaysSec.Length; attempt++)
            {
                if (retryDelaysSec[attempt] > 0)
                    await Task.Delay(TimeSpan.FromSeconds(retryDelaysSec[attempt]), ct);

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
                var qrService = scope.ServiceProvider.GetRequiredService<IQrTicketService>();
                var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

                var order = await db.BookingOrders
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
                    return;

                if (!job.ForceResend && order.TicketEmailSentAt.HasValue)
                    return; // Chống gửi trùng giữa ReturnUrl và IPN

                var toEmail = !string.IsNullOrWhiteSpace(order.CustomerEmail)
                    ? order.CustomerEmail.Trim()
                    : order.User?.Email?.Trim();

                if (string.IsNullOrWhiteSpace(toEmail) || !toEmail.Contains('@'))
                {
                    _logger.LogInformation("Đơn {Code} không có địa chỉ Gmail/Email hợp lệ, bỏ qua gửi vé.", order.BookingCode);
                    return;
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
                    return;
                }
            }
        }
    }
}
