using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CinemaManagement.Areas.Admin.Controllers.Api
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(Roles = "Admin,Staff")]
    public class PosApiController : ControllerBase
    {
        private readonly ITicketService _ticketService;
        private readonly IQrTicketService _qrService;

        public PosApiController(ITicketService ticketService, IQrTicketService qrService)
        {
            _ticketService = ticketService;
            _qrService = qrService;
        }

        // POST api/PosApi/book  [Admin, Staff] - Bán vé tại quầy, bỏ qua luật ghế lẻ
        [HttpPost("book")]
        public async Task<IActionResult> Book([FromBody] PosBookDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null) return Unauthorized();
            int staffId = int.Parse(userIdClaim);

            try
            {
                var order = await _ticketService.CreatePosBookingAsync(staffId, dto);
                var qrPng = _qrService.GenerateQrPngBytes(order.QrPayload, pixelsPerModule: 6);
                var qrBase64 = "data:image/png;base64," + Convert.ToBase64String(qrPng);
                return Ok(new
                {
                    order.BookingOrderId,
                    order.BookingCode,
                    order.MovieTitle,
                    order.AgeRating,
                    order.TheaterName,
                    order.RoomName,
                    order.RoomType,
                    order.StartTime,
                    order.TotalAmount,
                    order.PaymentMethod,
                    order.CustomerName,
                    order.CustomerEmail,
                    seats = order.Seats.Select(s => new { s.SeatNumber, s.SeatType, s.UnitPrice }),
                    combos = order.Combos.Select(c => new { c.Name, c.Quantity, c.UnitPrice, c.LineTotal }),
                    qrImageDataUrl = qrBase64
                });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { message = ex.Message });
            }
        }
    }
}
