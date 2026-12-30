using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models.ViewModels;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CinemaManagement.Controllers;

public class ShowtimesController(IShowtimeService showtimes, CinemaDbContext db) : Controller
{
    public async Task<IActionResult> Index(int? movieId, int? theaterId, DateTime? date)
    {
        var today = VietnamTime.Today;
        var selected = date?.Date ?? today;
        if (!ModelState.IsValid || selected < today || selected > today.AddDays(13))
            selected = today;

        var theaters = await db.Theaters.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.City).ThenBy(t => t.TheaterName)
            .Select(t => new CinemaOption(t.TheaterId, t.TheaterName, t.City ?? "")).ToListAsync();
        if (theaterId.HasValue && !theaters.Any(t => t.Id == theaterId)) return NotFound();
        string? title = null;
        if (movieId.HasValue)
        {
            title = await db.Movies.Where(m => m.MovieId == movieId).Select(m => m.Title).FirstOrDefaultAsync();
            if (title == null) return NotFound();
        }

        var shows = await showtimes.GetBookableAsync(selected, selected.AddDays(1), movieId, theaterId);
        ShowtimeDto? next = null;
        if (shows.Count == 0)
        {
            next = (await showtimes.GetBookableAsync(selected.AddDays(1), today.AddDays(14), movieId, theaterId, 1)).FirstOrDefault();
            // Only advance an implicit date. Respect dates selected in the calendar.
            if (date == null && next != null)
            {
                selected = next.StartTime.Date;
                shows = await showtimes.GetBookableAsync(selected, selected.AddDays(1), movieId, theaterId);
                next = null;
            }
        }
        return View(new ScheduleViewModel(selected, today, movieId, title, theaterId, theaters, shows, next));
    }
}
