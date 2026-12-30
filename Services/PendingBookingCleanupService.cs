using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CinemaManagement.Services
{
    /// <summary>
    /// Background service tự động hủy các đơn giữ ghế (Pending) quá TTL (mặc định 5 phút)
    /// với chu kỳ quét 30 giây và phát tín hiệu SignalR trả ghế xanh tức thì.
    /// </summary>
    public class PendingBookingCleanupService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<PendingBookingCleanupService> _logger;
        private readonly ISeatRealtimeNotifier _seatNotifier;
        private readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(30);
        private readonly TimeSpan _pendingTimeout;

        public PendingBookingCleanupService(
            IServiceProvider serviceProvider,
            ILogger<PendingBookingCleanupService> logger,
            ISeatRealtimeNotifier seatNotifier,
            IOptions<BookingOptions> bookingOptions)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
            _seatNotifier = seatNotifier;
            int ttlMinutes = bookingOptions.Value.HoldTimeoutMinutes > 0 ? bookingOptions.Value.HoldTimeoutMinutes : 5;
            _pendingTimeout = TimeSpan.FromMinutes(ttlMinutes);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("PendingBookingCleanupService started (Interval=30s, HoldTTL={Minutes}m).", _pendingTimeout.TotalMinutes);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await CleanupExpiredPendingBookingsAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during pending booking cleanup.");
                }

                await Task.Delay(_checkInterval, stoppingToken);
            }
        }

        public async Task CleanupExpiredPendingBookingsAsync()
        {
            using var scope = _serviceProvider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
            await using var transaction = await context.Database.BeginTransactionAsync();

            var nowVn = VietnamTime.Now;
            var fallbackCutoff = nowVn.Subtract(_pendingTimeout);
            var releasedByShowtime = new Dictionary<int, HashSet<int>>();

            // 1. Dọn các BookingOrder Pending đã quá hạn HeldUntil (5 phút)
            var expiredOrders = await TicketService.LockPendingOrdersAsync(context, context.BookingOrders
                .Where(o => o.Status == StatusConstants.Order.Pending
                         && (o.HeldUntil != null ? o.HeldUntil <= nowVn : o.CreatedAt <= fallbackCutoff)));

            foreach (var order in expiredOrders)
            {
                order.Status = StatusConstants.Order.Expired;
                order.HeldUntil = null;
                if (order.Payment != null && order.Payment.Status == StatusConstants.Payment.Pending)
                    order.Payment.Status = StatusConstants.Payment.Failed;

                foreach (var tk in order.Tickets)
                {
                    if (tk.Status == StatusConstants.Ticket.Pending)
                    {
                        tk.Status = StatusConstants.Ticket.Expired;
                        tk.HeldUntil = null;
                        AddReleased(releasedByShowtime, tk.ShowtimeId, tk.SeatId);
                    }
                }
            }

            // 2. Dọn các Ticket Pending đơn lẻ (legacy hoặc không gắn order) đã quá hạn
            var expiredLegacyPayments = await context.Payments
                .Include(p => p.Ticket)
                .Where(p => p.Status == StatusConstants.Payment.Pending
                         && p.BookingOrderId == null
                         && p.Ticket != null
                         && (p.Ticket.HeldUntil != null ? p.Ticket.HeldUntil <= nowVn : p.Ticket.BookingTime <= fallbackCutoff))
                .ToListAsync();

            foreach (var payment in expiredLegacyPayments)
            {
                payment.Status = StatusConstants.Payment.Failed;
                if (payment.Ticket != null && payment.Ticket.Status == StatusConstants.Ticket.Pending)
                {
                    payment.Ticket.Status = StatusConstants.Ticket.Expired;
                    payment.Ticket.HeldUntil = null;
                    AddReleased(releasedByShowtime, payment.Ticket.ShowtimeId, payment.Ticket.SeatId);
                }
            }

            // 3. Dọn các Ticket Pending mồ côi nếu còn sót
            var orphanPendingTickets = await context.Tickets
                .Where(t => t.BookingOrderId == null && t.Status == StatusConstants.Ticket.Pending
                         && (t.HeldUntil != null ? t.HeldUntil <= nowVn : t.BookingTime <= fallbackCutoff))
                .ToListAsync();

            foreach (var tk in orphanPendingTickets)
            {
                tk.Status = StatusConstants.Ticket.Expired;
                tk.HeldUntil = null;
                AddReleased(releasedByShowtime, tk.ShowtimeId, tk.SeatId);
            }

            int totalChanges = expiredOrders.Count + expiredLegacyPayments.Count + orphanPendingTickets.Count;
            if (totalChanges == 0) return;

            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            foreach (var kv in releasedByShowtime)
            {
                await _seatNotifier.NotifySeatsChangedAsync(kv.Key, kv.Value, "Available");
            }

            _logger.LogInformation("Cleaned up {Orders} expired order(s) and released seats across {Showtimes} showtime(s).",
                expiredOrders.Count, releasedByShowtime.Count);
        }

        private static void AddReleased(Dictionary<int, HashSet<int>> map, int showtimeId, int seatId)
        {
            if (!map.TryGetValue(showtimeId, out var set))
            {
                set = new HashSet<int>();
                map[showtimeId] = set;
            }
            set.Add(seatId);
        }
    }
}
