using CinemaManagement.Data;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class RevenueController : Controller
    {
        private readonly CinemaDbContext _context;

        public RevenueController(CinemaDbContext context) => _context = context;

        public sealed record TheaterRevenueRow(string TheaterName, int TicketCount, decimal TotalRevenue);
        public sealed record RoomTypeRevenueRow(string RoomTypeLabel, int TicketCount, decimal TotalRevenue);
        public sealed record ChannelRevenueRow(string Channel, int OrderCount, decimal TotalRevenue);

        // GET: /Admin/Revenue
        public async Task<IActionResult> Index(int? year)
        {
            int currentYear = CinemaManagement.Helpers.VietnamTime.Now.Year;
            int selectedYear = year is >= 2 and <= 9998 ? year.Value : currentYear;

            var yearStart = new DateTime(selectedYear, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
            var yearEnd = yearStart.AddYears(1);

            var yearPayments = await _context.Payments
                .AsNoTracking()
                .Where(p => p.Status == StatusConstants.Payment.Completed && p.PaidAt >= yearStart && p.PaidAt < yearEnd)
                .Select(p => new { p.PaidAt, p.Amount })
                .ToListAsync();

            var monthlyRevenue = yearPayments
                .GroupBy(p => p.PaidAt.Month)
                .Select(g => new { Month = g.Key, Total = g.Sum(p => p.Amount), Count = g.Count() })
                .ToList();

            ViewBag.TotalRevenue = await _context.Payments
                .AsNoTracking()
                .Where(p => p.Status == StatusConstants.Payment.Completed)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            ViewBag.YearRevenue = monthlyRevenue.Sum(m => m.Total);

            ViewBag.YearTickets = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Status == StatusConstants.Ticket.Booked && t.BookingTime >= yearStart && t.BookingTime < yearEnd)
                .CountAsync();

            ViewBag.TotalPaidTickets = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Status == StatusConstants.Ticket.Booked
                         && ((t.BookingOrder != null && t.BookingOrder.Payment != null && t.BookingOrder.Payment.Status == StatusConstants.Payment.Completed)
                             || (t.Payment != null && t.Payment.Status == StatusConstants.Payment.Completed)))
                .CountAsync();

            var chartData = Enumerable.Range(1, 12)
                .Select(m => new
                {
                    Month = m,
                    Total = monthlyRevenue.FirstOrDefault(x => x.Month == m)?.Total ?? 0m,
                    Count = monthlyRevenue.FirstOrDefault(x => x.Month == m)?.Count ?? 0
                }).ToList();

            ViewBag.ChartLabels = chartData.Select(c => $"T{c.Month}").ToArray();
            ViewBag.ChartRevenue = chartData.Select(c => c.Total).ToArray();
            ViewBag.ChartTickets = chartData.Select(c => c.Count).ToArray();

            // Aggregate once in PostgreSQL before computing the three report breakdowns.
            var paidTickets = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Status == StatusConstants.Ticket.Booked
                         && ((t.BookingOrder != null && t.BookingOrder.Payment != null && t.BookingOrder.Payment.Status == StatusConstants.Payment.Completed && t.BookingOrder.Payment.PaidAt >= yearStart && t.BookingOrder.Payment.PaidAt < yearEnd)
                             || (t.Payment != null && t.Payment.Status == StatusConstants.Payment.Completed && t.Payment.PaidAt >= yearStart && t.Payment.PaidAt < yearEnd)))
                .Select(t => new
                {
                    t.Showtime.Movie.MovieId,
                    t.Showtime.Movie.Title,
                    t.Showtime.Movie.PosterUrl,
                    TheaterName = t.Showtime.Room.Theater.TheaterName,
                    RoomType = t.Showtime.Room.RoomType,
                    Amount = t.UnitPrice > 0
                        ? t.UnitPrice
                        : (t.Payment != null ? t.Payment.Amount : t.Showtime.Price)
                })
                .GroupBy(t => new { t.MovieId, t.Title, t.PosterUrl, t.TheaterName, t.RoomType })
                .Select(g => new
                {
                    g.Key.MovieId, g.Key.Title, g.Key.PosterUrl, g.Key.TheaterName, g.Key.RoomType,
                    Amount = g.Sum(t => t.Amount), Tickets = g.Count()
                })
                .ToListAsync();

            var topMovies = paidTickets
                .GroupBy(x => new { x.MovieId, x.Title, x.PosterUrl })
                .Select(g => new MovieRevenueDto
                {
                    MovieId = g.Key.MovieId,
                    MovieTitle = g.Key.Title,
                    PosterUrl = g.Key.PosterUrl,
                    TotalRevenue = g.Sum(x => x.Amount),
                    TicketCount = g.Sum(x => x.Tickets)
                })
                .OrderByDescending(x => x.TotalRevenue)
                .Take(10)
                .ToList();

            ViewBag.TopMovies = topMovies;

            ViewBag.RevenueByTheater = paidTickets
                .GroupBy(x => x.TheaterName)
                .Select(g => new TheaterRevenueRow(g.Key, g.Sum(x => x.Tickets), g.Sum(x => x.Amount)))
                .OrderByDescending(r => r.TotalRevenue)
                .ToList();

            ViewBag.RevenueByRoomType = paidTickets
                .GroupBy(x => x.RoomType)
                .Select(g => new RoomTypeRevenueRow(StatusConstants.RoomType.GetDisplayName(g.Key), g.Sum(x => x.Tickets), g.Sum(x => x.Amount)))
                .OrderByDescending(r => r.TotalRevenue)
                .ToList();

            var completedOrdersYear = await _context.BookingOrders
                .AsNoTracking()
                .Where(o => o.Status == StatusConstants.Order.Completed
                         && o.Payment != null
                         && o.Payment.Status == StatusConstants.Payment.Completed
                         && o.Payment.PaidAt >= yearStart
                         && o.Payment.PaidAt < yearEnd)
                .GroupBy(o => o.BookingChannel)
                .Select(g => new ChannelRevenueRow(g.Key, g.Count(), g.Sum(x => x.TotalAmount)))
                .ToListAsync();

            ViewBag.RevenueByChannel = completedOrdersYear
                .OrderByDescending(c => c.TotalRevenue)
                .ToList();

            ViewBag.YearComboRevenue = await _context.BookingOrderCombos
                .AsNoTracking()
                .Where(c => c.BookingOrder.Status == StatusConstants.Order.Completed
                         && c.BookingOrder.Payment != null
                         && c.BookingOrder.Payment.Status == StatusConstants.Payment.Completed
                         && c.BookingOrder.Payment.PaidAt >= yearStart
                         && c.BookingOrder.Payment.PaidAt < yearEnd)
                .SumAsync(c => (decimal?)(c.Quantity * c.UnitPrice)) ?? 0m;

            var byMethod = await _context.Payments
                .AsNoTracking()
                .Where(p => p.Status == StatusConstants.Payment.Completed)
                .GroupBy(p => p.Method)
                .Select(g => new { Method = g.Key, Total = g.Sum(p => p.Amount), Count = g.Count() })
                .ToListAsync();
            ViewBag.PaymentMethods = byMethod;

            var minPaidAt = await _context.Payments
                .AsNoTracking()
                .MinAsync(p => (DateTime?)p.PaidAt);
            var maxPaidAt = await _context.Payments
                .AsNoTracking()
                .MaxAsync(p => (DateTime?)p.PaidAt);

            var availableYears = new List<int> { currentYear };
            if (minPaidAt.HasValue && maxPaidAt.HasValue)
            {
                for (int y = maxPaidAt.Value.Year; y >= minPaidAt.Value.Year; y--)
                {
                    if (!availableYears.Contains(y))
                        availableYears.Add(y);
                }
            }
            availableYears = availableYears.OrderByDescending(y => y).ToList();
            ViewBag.AvailableYears = availableYears;
            ViewBag.SelectedYear = selectedYear;

            return View();
        }

        // GET: /Admin/Revenue/ExportCsv?year=2026
        [HttpGet]
        public async Task<IActionResult> ExportCsv(int? year)
        {
            int selectedYear = year ?? CinemaManagement.Helpers.VietnamTime.Now.Year;
            var yearStart = new DateTime(selectedYear, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
            var yearEnd = yearStart.AddYears(1);

            var orders = await _context.BookingOrders
                .AsNoTracking()
                .Where(o => o.Status == StatusConstants.Order.Completed
                         && o.Payment != null
                         && o.Payment.Status == StatusConstants.Payment.Completed
                         && o.Payment.PaidAt >= yearStart
                         && o.Payment.PaidAt < yearEnd)
                .OrderByDescending(o => o.Payment!.PaidAt)
                .Include(o => o.Payment)
                .Include(o => o.Showtime).ThenInclude(s => s.Movie)
                .Include(o => o.Showtime).ThenInclude(s => s.Room).ThenInclude(r => r.Theater)
                .Include(o => o.Tickets).ThenInclude(t => t.Seat)
                .Include(o => o.Combos).ThenInclude(c => c.ComboItem)
                .ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("BookingCode,PaidAt,Channel,Method,MovieTitle,TheaterName,RoomName,RoomType,Showtime,Seats,Combos,TotalAmount");

            foreach (var o in orders)
            {
                var seats = string.Join(" ", o.Tickets.Select(t => t.Seat?.SeatNumber ?? ""));
                var combos = string.Join("; ", o.Combos.Select(c => $"{c.ComboItem?.Name} x{c.Quantity}"));
                var line = string.Join(",",
                    CsvSafe(o.BookingCode),
                    CsvSafe(o.Payment?.PaidAt.ToString("yyyy-MM-dd HH:mm:ss")),
                    CsvSafe(o.BookingChannel),
                    CsvSafe(o.Payment?.Method),
                    CsvSafe(o.Showtime?.Movie?.Title),
                    CsvSafe(o.Showtime?.Room?.Theater?.TheaterName),
                    CsvSafe(o.Showtime?.Room?.RoomName),
                    CsvSafe(o.Showtime?.Room?.RoomType),
                    CsvSafe(o.Showtime?.StartTime.ToString("yyyy-MM-dd HH:mm")),
                    CsvSafe(seats),
                    CsvSafe(combos),
                    o.TotalAmount.ToString("F0"));
                sb.AppendLine(line);
            }

            var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            var bytes = utf8Bom.GetBytes(sb.ToString());
            return File(bytes, "text/csv; charset=utf-8", $"doanh-thu-cinemahub-{selectedYear}.csv");
        }

        /// <summary>
        /// Chống CSV Formula Injection (=, +, -, @, tab, CR) và escape dấu ngoặc kép chuẩn RFC 4180.
        /// </summary>
        public static string CsvSafe(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            string s = value.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            string trimmed = s.TrimStart();
            if (trimmed.Length > 0 && (trimmed[0] == '=' || trimmed[0] == '+' || trimmed[0] == '-' || trimmed[0] == '@' || s[0] == '\t'))
            {
                s = "'" + s;
            }
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
