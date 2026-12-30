using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin,Staff")]
    public class CheckInController : Controller
    {
        private readonly CinemaDbContext _context;
        private readonly IQrTicketService _qrService;
        private readonly ITicketService _ticketService;
        private readonly ITicketEmailQueue _emailQueue;

        public CheckInController(
            CinemaDbContext context,
            IQrTicketService qrService,
            ITicketService ticketService,
            ITicketEmailQueue emailQueue)
        {
            _context = context;
            _qrService = qrService;
            _ticketService = ticketService;
            _emailQueue = emailQueue;
        }

        // GET: /Admin/CheckIn
        public async Task<IActionResult> Index(string? code, string? statusFilter)
        {
            var query = _context.BookingOrders
                .AsNoTracking()
                .Include(o => o.User)
                .Include(o => o.Payment)
                .Include(o => o.Showtime).ThenInclude(s => s.Movie)
                .Include(o => o.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                .Include(o => o.Tickets).ThenInclude(t => t.Seat)
                .Include(o => o.Combos).ThenInclude(c => c.ComboItem)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(statusFilter) && statusFilter != "All")
                query = query.Where(o => o.Status == statusFilter);

            var recentOrders = await query
                .OrderByDescending(o => o.CreatedAt)
                .Take(50)
                .ToListAsync();

            BookingOrder? scannedOrder = null;
            string? scanError = null;

            if (!string.IsNullOrWhiteSpace(code))
            {
                if (_qrService.VerifyQrPayload(code, out var bookingCode))
                {
                    scannedOrder = await _context.BookingOrders
                        .AsNoTracking()
                        .Include(o => o.User)
                        .Include(o => o.Payment)
                        .Include(o => o.Showtime).ThenInclude(s => s.Movie)
                        .Include(o => o.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                        .Include(o => o.Tickets).ThenInclude(t => t.Seat)
                        .Include(o => o.Combos).ThenInclude(c => c.ComboItem)
                        .FirstOrDefaultAsync(o => o.BookingCode == bookingCode);

                    if (scannedOrder == null)
                        scanError = $"Không tìm thấy đơn vé có mã '{bookingCode}'.";
                }
                else
                {
                    scanError = "Mã QR không hợp lệ hoặc chữ ký bảo mật bị sai lệch.";
                }
            }

            ViewBag.ScannedCode = code;
            ViewBag.ScannedOrder = scannedOrder;
            ViewBag.ScanError = scanError;
            ViewBag.StatusFilter = statusFilter ?? "All";
            return View(recentOrders);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmEntry(int bookingOrderId)
        {
            var staffIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            int? staffId = int.TryParse(staffIdClaim, out int id) ? id : null;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            await TicketService.LockOrderAsync(_context, bookingOrderId);
            var order = await _context.BookingOrders
                .Include(o => o.Tickets)
                .FirstOrDefaultAsync(o => o.BookingOrderId == bookingOrderId);

            if (order == null)
            {
                TempData["Error"] = "Không tìm thấy đơn vé.";
                return RedirectToAction(nameof(Index));
            }

            if (order.Status != StatusConstants.Order.Completed)
            {
                TempData["Error"] = $"Đơn {order.BookingCode} đang ở trạng thái '{order.Status}', không hợp lệ để vào rạp.";
                return RedirectToAction(nameof(Index), new { code = order.BookingCode });
            }

            var bookedTickets = order.Tickets.Where(t => t.Status == StatusConstants.Ticket.Booked).ToList();
            if (bookedTickets.Count == 0)
            {
                TempData["Error"] = "Đơn vé không có ghế hợp lệ.";
                return RedirectToAction(nameof(Index), new { code = order.BookingCode });
            }

            if (bookedTickets.All(t => t.CheckedInAt.HasValue))
            {
                TempData["Error"] = $"Vé {order.BookingCode} đã được soát cổng trước đó lúc {bookedTickets.First().CheckedInAt:HH:mm dd/MM/yyyy}.";
                return RedirectToAction(nameof(Index), new { code = order.BookingCode });
            }

            var utcNow = VietnamTime.UtcNow;
            foreach (var t in bookedTickets)
            {
                if (!t.CheckedInAt.HasValue)
                {
                    t.CheckedInAt = utcNow;
                    t.CheckedInByUserId = staffId;
                }
            }

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorUserId = staffId,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value,
                Action = "CHECK_IN_ORDER",
                EntityName = "BookingOrder",
                EntityId = order.BookingOrderId.ToString(),
                Details = $"Soát vé QR thành công cho đơn {order.BookingCode} ({bookedTickets.Count} ghế).",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = "/Admin/CheckIn/ConfirmEntry"
            });

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            TempData["Success"] = $"Đã xác nhận soát vé vào rạp thành công cho đơn {order.BookingCode}!";
            return RedirectToAction(nameof(Index), new { code = order.BookingCode });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendEmail(int bookingOrderId)
        {
            var order = await _context.BookingOrders.AsNoTracking().FirstOrDefaultAsync(o => o.BookingOrderId == bookingOrderId);
            if (order == null || order.Status != StatusConstants.Order.Completed)
            {
                TempData["Error"] = "Không thể gửi lại email cho đơn này.";
                return RedirectToAction(nameof(Index));
            }

            _emailQueue.EnqueueOrder(bookingOrderId, forceResend: true);
            TempData["Success"] = $"Đã đưa yêu cầu gửi lại vé QR {order.BookingCode} vào hàng đợi.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelOrder(int bookingOrderId)
        {
            var staffIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            int staffId = int.TryParse(staffIdClaim, out int id) ? id : 0;

            var (ok, msg) = await _ticketService.CancelOrderAsync(bookingOrderId, staffId, isStaffOverride: true, actorUsername: User.Identity?.Name);
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> MarkRefunded(int bookingOrderId)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await TicketService.LockOrderAsync(_context, bookingOrderId);
            var order = await _context.BookingOrders
                .Include(o => o.Payment)
                .FirstOrDefaultAsync(o => o.BookingOrderId == bookingOrderId);
            if (order == null || order.Status != StatusConstants.Order.NeedsRefund)
            {
                TempData["Error"] = "Đơn không ở trạng thái cần hoàn tiền.";
                return RedirectToAction(nameof(Index));
            }

            order.Status = StatusConstants.Order.Cancelled;
            if (order.Payment != null)
                order.Payment.Status = StatusConstants.Payment.Refunded;

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorRole = "Admin",
                Action = "MARK_ORDER_REFUNDED",
                EntityName = "BookingOrder",
                EntityId = order.BookingOrderId.ToString(),
                Details = $"Xác nhận đã hoàn tiền cho đơn quá hạn TTL {order.BookingCode}",
                Path = "/Admin/CheckIn/MarkRefunded"
            });

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            TempData["Success"] = $"Đã xác nhận hoàn tiền xong cho đơn {order.BookingCode}.";
            return RedirectToAction(nameof(Index));
        }
    }
}
