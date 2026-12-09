using CinemaManagement.Data;
using CinemaManagement.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class AuditLogsController : Controller
    {
        private readonly CinemaDbContext _context;

        public AuditLogsController(CinemaDbContext context) => _context = context;

        // GET: /Admin/AuditLogs
        public async Task<IActionResult> Index(
            string? actionFilter,
            string? actor,
            string? search,
            DateTime? fromDate,
            DateTime? toDate,
            int page = 1)
        {
            const int pageSize = 50;
            if (page < 1) page = 1;

            var query = _context.AuditLogs.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(actionFilter))
                query = query.Where(a => a.Action == actionFilter.Trim());

            if (!string.IsNullOrWhiteSpace(actor))
            {
                var actorTerm = actor.Trim().ToLower();
                query = query.Where(a => a.ActorUsername != null && a.ActorUsername.ToLower().Contains(actorTerm));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(a => (a.Details != null && a.Details.ToLower().Contains(term))
                                      || (a.EntityName != null && a.EntityName.ToLower().Contains(term))
                                      || (a.Path != null && a.Path.ToLower().Contains(term))
                                      || (a.IpAddress != null && a.IpAddress.Contains(term)));
            }

            if (fromDate.HasValue)
            {
                var fromUtc = VietnamTime.EnsureUtc(fromDate.Value.Date);
                query = query.Where(a => a.TimestampUtc >= fromUtc);
            }

            if (toDate.HasValue)
            {
                var toUtc = VietnamTime.EnsureUtc(toDate.Value.Date.AddDays(1));
                query = query.Where(a => a.TimestampUtc < toUtc);
            }

            int totalCount = await query.CountAsync();
            int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            if (page > totalPages) page = totalPages;

            var logs = await query
                .OrderByDescending(a => a.TimestampUtc)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.Actions = await _context.AuditLogs
                .AsNoTracking()
                .Select(a => a.Action)
                .Distinct()
                .OrderBy(a => a)
                .ToListAsync();

            ViewBag.ActionFilter = actionFilter;
            ViewBag.Actor = actor;
            ViewBag.Search = search;
            ViewBag.FromDate = fromDate?.ToString("yyyy-MM-dd");
            ViewBag.ToDate = toDate?.ToString("yyyy-MM-dd");
            ViewBag.TotalCount = totalCount;
            ViewBag.Page = page;
            ViewBag.TotalPages = totalPages;

            return View(logs);
        }
    }
}
