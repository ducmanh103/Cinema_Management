using System.Diagnostics;
using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CinemaManagement.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly IMovieService _movieService;
        private readonly IShowtimeService _showtimes;
        private readonly CinemaDbContext _context;
        private readonly IMemoryCache _cache;

        public HomeController(ILogger<HomeController> logger, IMovieService movieService,
            IShowtimeService showtimes, CinemaDbContext context, IMemoryCache cache)
        {
            _logger = logger;
            _movieService = movieService;
            _showtimes = showtimes;
            _context = context;
            _cache = cache;
        }

        public async Task<IActionResult> Index()
        {
            var films = await _movieService.GetAllMoviesAsync();
            var now = VietnamTime.Now;
            var end = now.Date.AddDays(7);
            var shows = await _cache.GetOrCreateAsync("cinema.public.week", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(45);
                entry.Size = 1;
                return await _showtimes.GetBookableAsync(now, end);
            });
            var upcoming = shows!.Where(s => s.StartTime > now).ToList();
            var onSale = upcoming.Select(s => s.MovieId).ToHashSet();
            var current = films.Where(m => m.Status == "Now Showing").ToList();
            var soon = films.Where(m => m.Status == "Coming Soon").ToList();
            var featured = current.Concat(soon)
                .Where(m => !string.IsNullOrWhiteSpace(m.BannerUrl) || !string.IsNullOrWhiteSpace(m.PosterUrl))
                .OrderByDescending(m => onSale.Contains(m.MovieId))
                .ThenByDescending(m => m.BookedTicketCount)
                .ThenByDescending(m => m.BannerUrl != m.PosterUrl)
                .Take(5).ToList();

            var theaters = await _context.Theaters.AsNoTracking()
                .Where(t => t.IsActive).OrderBy(t => t.City).ThenBy(t => t.TheaterName)
                .Select(t => new TheaterCardDto
                {
                    TheaterId = t.TheaterId, TheaterName = t.TheaterName, Address = t.Address,
                    City = t.City, RoomCount = t.Rooms.Count(r => r.IsActive)
                }).ToListAsync();

            return View(new HomeLandingViewModel
            {
                FeaturedMovies = featured,
                NowShowing = current,
                ComingSoon = soon,
                TopBoxOffice = current.Where(m => m.BookedTicketCount > 0)
                    .OrderByDescending(m => m.BookedTicketCount).Take(5).ToList(),
                Genres = current.Concat(soon).SelectMany(m => m.Genres)
                    .Where(g => !string.IsNullOrWhiteSpace(g)).Distinct().Order().ToList(),
                Theaters = theaters,
                UpcomingShowtimes = upcoming
            });
        }

        public async Task<IActionResult> Theaters()
        {
            ViewData["Title"] = "Hệ thống Rạp";

            var today = CinemaManagement.Helpers.VietnamTime.Today;
            var now = CinemaManagement.Helpers.VietnamTime.Now;
            var tomorrow = today.AddDays(1);

            var theaters = await _context.Theaters
                .AsNoTracking()
                .Where(t => t.IsActive)
                .Select(t => new
                {
                    t.TheaterId,
                    t.TheaterName,
                    t.Address,
                    t.City,
                    t.Tier,
                    t.BasePrice,
                    RoomTypes = t.Rooms.Where(r => r.IsActive).Select(r => r.RoomType).Distinct().ToList(),
                    RoomCount  = t.Rooms.Count(r => r.IsActive),
                    SeatCount  = t.Rooms.Where(r => r.IsActive).Sum(r => (int?)r.SeatCount) ?? 0,
                    // Suất chiếu hôm nay
                    ShowtimesToday = t.Rooms
                        .SelectMany(r => r.Showtimes)
                        .Count(s => s.StartTime >= today && s.StartTime < tomorrow),
                    // Số phim đang chiếu tại rạp này (7 ngày tới)
                    MoviesNow = t.Rooms
                        .SelectMany(r => r.Showtimes)
                        .Where(s => s.StartTime >= now && s.StartTime <= tomorrow.AddDays(6))
                        .Select(s => s.MovieId)
                        .Distinct()
                        .Count(),
                    // Suất chiếu sắp tới gần nhất (để hiện "Suất chiếu tiếp theo")
                    NextShowtime = t.Rooms
                        .SelectMany(r => r.Showtimes)
                        .Where(s => s.StartTime >= now)
                        .OrderBy(s => s.StartTime)
                        .Select(s => (DateTime?)s.StartTime)
                        .FirstOrDefault()
                })
                .OrderBy(t => t.TheaterId)
                .ToListAsync();

            // Tổng số suất chiếu & phim trên toàn hệ thống
            ViewBag.TotalShowtimesToday = theaters.Sum(t => t.ShowtimesToday);
            ViewBag.TotalMovies         = theaters.Sum(t => t.MoviesNow);
            ViewBag.TotalTheaters       = theaters.Count;
            ViewBag.TotalSeats          = theaters.Sum(t => t.SeatCount);

            return View(theaters);
        }

        public IActionResult News()
        {
            ViewData["Title"] = "Tin tức Điện ảnh";
            return View();
        }

        public IActionResult About()
        {
            ViewData["Title"] = "Giới thiệu CinemaHub";
            return View();
        }

        public IActionResult Privacy()
        {
            ViewData["Title"] = "Chính sách Bảo vệ Dữ liệu Cá nhân";
            return View();
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            var exFeature = HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
            if (exFeature?.Error != null)
            {
                _logger.LogError(exFeature.Error, "Unhandled exception on path {Path}", exFeature.Path);
                var innerDetail = exFeature.Error.InnerException != null
                    ? $" | Inner: {exFeature.Error.InnerException.GetType().Name}: {exFeature.Error.InnerException.Message}"
                    : string.Empty;
                HttpContext.RequestServices.GetService<ISecurityAlertService>()?.EnqueueAlert(new SecurityAlert(
                    SecurityAlertLevel.Critical,
                    "UNHANDLED_SERVER_EXCEPTION",
                    "Lỗi hệ thống 500 chưa xử lý (Unhandled Exception)",
                    $"{exFeature.Error.GetType().Name}: {exFeature.Error.Message}{innerDetail}",
                    IpAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
                    Username: User.Identity?.Name,
                    Path: exFeature.Path));
            }
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
