using Microsoft.AspNetCore.SignalR;

namespace CinemaManagement.Hubs
{
    public class SeatHub : Hub
    {
        public Task JoinShowtime(int showtimeId)
        {
            return Groups.AddToGroupAsync(Context.ConnectionId, $"showtime_{showtimeId}");
        }

        public Task LeaveShowtime(int showtimeId)
        {
            return Groups.RemoveFromGroupAsync(Context.ConnectionId, $"showtime_{showtimeId}");
        }
    }
}
