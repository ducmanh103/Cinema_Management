using CinemaManagement.Data;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin,Staff")]
    public class DashboardController : Controller
    {
        private readonly CinemaDbContext _context;
        private readonly ITicketService _ticketService;

        public DashboardController(CinemaDbContext context, ITicketService ticketService)
        {
            _context = context;
            _ticketService = ticketService;
        }

        // GET: /Admin/Dashboard
        public async Task<IActionResult> Index()
        {
            ViewBag.TotalMovies = await _context.Movies.CountAsync();
            ViewBag.TotalUsers = await _context.Users.CountAsync();
            ViewBag.TotalTickets = await _context.Tickets.CountAsync(t => t.Status == StatusConstants.Ticket.Booked);
            ViewBag.TotalRevenue = await _context.Payments
                .Where(p => p.Status == StatusConstants.Payment.Completed)
                .SumAsync(p => p.Amount);

            var recentTickets = await _context.Tickets
                .AsNoTracking()
                .OrderByDescending(t => t.BookingTime)
                .Take(20)
                .Select(t => new TicketDto
                {
                    TicketId = t.TicketId,
                    BookingOrderId = t.BookingOrderId,
                    BookingCode = t.BookingOrder != null ? t.BookingOrder.BookingCode : $"CH-{t.TicketId:D5}",
                    MovieTitle = t.Showtime.Movie.Title,
                    TheaterName = t.Showtime.Room != null ? t.Showtime.Room.Theater.TheaterName : "N/A",
                    RoomName = t.Showtime.Room != null ? t.Showtime.Room.RoomName : "N/A",
                    RoomType = t.Showtime.Room != null ? t.Showtime.Room.RoomType : StatusConstants.RoomType.Standard2D,
                    StartTime = t.Showtime.StartTime,
                    SeatNumber = t.Seat != null ? t.Seat.SeatNumber : "N/A",
                    SeatType = t.Seat != null ? t.Seat.SeatType : StatusConstants.SeatType.Standard,
                    Price = t.UnitPrice > 0
                        ? t.UnitPrice
                        : (t.Payment != null ? t.Payment.Amount : t.Showtime.Price),
                    Status = t.Status,
                    BookingTime = t.BookingTime,
                    PaymentStatus = t.BookingOrder != null && t.BookingOrder.Payment != null
                        ? t.BookingOrder.Payment.Status
                        : (t.Payment != null ? t.Payment.Status : "N/A"),
                    CustomerName = t.BookingOrder != null && !string.IsNullOrEmpty(t.BookingOrder.CustomerName)
                        ? t.BookingOrder.CustomerName
                        : (t.User != null ? (t.User.FullName ?? t.User.Username) : "N/A"),
                    CheckedInAt = t.CheckedInAt
                })
                .ToListAsync();

            ViewBag.RecentTickets = recentTickets;
            return View();
        }

        // POST: /Admin/Dashboard/DeleteTicket  (Hủy có AuditLog thay vì xóa cứng bản ghi kế toán)
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeleteTicket(int id)
        {
            var ticket = await _context.Tickets
                .Include(t => t.Payment)
                .FirstOrDefaultAsync(t => t.TicketId == id);

            if (ticket == null)
                return Json(new { success = false, message = "Không tìm thấy vé." });

            if (ticket.CheckedInAt.HasValue)
                return Json(new { success = false, message = "Không thể hủy vé đã soát cổng vào rạp." });

            var actorId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int uid) ? uid : 0;

            if (ticket.BookingOrderId.HasValue)
            {
                var (ok, msg) = await _ticketService.CancelOrderAsync(
                    ticket.BookingOrderId.Value,
                    actorId,
                    isStaffOverride: true,
                    actorUsername: User.Identity?.Name);
                return Json(new { success = ok, message = msg });
            }

            ticket.Status = StatusConstants.Ticket.Cancelled;
            ticket.HeldUntil = null;
            if (ticket.Payment != null)
                ticket.Payment.Status = StatusConstants.Payment.Refunded;

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorUserId = actorId,
                ActorRole = "Admin",
                Action = "CANCEL_LEGACY_TICKET",
                EntityName = "Ticket",
                EntityId = id.ToString(),
                Details = $"Hủy vé legacy #{id} qua Dashboard",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = "/Admin/Dashboard/DeleteTicket"
            });

            await _context.SaveChangesAsync();
            return Json(new { success = true, message = $"Đã hủy vé #{id} và ghi AuditLog." });
        }
    }
}
