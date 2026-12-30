using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Services;

namespace CinemaManagement.Controllers
{
    public class MoviesController : Controller
    {
        private readonly CinemaDbContext _context;
        private readonly IMovieService _movieService;
        private readonly IShowtimeService _showtimes;

        public MoviesController(CinemaDbContext context, IMovieService movieService, IShowtimeService showtimes)
        {
            _context = context;
            _movieService = movieService;
            _showtimes = showtimes;
        }

        // GET: Movies (public listing)
        public async Task<IActionResult> Index()
        {
            var movies = await _movieService.GetAllMoviesAsync();
            return View(movies);
        }

        // GET: Movies/Details/5 (public details)
        public async Task<IActionResult> Details(int id)
        {
            var movie = await _context.Movies
                .AsNoTracking()
                .Include(m => m.MovieGenres).ThenInclude(mg => mg.Genre)
                .FirstOrDefaultAsync(m => m.MovieId == id);

            if (movie == null) return NotFound();

            ViewBag.Genres = movie.MovieGenres.Select(mg => mg.Genre.GenreName).ToList();
            var today = VietnamTime.Today;
            var first = (await _showtimes.GetBookableAsync(today, today.AddDays(14), id, limit: 1)).FirstOrDefault();
            ViewBag.Sessions = first == null ? new List<Models.ViewModels.ShowtimeDto>()
                : await _showtimes.GetBookableAsync(first.StartTime.Date, first.StartTime.Date.AddDays(1), id);

            int? currentUserId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;

            var reviews = await _context.MovieReviews
                .AsNoTracking()
                .Include(r => r.User)
                .Where(r => r.MovieId == id && !r.IsHidden)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var visibleReviews = reviews.Where(r => !r.IsHidden).ToList();
            ViewBag.Reviews = reviews;
            ViewBag.ReviewCount = visibleReviews.Count;
            ViewBag.AverageRating = visibleReviews.Count > 0 ? Math.Round(visibleReviews.Average(r => r.Rating), 1) : 0.0;

            if (currentUserId.HasValue)
            {
                var verifiedOrderId = await _context.BookingOrders
                    .AsNoTracking()
                    .Where(o => o.UserId == currentUserId.Value
                                && o.Status == StatusConstants.Order.Completed
                                && o.Showtime.MovieId == id)
                    .OrderByDescending(o => o.CreatedAt)
                    .Select(o => (int?)o.BookingOrderId)
                    .FirstOrDefaultAsync();

                bool hasVerifiedPurchase = verifiedOrderId.HasValue || await _context.Tickets
                    .AsNoTracking()
                    .AnyAsync(t => t.UserId == currentUserId.Value
                                && t.Status == StatusConstants.Ticket.Booked
                                && t.Showtime.MovieId == id);

                ViewBag.CanReview = hasVerifiedPurchase;
                ViewBag.MyReview = reviews.FirstOrDefault(r => r.UserId == currentUserId.Value);
            }
            else
            {
                ViewBag.CanReview = false;
                ViewBag.MyReview = null;
            }

            return View(movie);
        }

        // POST: Movies/SubmitReview
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitReview(int movieId, int rating, string? comment)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdClaim, out int userId)) return Unauthorized();

            bool movieExists = await _context.Movies.AsNoTracking().AnyAsync(m => m.MovieId == movieId);
            if (!movieExists) return NotFound();

            int clampedRating = Math.Clamp(rating, 1, 5);
            string? cleanComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
            if (cleanComment != null && cleanComment.Length > 1000)
            {
                cleanComment = cleanComment[..1000];
            }

            var verifiedOrderId = await _context.BookingOrders
                .AsNoTracking()
                .Where(o => o.UserId == userId
                            && o.Status == StatusConstants.Order.Completed
                            && o.Showtime.MovieId == movieId)
                .OrderByDescending(o => o.CreatedAt)
                .Select(o => (int?)o.BookingOrderId)
                .FirstOrDefaultAsync();

            bool hasVerifiedPurchase = verifiedOrderId.HasValue || await _context.Tickets
                .AsNoTracking()
                .AnyAsync(t => t.UserId == userId
                            && t.Status == StatusConstants.Ticket.Booked
                            && t.Showtime.MovieId == movieId);

            if (!hasVerifiedPurchase)
            {
                TempData["Error"] = "Chỉ khách hàng đã mua vé xem phim này mới có thể gửi đánh giá xác thực.";
                return RedirectToAction(nameof(Details), new { id = movieId });
            }

            var existing = await _context.MovieReviews
                .FirstOrDefaultAsync(r => r.MovieId == movieId && r.UserId == userId);

            if (existing != null)
            {
                existing.Rating = clampedRating;
                existing.Comment = cleanComment;
                existing.UpdatedAt = DateTime.UtcNow;
                existing.IsHidden = false;
                existing.BookingOrderId ??= verifiedOrderId;
                TempData["Success"] = "Đã cập nhật đánh giá xác thực của bạn.";
            }
            else
            {
                _context.MovieReviews.Add(new MovieReview
                {
                    MovieId = movieId,
                    UserId = userId,
                    BookingOrderId = verifiedOrderId,
                    Rating = clampedRating,
                    Comment = cleanComment,
                    IsVerifiedPurchase = true,
                    CreatedAt = DateTime.UtcNow
                });
                TempData["Success"] = "Cảm ơn bạn! Đánh giá xác thực đã được ghi nhận.";
            }

            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Details), new { id = movieId });
        }

        // POST: Movies/ToggleHideReview
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleHideReview(int reviewId, int movieId)
        {
            var review = await _context.MovieReviews.FindAsync(reviewId);
            if (review == null)
            {
                TempData["Error"] = "Không tìm thấy đánh giá.";
                return RedirectToAction(nameof(Details), new { id = movieId });
            }

            review.IsHidden = !review.IsHidden;
            int? actorId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorUserId = actorId,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value ?? "Admin",
                Action = review.IsHidden ? "Review.Hidden" : "Review.Shown",
                EntityName = "MovieReview",
                EntityId = reviewId.ToString(),
                Details = $"MovieId={movieId}, UserId={review.UserId}",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = HttpContext.Request.Path
            });

            await _context.SaveChangesAsync();
            TempData["Success"] = review.IsHidden ? "Đã ẩn đánh giá vi phạm." : "Đã hiển thị lại đánh giá.";
            return RedirectToAction(nameof(Details), new { id = movieId });
        }
    }
}
