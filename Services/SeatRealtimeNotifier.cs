using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CinemaManagement.Services
{
    public class SeatRealtimeNotifier : ISeatRealtimeNotifier
    {
        private readonly IHubContext<SeatHub> _hubContext;
        private readonly IServiceScopeFactory _scopeFactory;

        public SeatRealtimeNotifier(IHubContext<SeatHub> hubContext, IServiceScopeFactory scopeFactory)
        {
            _hubContext = hubContext;
            _scopeFactory = scopeFactory;
        }

        public Task NotifySeatsChangedAsync(int showtimeId, IEnumerable<int> seatIds, string seatState, DateTime? heldUntilUtc = null)
        {
            var ids = seatIds.Distinct().ToList();
            if (ids.Count == 0) return Task.CompletedTask;

            return _hubContext.Clients.Group($"showtime_{showtimeId}").SendAsync("SeatsUpdated", new
            {
                showtimeId,
                seatIds = ids,
                seatState,
                heldUntilUtc
            });
        }

        public Task NotifyRoomLayoutChangedAsync(int showtimeId)
        {
            return _hubContext.Clients.Group($"showtime_{showtimeId}").SendAsync("RoomLayoutChanged", new
            {
                showtimeId
            });
        }

        public async Task NotifyRoomLayoutChangedForRoomAsync(int roomId)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CinemaDbContext>();
            var now = VietnamTime.Now;
            var showtimeIds = await db.Showtimes
                .AsNoTracking()
                .Where(s => s.RoomId == roomId && s.StartTime >= now)
                .Select(s => s.ShowtimeId)
                .ToListAsync();

            foreach (var sid in showtimeIds)
            {
                await NotifyRoomLayoutChangedAsync(sid);
            }
        }
    }
}
