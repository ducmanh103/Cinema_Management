using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace CinemaManagement.Services
{
    public class ShowtimeService : IShowtimeService
    {
        private readonly CinemaDbContext _context;
        private readonly IPricingService _pricingService;

        public ShowtimeService(CinemaDbContext context, IPricingService pricingService)
        {
            _context = context;
            _pricingService = pricingService;
        }

        private static IQueryable<ShowtimeDto> ProjectShowtimes(IQueryable<Showtime> query, DateTime now)
        {
            return query.Select(s => new ShowtimeDto
            {
                ShowtimeId = s.ShowtimeId,
                StartTime = s.StartTime,
                Price = s.Price,
                MovieId = s.MovieId,
                MovieTitle = s.Movie.Title,
                MoviePosterUrl = s.Movie.PosterUrl,
                MovieDuration = s.Movie.Duration,
                MovieAgeRating = s.Movie.AgeRating,
                RoomId = s.RoomId,
                RoomName = s.Room.RoomName,
                RoomType = s.Room.RoomType,
                RoomPriceSurcharge = s.Room.PriceSurcharge,
                TheaterId = s.Room.TheaterId,
                TheaterName = s.Room.Theater.TheaterName,
                TheaterAddress = s.Room.Theater.Address,
                TheaterTier = s.Room.Theater.Tier,
                AvailableSeats = s.Room.Seats.Count(seat => seat.Status == StatusConstants.SeatStatus.Active)
                               - s.Tickets.Count(t => t.Status == StatusConstants.Ticket.Booked
                                   || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > now)))
            });
        }

        internal static IQueryable<ShowtimeDto> Bookable(IQueryable<Showtime> shows, DateTime now, DateTime from, DateTime until)
        {
            var start = from > now ? from : now;
            var active = shows.Where(s => s.Room.IsActive && s.Room.Theater.IsActive
                && s.StartTime >= start && s.StartTime < until);
            return ProjectShowtimes(active, now).Where(s => s.AvailableSeats > 0);
        }

        public async Task<List<ShowtimeDto>> GetBookableAsync(DateTime from, DateTime until, int? movieId = null, int? theaterId = null, int? limit = null)
        {
            var shows = Bookable(_context.Showtimes.AsNoTracking(), VietnamTime.Now, from, until);
            if (movieId.HasValue) shows = shows.Where(s => s.MovieId == movieId.Value);
            if (theaterId.HasValue) shows = shows.Where(s => s.TheaterId == theaterId.Value);

            var available = shows.OrderBy(s => s.StartTime).ThenBy(s => s.ShowtimeId);
            return await (limit.HasValue ? available.Take(limit.Value) : available).ToListAsync();
        }

        public async Task<List<ShowtimeDto>> GetShowtimesByMovieAsync(int movieId)
        {
            var now = VietnamTime.Now;
            return await ProjectShowtimes(
                    _context.Showtimes.AsNoTracking().Where(s => s.MovieId == movieId && s.StartTime >= now),
                    now)
                .OrderBy(s => s.StartTime)
                .ToListAsync();
        }

        public async Task<List<ShowtimeDto>> GetShowtimesByMovieAndFiltersAsync(int movieId, DateTime? date, int? theaterId)
        {
            var now = VietnamTime.Now;
            var query = _context.Showtimes
                .AsNoTracking()
                .Where(s => s.MovieId == movieId && s.StartTime >= now);

            if (date.HasValue)
            {
                var start = date.Value.Date;
                var end = start.AddDays(1);
                query = query.Where(s => s.StartTime >= start && s.StartTime < end);
            }

            if (theaterId.HasValue)
                query = query.Where(s => s.Room.TheaterId == theaterId.Value);

            return await ProjectShowtimes(query, now)
                .OrderBy(s => s.StartTime)
                .ToListAsync();
        }

        public async Task<List<ShowtimeDto>> GetShowtimesByDateAsync(DateTime date)
        {
            var now = VietnamTime.Now;
            var start = date.Date;
            var end = start.AddDays(1);
            return await ProjectShowtimes(
                    _context.Showtimes.AsNoTracking().Where(s => s.StartTime >= start && s.StartTime < end),
                    now)
                .OrderBy(s => s.StartTime)
                .ToListAsync();
        }

        public async Task<List<ShowtimeDto>> GetShowtimesByTheaterAsync(int theaterId)
        {
            var now = VietnamTime.Now;
            return await ProjectShowtimes(
                    _context.Showtimes.AsNoTracking().Where(s => s.Room.TheaterId == theaterId && s.StartTime >= now),
                    now)
                .OrderBy(s => s.StartTime)
                .ToListAsync();
        }

        public async Task<List<ShowtimeDto>> GetShowtimesByDateAndTheaterAsync(DateTime date, int? theaterId)
        {
            var now = VietnamTime.Now;
            var startOfDay = date.Date;
            var endOfDay = startOfDay.AddDays(1);
            var query = _context.Showtimes
                .AsNoTracking()
                .Where(s => s.StartTime >= startOfDay && s.StartTime < endOfDay);

            if (theaterId.HasValue)
                query = query.Where(s => s.Room.TheaterId == theaterId.Value);

            return await ProjectShowtimes(query, now)
                .OrderBy(s => s.StartTime)
                .ToListAsync();
        }

        public async Task<ShowtimeDto?> GetShowtimeByIdAsync(int id)
        {
            var now = VietnamTime.Now;
            return await ProjectShowtimes(
                    _context.Showtimes.AsNoTracking().Where(s => s.ShowtimeId == id),
                    now)
                .FirstOrDefaultAsync();
        }

        public async Task<List<SeatStatusDto>> GetSeatStatusAsync(int showtimeId, int? currentUserId = null)
        {
            var showtime = await _context.Showtimes
                .AsNoTracking()
                .Include(s => s.Room)
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId);

            if (showtime == null || showtime.Room == null)
                return new List<SeatStatusDto>();

            var now = VietnamTime.Now;
            var activeTickets = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.ShowtimeId == showtimeId
                         && (t.Status == StatusConstants.Ticket.Booked
                             || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > now))))
                .Select(t => new { t.SeatId, t.Status, t.UserId, t.HeldUntil })
                .ToListAsync();

            var ticketMap = activeTickets
                .GroupBy(t => t.SeatId)
                .ToDictionary(g => g.Key, g => g.First());

            var seats = await _context.Seats
                .AsNoTracking()
                .Where(s => s.RoomId == showtime.RoomId && s.Status != StatusConstants.SeatStatus.Disabled)
                .OrderBy(s => s.RowIndex)
                .ThenBy(s => s.ColIndex)
                .ThenBy(s => s.SeatId)
                .ToListAsync();

            var seatPrices = await _pricingService.CalculateSeatPricesAsync(showtime, showtime.Room, seats);

            var result = new List<SeatStatusDto>(seats.Count);
            foreach (var s in seats)
            {
                bool isMaintenance = !string.Equals(s.Status, StatusConstants.SeatStatus.Active, StringComparison.OrdinalIgnoreCase);
                ticketMap.TryGetValue(s.SeatId, out var tk);

                string seatState;
                bool isBooked;
                bool heldByMe = false;
                DateTime? heldUntilUtc = null;

                if (isMaintenance)
                {
                    seatState = StatusConstants.SeatStatus.Maintenance;
                    isBooked = true;
                }
                else if (tk != null)
                {
                    if (tk.Status == StatusConstants.Ticket.Booked)
                    {
                        seatState = StatusConstants.Ticket.Booked;
                        isBooked = true;
                    }
                    else
                    {
                        seatState = StatusConstants.Ticket.Pending;
                        isBooked = true;
                        heldByMe = currentUserId.HasValue && tk.UserId == currentUserId.Value;
                        heldUntilUtc = tk.HeldUntil.HasValue ? VietnamTime.EnsureUtc(tk.HeldUntil.Value) : null;
                    }
                }
                else
                {
                    seatState = "Available";
                    isBooked = false;
                }

                result.Add(new SeatStatusDto
                {
                    SeatId = s.SeatId,
                    SeatNumber = s.SeatNumber,
                    RowLabel = string.IsNullOrEmpty(s.RowLabel) ? s.SeatNumber[..1] : s.RowLabel,
                    RowIndex = s.RowIndex,
                    ColIndex = s.ColIndex,
                    SeatType = s.SeatType,
                    CoupleGroupId = s.CoupleGroupId,
                    Status = s.Status,
                    Price = seatPrices.TryGetValue(s.SeatId, out var p) ? p : showtime.Price,
                    IsBooked = isBooked,
                    SeatState = seatState,
                    IsHeldByCurrentUser = heldByMe,
                    HeldUntilUtc = heldUntilUtc
                });
            }

            return result;
        }

        public async Task<ShowtimeDto> CreateShowtimeAsync(CreateShowtimeDto dto)
        {
            decimal resolvedPrice = dto.Price;
            if (resolvedPrice <= 0)
            {
                var quote = await _pricingService.CalculateShowtimeBasePriceAsync(dto.RoomId, dto.StartTime);
                resolvedPrice = quote.BasePrice;
            }

            var showtime = new Showtime
            {
                StartTime = dto.StartTime,
                Price = resolvedPrice,
                MovieId = dto.MovieId,
                RoomId = dto.RoomId
            };

            _context.Showtimes.Add(showtime);
            await _context.SaveChangesAsync();
            return (await GetShowtimeByIdAsync(showtime.ShowtimeId))!;
        }

        public async Task<bool> DeleteShowtimeAsync(int id)
        {
            var showtime = await _context.Showtimes.FindAsync(id);
            if (showtime == null) return false;

            var now = VietnamTime.Now;
            bool hasTickets = await _context.Tickets.AnyAsync(t => t.ShowtimeId == id
                && (t.Status == StatusConstants.Ticket.Booked
                    || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > now))));
            if (hasTickets)
                throw new InvalidOperationException("Không thể xoá suất chiếu có vé đã đặt hoặc đang giữ chỗ.");

            _context.Showtimes.Remove(showtime);
            await _context.SaveChangesAsync();
            return true;
        }
    }
}
