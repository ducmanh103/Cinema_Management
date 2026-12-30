using System.Collections.Concurrent;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

sealed class TestEvents : ITicketEmailQueue, ISeatRealtimeNotifier, ISecurityAlertService, ITempDataProvider
{
    public ConcurrentQueue<int> Emails { get; } = new();
    public ConcurrentQueue<SecurityAlert> Alerts { get; } = new();
    public void EnqueueOrder(int bookingOrderId, bool forceResend = false) => Emails.Enqueue(bookingOrderId);
    public void EnqueueAlert(SecurityAlert alert) => Alerts.Enqueue(alert);
    public void RecordRateLimitRejection(string policyOrPath, string ipAddress, string? username) { }
    public Task NotifySeatsChangedAsync(int showtimeId, IEnumerable<int> seatIds, string seatState, DateTime? heldUntilUtc = null)
        => Task.CompletedTask;
    public Task NotifyRoomLayoutChangedAsync(int showtimeId) => Task.CompletedTask;
    public Task NotifyRoomLayoutChangedForRoomAsync(int roomId) => Task.CompletedTask;
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
}
