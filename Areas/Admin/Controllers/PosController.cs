using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin,Staff")]
    public class PosController : Controller
    {
        private readonly CinemaDbContext _context;
        private readonly IShowtimeService _showtimeService;

        public PosController(CinemaDbContext context, IShowtimeService showtimeService)
        {
            _context = context;
            _showtimeService = showtimeService;
        }

        // GET: /Admin/Pos
        public async Task<IActionResult> Index(int? theaterId, DateTime? date)
        {
            var targetDate = (date ?? VietnamTime.Today).Date;
            var endDate = targetDate.AddDays(1);
            var cutoff = VietnamTime.Now.AddMinutes(-15);

            var theaters = await _context.Theaters
                .AsNoTracking()
                .Where(t => t.IsActive)
                .OrderBy(t => t.TheaterName)
                .ToListAsync();

            var query = _context.Showtimes
                .AsNoTracking()
                .Include(s => s.Movie)
                .Include(s => s.Room).ThenInclude(r => r.Theater)
                .Where(s => s.StartTime >= targetDate && s.StartTime < endDate && s.StartTime >= cutoff);

            if (theaterId.HasValue && theaterId.Value > 0)
                query = query.Where(s => s.Room.TheaterId == theaterId.Value);

            var showtimes = await query
                .OrderBy(s => s.StartTime)
                .Select(s => new
                {
                    s.ShowtimeId,
                    s.StartTime,
                    s.Price,
                    MovieTitle = s.Movie.Title,
                    s.Movie.AgeRating,
                    RoomName = s.Room.RoomName,
                    RoomType = s.Room.RoomType,
                    TheaterName = s.Room.Theater.TheaterName
                })
                .ToListAsync();

            ViewBag.Theaters = theaters;
            ViewBag.SelectedTheaterId = theaterId;
            ViewBag.SelectedDate = targetDate;
            ViewBag.Showtimes = showtimes;
            ViewBag.ActiveCombos = await _context.ComboItems
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.DisplayOrder)
                .ThenBy(c => c.ComboItemId)
                .ToListAsync();
            return View();
        }

        // GET: /Admin/Pos/ShowtimeSeats?showtimeId=5
        [HttpGet]
        public async Task<IActionResult> ShowtimeSeats(int showtimeId)
        {
            var st = await _showtimeService.GetShowtimeByIdAsync(showtimeId);
            if (st == null) return NotFound();
            var seats = await _showtimeService.GetSeatStatusAsync(showtimeId);
            return Json(new { showtime = st, seats });
        }
    }
}
