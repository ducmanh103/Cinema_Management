using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace CinemaManagement.Controllers
{
    [Authorize]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public class PaymentController : Controller
    {
        private readonly IVnPayService _vnPayService;
        private readonly ITicketService _ticketService;
        private readonly ISecurityAlertService _securityAlert;
        private readonly CinemaDbContext _context;
        private readonly ILogger<PaymentController> _logger;

        public PaymentController(
            IVnPayService vnPayService,
            ITicketService ticketService,
            ISecurityAlertService securityAlert,
            CinemaDbContext context,
            ILogger<PaymentController> logger)
        {
            _vnPayService = vnPayService;
            _ticketService = ticketService;
            _securityAlert = securityAlert;
            _context = context;
            _logger = logger;
        }

        [HttpGet]
        public IActionResult CreateVnPayUrl() => RedirectToAction("Index", "Showtimes");

        [HttpPost]
        [EnableRateLimiting("BookingLimit")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateVnPayUrl(CheckoutOrderDto dto)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            if (dto.ShowtimeId <= 0)
            {
                TempData["Error"] = "Suất chiếu không hợp lệ. Vui lòng chọn lại suất chiếu.";
                return RedirectToAction("Index", "Showtimes");
            }

            try
            {
                var (order, paymentId, heldUntilUtc) = await _ticketService.CreatePendingOrderAsync(userId, dto);
                var seatNames = string.Join(",", order.Seats.Select(s => s.SeatNumber));

                var model = new VnPaymentRequestModel
                {
                    OrderId = paymentId.ToString(),
                    OrderDescription = $"Thanh toan don {order.BookingCode} - {order.MovieTitle} - Ghe {seatNames}",
                    Amount = order.TotalAmount,
                    Name = User.Identity?.Name ?? string.Empty,
                    CreatedDate = VietnamTime.Now,
                    ExpireDate = heldUntilUtc.ToVietnamTime()
                };

                var paymentUrl = _vnPayService.CreatePaymentUrl(HttpContext, model);
                return Redirect(paymentUrl);
            }
            catch (InvalidOperationException ex)
            {
                TempData["Error"] = ex.Message;
                return RedirectToAction("SelectSeat", "Booking", new { id = dto.ShowtimeId });
            }
        }

        [HttpPost]
        [EnableRateLimiting("BookingLimit")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateVnPayUrlAjax([FromBody] CheckoutOrderDto dto)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            try
            {
                var (order, paymentId, heldUntilUtc) = await _ticketService.CreatePendingOrderAsync(userId, dto);
                var seatNames = string.Join(",", order.Seats.Select(s => s.SeatNumber));

                var model = new VnPaymentRequestModel
                {
                    OrderId = paymentId.ToString(),
                    OrderDescription = $"Thanh toan don {order.BookingCode} - {order.MovieTitle} - Ghe {seatNames}",
                    Amount = order.TotalAmount,
                    Name = User.Identity?.Name ?? string.Empty,
                    CreatedDate = VietnamTime.Now,
                    ExpireDate = heldUntilUtc.ToVietnamTime()
                };
                var paymentUrl = _vnPayService.CreatePaymentUrl(HttpContext, model);
                return Ok(new
                {
                    paymentUrl,
                    bookingOrderId = order.BookingOrderId,
                    bookingCode = order.BookingCode,
                    paymentId,
                    heldUntilUtc
                });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { message = ex.Message });
            }
        }

        /// <summary>
        /// Tiếp tục thanh toán đơn Pending đang giữ chỗ (không tạo đơn mới, dùng đúng HeldUntil còn lại).
        /// </summary>
        [HttpGet]
        public IActionResult ResumePendingPayment() => RedirectToAction("MyTickets", "Booking");

        [HttpPost]
        [EnableRateLimiting("BookingLimit")]
        [ValidateAntiForgeryToken]
        [ActionName("ResumePendingPayment")]
        public async Task<IActionResult> ResumePendingPaymentPost()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int userId = int.Parse(userIdClaim);

            var resumable = await _ticketService.GetResumablePendingOrderAsync(userId);
            if (resumable == null)
            {
                TempData["Error"] = "Đơn giữ ghế của bạn đã hết hạn 5 phút hoặc không tồn tại. Vui lòng chọn ghế lại.";
                return RedirectToAction("Index", "Showtimes");
            }

            var (order, paymentId, heldUntilUtc) = resumable.Value;
            var seatNames = string.Join(",", order.Seats.Select(s => s.SeatNumber));
            var model = new VnPaymentRequestModel
            {
                OrderId = paymentId.ToString(),
                OrderDescription = $"Thanh toan don {order.BookingCode} - {order.MovieTitle} - Ghe {seatNames}",
                Amount = order.TotalAmount,
                Name = User.Identity?.Name ?? string.Empty,
                CreatedDate = VietnamTime.Now,
                ExpireDate = heldUntilUtc.ToVietnamTime()
            };

            var paymentUrl = _vnPayService.CreatePaymentUrl(HttpContext, model);
            return Redirect(paymentUrl);
        }

        /// <summary>
        /// VNPay ReturnUrl (Sandbox & Production):
        /// Tuyệt đối KHÔNG huỷ vé nếu chữ ký vnp_SecureHash không hợp lệ.
        /// </summary>
        [HttpGet]
        [AllowAnonymous]
        [DisableRateLimiting]
        public async Task<IActionResult> VnpayReturn()
        {
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var response = _vnPayService.PaymentExecute(Request.Query);

            if (string.IsNullOrEmpty(response.OrderId) || !int.TryParse(response.OrderId, out int paymentId))
            {
                _logger.LogWarning("VNPay return thiếu hoặc sai OrderId từ IP {IP}", ip);
                TempData["Error"] = "Phản hồi VNPay không hợp lệ.";
                return View("PaymentFail", response);
            }

            if (!response.IsValidSignature)
            {
                _securityAlert.EnqueueAlert(new SecurityAlert(
                    SecurityAlertLevel.High,
                    "VNPAY_SIGNATURE_TAMPERING",
                    "Phát hiện giả mạo chữ ký callback VNPay (ReturnUrl)",
                    $"OrderId={paymentId}, Amount={response.Amount:N0}₫, ResponseCode={response.VnPayResponseCode}. Đã chặn cập nhật DB để bảo vệ vé.",
                    IpAddress: ip,
                    Username: User.Identity?.Name,
                    Path: Request.Path));

                TempData["Error"] = "Chữ ký bảo mật VNPay không hợp lệ. Giao dịch bị từ chối.";
                return View("PaymentFail", response);
            }

            bool isSuccess = response.Success && response.VnPayResponseCode == "00";
            if (isSuccess && Request.Query["vnp_TransactionStatus"] != "00")
            {
                TempData["Error"] = "Trạng thái giao dịch VNPay không hợp lệ.";
                return View("PaymentFail", response);
            }

            var paymentMeta = await _context.Payments
                .AsNoTracking()
                .Where(p => p.PaymentId == paymentId)
                .Select(p => new
                {
                    ShowtimeId = p.BookingOrder != null
                        ? p.BookingOrder.ShowtimeId
                        : (p.Ticket != null ? p.Ticket.ShowtimeId : 0),
                    BookingCode = p.BookingOrder != null ? p.BookingOrder.BookingCode : null
                })
                .FirstOrDefaultAsync();

            ViewBag.ShowtimeId = paymentMeta?.ShowtimeId ?? 0;
            ViewBag.BookingCode = paymentMeta?.BookingCode;

            var (handled, errorReason) = await _ticketService.ConfirmPaymentAsync(
                paymentId, response.TransactionId, isSuccess, response.Amount);

            if (errorReason?.StartsWith(TicketService.AmountMismatch, StringComparison.Ordinal) == true)
            {
                _securityAlert.EnqueueAlert(new SecurityAlert(
                    SecurityAlertLevel.High,
                    "VNPAY_AMOUNT_MISMATCH",
                    "Phát hiện sai lệch số tiền thanh toán VNPay",
                    $"OrderId={paymentId}: {errorReason}",
                    IpAddress: ip,
                    Username: User.Identity?.Name,
                    Path: Request.Path));

                TempData["Error"] = errorReason;
                return View("PaymentFail", response);
            }

            if (!isSuccess || !handled)
            {
                TempData["Error"] = errorReason ?? $"Thanh toán không thành công. Mã phản hồi VNPay: {response.VnPayResponseCode}";
                return View("PaymentFail", response);
            }

            TempData["Success"] = "Thanh toán VNPay thành công! Vé điện tử QR đã được gửi về Gmail của bạn.";
            return View("PaymentSuccess", response);
        }

        /// <summary>
        /// Endpoint IPN (Server-to-Server / Sandbox Test) chuẩn VNPay.
        /// </summary>
        [HttpGet]
        [AllowAnonymous]
        [DisableRateLimiting]
        public async Task<IActionResult> VnpayIpn()
        {
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var response = _vnPayService.PaymentExecute(Request.Query);

            if (!response.IsValidSignature)
            {
                _securityAlert.EnqueueAlert(new SecurityAlert(
                    SecurityAlertLevel.High,
                    "VNPAY_IPN_TAMPERING",
                    "Giả mạo chữ ký tại cổng VNPay IPN",
                    $"OrderId={response.OrderId}, Amount={response.Amount:N0}₫",
                    IpAddress: ip,
                    Path: Request.Path));

                return Json(new { RspCode = "97", Message = "Invalid signature" });
            }

            if (!int.TryParse(response.OrderId, out int paymentId))
                return Json(new { RspCode = "01", Message = "Order not found" });

            bool isSuccess = response.Success && response.VnPayResponseCode == "00";
            if (isSuccess && Request.Query["vnp_TransactionStatus"] != "00")
                return Json(new { RspCode = "99", Message = "Invalid transaction status" });

            var (_, errorReason) = await _ticketService.ConfirmPaymentAsync(
                paymentId, response.TransactionId, isSuccess, response.Amount);

            if (errorReason is TicketService.PaymentNotFound or TicketService.InvalidTransaction)
                return Json(new { RspCode = "01", Message = "Order not found" });

            if (errorReason?.StartsWith(TicketService.AmountMismatch, StringComparison.Ordinal) == true)
                return Json(new { RspCode = "04", Message = "Invalid amount" });

            return Json(new { RspCode = "00", Message = "Confirm Success" });
        }
    }
}
