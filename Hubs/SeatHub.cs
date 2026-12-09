using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace CinemaManagement.Hubs
{
    [Authorize]
    public class SeatHub : Hub
    {
        public Task JoinShowtime(int showtimeId)
        {
            if (showtimeId <= 0) return Task.CompletedTask;
            return Groups.AddToGroupAsync(Context.ConnectionId, $"showtime_{showtimeId}");
        }

        public Task LeaveShowtime(int showtimeId)
        {
            if (showtimeId <= 0) return Task.CompletedTask;
            return Groups.RemoveFromGroupAsync(Context.ConnectionId, $"showtime_{showtimeId}");
        }
    }
}
