using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace CinemaManagement.Controllers
{
    [Authorize]
    [EnableRateLimiting("BookingLimit")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public class BookingController : Controller
    {
        private readonly IShowtimeService _showtimeService;
        private readonly ITicketService _ticketService;
        private readonly IVnPayService _vnPayService;
        private readonly IQrTicketService _qrService;
        private readonly ITicketEmailQueue _emailQueue;
        private readonly CinemaDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly BookingOptions _bookingOptions;

        public BookingController(
            IShowtimeService showtimeService,
            ITicketService ticketService,
            IVnPayService vnPayService,
            IQrTicketService qrService,
            ITicketEmailQueue emailQueue,
            CinemaDbContext context,
            IMemoryCache cache,
            IOptions<BookingOptions> bookingOptions)
        {
            _showtimeService = showtimeService;
            _ticketService = ticketService;
            _vnPayService = vnPayService;
            _qrService = qrService;
            _emailQueue = emailQueue;
            _context = context;
            _cache = cache;
            _bookingOptions = bookingOptions.Value;
        }

        // GET: /Booking/SelectSeat/5 or /Booking/SelectSeat?showtimeId=5
        public async Task<IActionResult> SelectSeat(int? id, int? showtimeId)
        {
            int targetId = id ?? showtimeId ?? 0;
            if (targetId <= 0)
            {
                TempData["Error"] = "Suất chiếu không tồn tại hoặc đã kết thúc.";
                return RedirectToAction("Index", "Showtimes");
            }

            var showtime = await _showtimeService.GetShowtimeByIdAsync(targetId);
            if (showtime == null)
            {
                TempData["Error"] = "Suất chiếu không tồn tại hoặc đã kết thúc.";
                return RedirectToAction("Index", "Showtimes");
            }

            int? currentUserId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int uid) ? uid : null;
            var seats = await _showtimeService.GetSeatStatusAsync(targetId, currentUserId);

            BookingOrderDto? activePending = currentUserId.HasValue
                ? await _ticketService.GetActivePendingOrderAsync(currentUserId.Value)
                : null;

            ViewBag.Showtime = showtime;
            ViewBag.ActivePendingOrder = activePending;
            ViewBag.HoldTimeoutMinutes = _bookingOptions.HoldTimeoutMinutes > 0 ? _bookingOptions.HoldTimeoutMinutes : 5;
            ViewBag.MaxSeatsPerOrder = _bookingOptions.MaxSeatsPerOrder > 0 ? _bookingOptions.MaxSeatsPerOrder : 8;
            ViewBag.ActiveCombos = await _context.ComboItems
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.DisplayOrder)
                .ThenBy(c => c.ComboItemId)
                .ToListAsync();
            return View(seats);
        }

        // POST: /Booking/ReleaseMyPending
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReleaseMyPending(int showtimeId)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            await _ticketService.ReleaseUserPendingTicketsAsync(userId);
            TempData["Success"] = "Đã hủy đơn giữ ghế cũ. Bạn có thể chọn ghế mới ngay.";
            if (showtimeId > 0)
                return RedirectToAction(nameof(SelectSeat), new { id = showtimeId });
            return RedirectToAction(nameof(MyTickets));
        }

        [HttpGet]
        public IActionResult Confirm() => RedirectToAction(nameof(MyTickets));

        // POST: /Booking/Confirm
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Confirm(CheckoutOrderDto dto)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            if (dto.ShowtimeId <= 0)
            {
                TempData["Error"] = "Suất chiếu không hợp lệ.";
                return RedirectToAction("Index", "Showtimes");
            }

            if (dto.PaymentMethod == "Cash" && !User.IsInRole("Admin") && !User.IsInRole("Staff"))
            {
                TempData["Error"] = "Khách hàng mua vé online bắt buộc phải thanh toán trực tuyến.";
                return RedirectToAction(nameof(SelectSeat), new { id = dto.ShowtimeId });
            }

            try
            {
                if (dto.PaymentMethod == "VnPay")
                {
                    var (order, paymentId, heldUntilUtc) = await _ticketService.CreatePendingOrderAsync(userId, dto);
                    var seatSummary = string.Join(",", order.Seats.Select(s => s.SeatNumber));
                    var model = new VnPaymentRequestModel
                    {
                        OrderId = paymentId.ToString(),
                        OrderDescription = $"Thanh toan don {order.BookingCode} - Ghe {seatSummary}",
                        Amount = order.TotalAmount,
                        Name = User.Identity?.Name ?? string.Empty,
                        CreatedDate = VietnamTime.Now,
                        ExpireDate = heldUntilUtc.ToVietnamTime()
                    };
                    var paymentUrl = _vnPayService.CreatePaymentUrl(HttpContext, model);
                    return Redirect(paymentUrl);
                }

                // Cash tại quầy dành cho Staff/Admin (bỏ qua luật ghế lẻ)
                var posOrder = await _ticketService.CreatePosBookingAsync(userId, new PosBookDto
                {
                    ShowtimeId = dto.ShowtimeId,
                    SeatIds = dto.ResolveSeatIds(),
                    Combos = dto.ResolveCombos(),
                    PaymentMethod = dto.PaymentMethod
                });
                TempData["Success"] = $"Xuất vé thành công ({posOrder.BookingCode})!";
                return RedirectToAction(nameof(MyTickets));
            }
            catch (InvalidOperationException ex)
            {
                TempData["Error"] = ex.Message;
                return RedirectToAction(nameof(SelectSeat), new { id = dto.ShowtimeId });
            }
        }

        // GET: /Booking/MyTickets
        public async Task<IActionResult> MyTickets()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            var orders = await _ticketService.GetUserBookingOrdersAsync(userId);
            return View(orders);
        }

        // POST: /Booking/Cancel/5 (id > 0: BookingOrderId, id < 0: legacy TicketId)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            if (id > 0)
            {
                var (ok, msg) = await _ticketService.CancelOrderAsync(id, userId, isStaffOverride: false, actorUsername: User.Identity?.Name);
                TempData[ok ? "Success" : "Error"] = msg;
            }
            else
            {
                var result = await _ticketService.CancelTicketAsync(-id, userId);
                TempData[result ? "Success" : "Error"] = result ? "Đã huỷ vé." : "Không thể huỷ vé (vé đã quá hạn hủy trước 60 phút hoặc đã soát cổng).";
            }

            return RedirectToAction(nameof(MyTickets));
        }

        // GET: /Booking/QrCode?code=CH-261209-XXXXXX
        [HttpGet]
        public async Task<IActionResult> QrCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return NotFound();
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);
            bool isStaffOrAdmin = User.IsInRole("Admin") || User.IsInRole("Staff");

            var order = await _context.BookingOrders
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.BookingCode == code);

            string payload;
            if (order != null)
            {
                if (!isStaffOrAdmin && order.UserId != userId)
                    return Forbid();
                payload = _qrService.BuildQrPayload(order.BookingCode, order.QrSignature);
            }
            else
            {
                payload = code.Trim();
            }

            var png = _qrService.GenerateQrPngBytes(payload, pixelsPerModule: 8);
            return File(png, "image/png");
        }

        // POST: /Booking/ResendTicketEmail/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendTicketEmail(int orderId)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);
            bool isStaffOrAdmin = User.IsInRole("Admin") || User.IsInRole("Staff");

            var order = await _context.BookingOrders
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.BookingOrderId == orderId);

            if (order == null)
            {
                TempData["Error"] = "Không tìm thấy đơn vé.";
                return RedirectToAction(nameof(MyTickets));
            }
            if (!isStaffOrAdmin && order.UserId != userId)
                return Forbid();

            if (order.Status != StatusConstants.Order.Completed)
            {
                TempData["Error"] = "Chỉ có thể gửi email cho đơn vé đã thanh toán thành công.";
                return RedirectToAction(nameof(MyTickets));
            }

            string cooldownKey = $"resend_ticket_email_{orderId}";
            if (_cache.TryGetValue(cooldownKey, out _))
            {
                TempData["Error"] = "Vui lòng chờ 60 giây trước khi gửi lại vé về Gmail.";
                return RedirectToAction(nameof(MyTickets));
            }

            _cache.Set(cooldownKey, true, TimeSpan.FromSeconds(60));
            _emailQueue.EnqueueOrder(orderId, forceResend: true);
            TempData["Success"] = $"Hệ thống đang gửi lại vé điện tử {order.BookingCode} về Gmail của bạn.";
            return RedirectToAction(nameof(MyTickets));
        }
    }
}
