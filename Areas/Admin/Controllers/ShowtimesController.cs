using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin,Staff")]
    public class ShowtimesController : Controller
    {
        private readonly CinemaDbContext _context;
        private readonly IPricingService _pricingService;
        private readonly BookingOptions _bookingOptions;

        public ShowtimesController(
            CinemaDbContext context,
            IPricingService pricingService,
            IOptions<BookingOptions> bookingOptions)
        {
            _context = context;
            _pricingService = pricingService;
            _bookingOptions = bookingOptions.Value;
        }

        // GET: /Admin/Showtimes
        public async Task<IActionResult> Index(int? movieId, int? theaterId, string? dateFilter, string? search)
        {
            var nowVn = VietnamTime.Now;
            var query = _context.Showtimes
                .AsNoTracking()
                .Include(s => s.Movie)
                .Include(s => s.Room)
                    .ThenInclude(r => r.Theater)
                .AsQueryable();

            if (movieId.HasValue && movieId.Value > 0)
            {
                query = query.Where(s => s.MovieId == movieId.Value);
            }

            if (theaterId.HasValue && theaterId.Value > 0)
            {
                query = query.Where(s => s.Room.TheaterId == theaterId.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(s => s.Movie.Title.ToLower().Contains(term)
                                      || s.Room.RoomName.ToLower().Contains(term)
                                      || s.Room.Theater.TheaterName.ToLower().Contains(term)
                                      || s.Room.RoomType.ToLower().Contains(term));
            }

            var todayStart = nowVn.Date;
            var todayEnd = todayStart.AddDays(1).AddTicks(-1);

            switch (dateFilter?.ToLowerInvariant())
            {
                case "today":
                    query = query.Where(s => s.StartTime >= todayStart && s.StartTime <= todayEnd);
                    break;
                case "tomorrow":
                    var tomorrowStart = todayStart.AddDays(1);
                    var tomorrowEnd = tomorrowStart.AddDays(1).AddTicks(-1);
                    query = query.Where(s => s.StartTime >= tomorrowStart && s.StartTime <= tomorrowEnd);
                    break;
                case "next7days":
                    var next7End = todayStart.AddDays(7).AddTicks(-1);
                    query = query.Where(s => s.StartTime >= todayStart && s.StartTime <= next7End);
                    break;
                case "upcoming":
                    query = query.Where(s => s.StartTime >= nowVn);
                    break;
                case "past":
                    query = query.Where(s => s.StartTime < nowVn);
                    break;
                case "all":
                default:
                    break;
            }

            if (dateFilter == "today" || dateFilter == "tomorrow" || dateFilter == "next7days" || dateFilter == "upcoming")
            {
                query = query.OrderBy(s => s.StartTime);
            }
            else
            {
                query = query.OrderByDescending(s => s.StartTime);
            }

            var showtimes = await query
                .Select(s => new ShowtimeDto
                {
                    ShowtimeId = s.ShowtimeId,
                    StartTime = s.StartTime,
                    Price = s.Price,
                    MovieId = s.MovieId,
                    MovieTitle = s.Movie.Title,
                    MovieDuration = s.Movie.Duration,
                    MovieAgeRating = s.Movie.AgeRating,
                    RoomId = s.RoomId,
                    RoomName = s.Room.RoomName,
                    RoomType = s.Room.RoomType,
                    RoomPriceSurcharge = s.Room.PriceSurcharge,
                    TheaterId = s.Room.TheaterId,
                    TheaterName = s.Room.Theater.TheaterName,
                    TheaterTier = s.Room.Theater.Tier
                })
                .ToListAsync();

            ViewBag.Movies = await _context.Movies
                .AsNoTracking()
                .Where(m => m.Status != "Ended")
                .OrderBy(m => m.Title)
                .ToListAsync();

            ViewBag.Theaters = await _context.Theaters
                .AsNoTracking()
                .Where(t => t.IsActive)
                .OrderBy(t => t.TheaterName)
                .ToListAsync();

            ViewBag.Rooms = await _context.Rooms
                .AsNoTracking()
                .Include(r => r.Theater)
                .Where(r => r.IsActive && r.Theater.IsActive)
                .OrderBy(r => r.Theater.TheaterName).ThenBy(r => r.RoomName)
                .ToListAsync();

            ViewBag.SelectedMovieId = movieId;
            ViewBag.SelectedTheaterId = theaterId;
            ViewBag.SelectedDateFilter = dateFilter ?? "all";
            ViewBag.SearchTerm = search;

            ViewBag.TotalUpcoming = await _context.Showtimes.AsNoTracking().CountAsync(s => s.StartTime >= nowVn);
            ViewBag.TotalToday = await _context.Showtimes.AsNoTracking().CountAsync(s => s.StartTime >= todayStart && s.StartTime <= todayEnd);

            return View(showtimes);
        }

        // GET: /Admin/Showtimes/SuggestPrice?roomId=1&startTime=2026-12-12T19:00
        [HttpGet]
        public async Task<IActionResult> SuggestPrice(int roomId, DateTime? startTime)
        {
            if (roomId <= 0) return BadRequest();
            var targetTime = startTime ?? VietnamTime.Now;
            try
            {
                var quote = await _pricingService.CalculateShowtimeBasePriceAsync(roomId, targetTime);
                return Json(quote);
            }
            catch (InvalidOperationException ex)
            {
                return NotFound(new { message = ex.Message });
            }
        }

        // POST: /Admin/Showtimes/CreateShowtime
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateShowtime(int movieId, int roomId,
            DateTime startTime, decimal price)
        {
            if (movieId <= 0 || roomId <= 0)
            {
                TempData["Error"] = "Vui lòng điền đầy đủ thông tin suất chiếu.";
                return RedirectToAction(nameof(Index));
            }

            if (price <= 0)
            {
                var quote = await _pricingService.CalculateShowtimeBasePriceAsync(roomId, startTime);
                price = quote.BasePrice;
            }

            var movieForDuration = await _context.Movies.FindAsync(movieId);
            if (movieForDuration != null)
            {
                int buffer = Math.Max(0, _bookingOptions.ShowtimeCleaningBufferMinutes);
                var endTimeWithBuffer = startTime.AddMinutes(movieForDuration.Duration + buffer);
                var windowStart = startTime.AddHours(-8);
                var candidates = await _context.Showtimes
                    .AsNoTracking()
                    .Where(s => s.RoomId == roomId && s.StartTime >= windowStart && s.StartTime < endTimeWithBuffer)
                    .Select(s => new { s.StartTime, Duration = s.Movie.Duration })
                    .ToListAsync();

                bool overlapping = candidates.Any(s =>
                    s.StartTime < endTimeWithBuffer && startTime < s.StartTime.AddMinutes(s.Duration + buffer));
                if (overlapping)
                {
                    TempData["Error"] = $"Phòng chiếu bị trùng lịch hoặc chưa đủ thời gian dọn phòng ({buffer} phút) giữa các suất.";
                    return RedirectToAction(nameof(Index));
                }
            }

            var showtime = new Showtime
            {
                MovieId = movieId,
                RoomId = roomId,
                StartTime = startTime,
                Price = price
            };

            _context.Showtimes.Add(showtime);

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value,
                Action = "CREATE_SHOWTIME",
                EntityName = "Showtime",
                Details = $"Tạo suất chiếu cho phim ID={movieId}, phòng ID={roomId}, giờ chiếu={startTime:dd/MM/yyyy HH:mm}, giá={price:N0}đ",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = "/Admin/Showtimes/CreateShowtime"
            });

            await _context.SaveChangesAsync();
            TempData["Success"] = $"Đã thêm suất chiếu mới thành công (Giá cơ sở: {price:N0}₫).";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Admin/Showtimes/BulkCreateShowtimes
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BulkCreateShowtimes(int movieId, int roomId, DateTime fromDate, DateTime toDate, string timeSlotsCsv)
        {
            if (movieId <= 0 || roomId <= 0 || string.IsNullOrWhiteSpace(timeSlotsCsv))
            {
                TempData["Error"] = "Vui lòng chọn đầy đủ phim, phòng chiếu và các khung giờ.";
                return RedirectToAction(nameof(Index));
            }

            var startDay = fromDate.Date;
            var endDay = toDate.Date;
            if (endDay < startDay || (endDay - startDay).TotalDays > 31)
            {
                TempData["Error"] = "Khoảng ngày tạo lịch hàng loạt tối đa 31 ngày và ngày kết thúc >= ngày bắt đầu.";
                return RedirectToAction(nameof(Index));
            }

            var movie = await _context.Movies.FindAsync(movieId);
            if (movie == null)
            {
                TempData["Error"] = "Phim không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            var timeSlots = new List<TimeSpan>();
            foreach (var raw in timeSlotsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TimeSpan.TryParse(raw, out var ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
                    timeSlots.Add(ts);
            }
            timeSlots = timeSlots.Distinct().OrderBy(t => t).ToList();
            if (timeSlots.Count == 0)
            {
                TempData["Error"] = "Không tìm thấy khung giờ hợp lệ (VD: 09:30, 12:30, 15:30, 18:30, 21:15).";
                return RedirectToAction(nameof(Index));
            }

            int buffer = Math.Max(0, _bookingOptions.ShowtimeCleaningBufferMinutes);
            var existingSlots = await _context.Showtimes
                .AsNoTracking()
                .Where(s => s.RoomId == roomId && s.StartTime >= startDay.AddDays(-1) && s.StartTime < endDay.AddDays(2))
                .Select(s => new { s.StartTime, Duration = s.Movie.Duration })
                .ToListAsync();

            var occupiedWindows = existingSlots
                .Select(s => (Start: s.StartTime, End: s.StartTime.AddMinutes(s.Duration + buffer)))
                .ToList();

            int createdCount = 0;
            int skippedCount = 0;
            for (var d = startDay; d <= endDay; d = d.AddDays(1))
            {
                foreach (var ts in timeSlots)
                {
                    var slotStart = DateTime.SpecifyKind(d.Add(ts), DateTimeKind.Unspecified);
                    var slotEnd = slotStart.AddMinutes(movie.Duration + buffer);

                    bool conflict = occupiedWindows.Any(w => w.Start < slotEnd && slotStart < w.End);
                    if (conflict)
                    {
                        skippedCount++;
                        continue;
                    }

                    var quote = await _pricingService.CalculateShowtimeBasePriceAsync(roomId, slotStart);
                    _context.Showtimes.Add(new Showtime
                    {
                        MovieId = movieId,
                        RoomId = roomId,
                        StartTime = slotStart,
                        Price = quote.BasePrice
                    });
                    occupiedWindows.Add((slotStart, slotEnd));
                    createdCount++;
                }
            }

            if (createdCount > 0)
            {
                _context.AuditLogs.Add(new AuditLog
                {
                    TimestampUtc = DateTime.UtcNow,
                    ActorUsername = User.Identity?.Name,
                    ActorRole = User.FindFirst(ClaimTypes.Role)?.Value,
                    Action = "BULK_CREATE_SHOWTIMES",
                    EntityName = "Showtime",
                    Details = $"Tạo hàng loạt {createdCount} suất (bỏ qua {skippedCount} suất trùng lịch) cho phim '{movie.Title}', phòng ID={roomId}, từ {startDay:dd/MM} đến {endDay:dd/MM/yyyy}",
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    Path = "/Admin/Showtimes/BulkCreateShowtimes"
                });
                await _context.SaveChangesAsync();
            }

            TempData["Success"] = $"Đã tạo {createdCount} suất chiếu tự động tính giá (bỏ qua {skippedCount} khung giờ bị trùng/chưa đủ buffer {buffer} phút).";
            return RedirectToAction(nameof(Index));
        }

        // GET: /Admin/Showtimes/GetShowtime/5 (AJAX)
        [HttpGet]
        public async Task<IActionResult> GetShowtime(int id)
        {
            var st = await _context.Showtimes
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShowtimeId == id);
            if (st == null) return NotFound();
            return Json(new
            {
                st.ShowtimeId,
                st.MovieId,
                st.RoomId,
                StartTime = st.StartTime.ToString("yyyy-MM-ddTHH:mm"),
                st.Price
            });
        }

        // POST: /Admin/Showtimes/EditShowtime
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditShowtime(int showtimeId, int movieId,
            int roomId, DateTime startTime, decimal price)
        {
            var showtime = await _context.Showtimes.FindAsync(showtimeId);
            if (showtime == null)
            {
                TempData["Error"] = "Không tìm thấy suất chiếu.";
                return RedirectToAction(nameof(Index));
            }

            var nowVn = VietnamTime.Now;
            bool hasActiveTickets = await _context.Tickets.AnyAsync(t => t.ShowtimeId == showtimeId
                && (t.Status == StatusConstants.Ticket.Booked
                    || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > nowVn))));

            if (hasActiveTickets && showtime.RoomId != roomId)
            {
                TempData["Error"] = "Không thể đổi phòng chiếu khi suất chiếu đã có vé đặt hoặc đang có khách giữ ghế.";
                return RedirectToAction(nameof(Index));
            }

            if (price <= 0)
            {
                var quote = await _pricingService.CalculateShowtimeBasePriceAsync(roomId, startTime);
                price = quote.BasePrice;
            }

            var movieForDuration = await _context.Movies.FindAsync(movieId);
            if (movieForDuration != null)
            {
                int buffer = Math.Max(0, _bookingOptions.ShowtimeCleaningBufferMinutes);
                var endTimeWithBuffer = startTime.AddMinutes(movieForDuration.Duration + buffer);
                var windowStart = startTime.AddHours(-8);
                var candidates = await _context.Showtimes
                    .AsNoTracking()
                    .Where(s => s.RoomId == roomId
                        && s.ShowtimeId != showtimeId
                        && s.StartTime >= windowStart
                        && s.StartTime < endTimeWithBuffer)
                    .Select(s => new { s.StartTime, Duration = s.Movie.Duration })
                    .ToListAsync();

                bool overlapping = candidates.Any(s =>
                    s.StartTime < endTimeWithBuffer && startTime < s.StartTime.AddMinutes(s.Duration + buffer));
                if (overlapping)
                {
                    TempData["Error"] = $"Phòng chiếu bị trùng lịch hoặc chưa đủ thời gian dọn phòng ({buffer} phút) giữa các suất.";
                    return RedirectToAction(nameof(Index));
                }
            }

            var oldTime = showtime.StartTime;
            var oldPrice = showtime.Price;
            showtime.MovieId = movieId;
            showtime.RoomId = roomId;
            showtime.StartTime = startTime;
            showtime.Price = price;

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value,
                Action = "EDIT_SHOWTIME",
                EntityName = "Showtime",
                EntityId = showtimeId.ToString(),
                Details = $"Cập nhật suất chiếu #{showtimeId}: Giờ cũ={oldTime:dd/MM/yyyy HH:mm} -> Giờ mới={startTime:dd/MM/yyyy HH:mm}, giá {oldPrice:N0}đ -> {price:N0}đ",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = "/Admin/Showtimes/EditShowtime"
            });

            await _context.SaveChangesAsync();
            TempData["Success"] = "Đã cập nhật suất chiếu thành công.";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Admin/Showtimes/DeleteShowtime/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeleteShowtime(int id)
        {
            var showtime = await _context.Showtimes.FirstOrDefaultAsync(s => s.ShowtimeId == id);

            if (showtime == null)
            {
                TempData["Error"] = "Không tìm thấy suất chiếu.";
                return RedirectToAction(nameof(Index));
            }

            var nowVn = VietnamTime.Now;
            var hasActiveTickets = await _context.Tickets.AnyAsync(t => t.ShowtimeId == id
                && (t.Status == StatusConstants.Ticket.Booked
                    || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > nowVn))));
            if (hasActiveTickets)
            {
                TempData["Error"] = "Không thể xoá suất chiếu đang có vé đã đặt hoặc khách đang giữ chỗ.";
                return RedirectToAction(nameof(Index));
            }

            _context.Showtimes.Remove(showtime);

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value,
                Action = "DELETE_SHOWTIME",
                EntityName = "Showtime",
                EntityId = id.ToString(),
                Details = $"Xoá suất chiếu #{id} (Phim ID={showtime.MovieId}, Bắt đầu={showtime.StartTime:dd/MM/yyyy HH:mm})",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = "/Admin/Showtimes/DeleteShowtime"
            });

            await _context.SaveChangesAsync();
            TempData["Success"] = "Đã xoá suất chiếu thành công.";
            return RedirectToAction(nameof(Index));
        }
    }
}
