namespace CinemaManagement.Models.ViewModels;

public record CinemaOption(int Id, string Name, string City);

public record ScheduleViewModel(
    DateTime Date, DateTime Today, int? MovieId, string? MovieTitle,
    int? TheaterId, List<CinemaOption> Theaters, List<ShowtimeDto> Shows, ShowtimeDto? Next);
