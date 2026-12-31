using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace CinemaManagement.Models.ViewModels
{

    // ─────────── Movie DTOs ───────────
    public class MovieDto
    {
        public int MovieId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int Duration { get; set; }
        public string? Description { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public string? PosterUrl { get; set; }
        public string? BannerUrl { get; set; }
        public string? TrailerUrl { get; set; }
        public string AgeRating { get; set; } = "P";
        public string Status { get; set; } = string.Empty;
        public List<string> Genres { get; set; } = new();
        public bool HasShowtimes { get; set; }
        public int BookedTicketCount { get; set; }
        public double? AverageRating { get; set; }
        public bool IsHot => BookedTicketCount >= 5;
    }

    public class CreateMovieDto
    {
        [Required(ErrorMessage = "Tên phim không được để trống")]
        public string Title { get; set; } = string.Empty;
        public int Duration { get; set; }
        public string? Description { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public string? PosterUrl { get; set; }
        public string? BannerUrl { get; set; }
        public string? TrailerUrl { get; set; }
        public string AgeRating { get; set; } = "P";
        public string Status { get; set; } = "Now Showing";
        public List<int> GenreIds { get; set; } = new();
        public bool DownloadRemoteImages { get; set; } = false;
    }

    public class CreateMovieFormDto
    {
        [Required(ErrorMessage = "Tên phim không được để trống")]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;
        public int Duration { get; set; }
        public string? Description { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public string AgeRating { get; set; } = "P";
        public string Status { get; set; } = "Now Showing";
        public List<int> GenreIds { get; set; } = new();

        public string? PosterUrl { get; set; }
        public string? BannerUrl { get; set; }

        public IFormFile? PosterFile { get; set; }
        public IFormFile? BannerFile { get; set; }

        public bool DownloadRemotePoster { get; set; } = false;
        public bool DownloadRemoteBanner { get; set; } = false;
    }

    // ─────────── Showtime & Pricing DTOs ───────────
    public class ShowtimeDto
    {
        public int ShowtimeId { get; set; }
        public DateTime StartTime { get; set; }
        public decimal Price { get; set; }
        public int MovieId { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public string? MoviePosterUrl { get; set; }
        public int MovieDuration { get; set; }
        public string MovieAgeRating { get; set; } = "P";
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string RoomType { get; set; } = "Standard2D";
        public decimal RoomPriceSurcharge { get; set; }
        public int TheaterId { get; set; }
        public string TheaterName { get; set; } = string.Empty;
        public string? TheaterAddress { get; set; }
        public string TheaterTier { get; set; } = "Standard";
        public int AvailableSeats { get; set; }
    }

    public class CreateShowtimeDto
    {
        public DateTime StartTime { get; set; }
        public decimal Price { get; set; }
        public int MovieId { get; set; }
        public int RoomId { get; set; }
    }

    public class ShowtimePriceQuoteDto
    {
        public decimal BasePrice { get; set; }
        public decimal TheaterBasePrice { get; set; }
        public decimal RoomSurcharge { get; set; }
        public decimal DayTypeAdjustment { get; set; }
        public decimal TimeSlotAdjustment { get; set; }
        public string RoomType { get; set; } = "Standard2D";
        public string TheaterName { get; set; } = string.Empty;
        public string BreakdownLabel { get; set; } = string.Empty;
    }

    // ─────────── Seat DTOs ───────────
    public class SeatStatusDto
    {
        public int SeatId { get; set; }
        public string SeatNumber { get; set; } = string.Empty;
        public string RowLabel { get; set; } = string.Empty;
        public int RowIndex { get; set; }
        public int ColIndex { get; set; }
        public string SeatType { get; set; } = "Standard";
        public string? CoupleGroupId { get; set; }
        public string Status { get; set; } = "Active"; // Active, Maintenance, Disabled
        public decimal Price { get; set; }
        public bool IsBooked { get; set; }
        public string SeatState { get; set; } = "Available"; // Available, Pending, Booked, Maintenance
        public bool IsHeldByCurrentUser { get; set; }
        public DateTime? HeldUntilUtc { get; set; }
    }

    // ─────────── Ticket / Booking DTOs ───────────
    public class BookTicketDto
    {
        public int ShowtimeId { get; set; }
        public int SeatId { get; set; }
        public string PaymentMethod { get; set; } = "Cash";
    }

    public class OrderComboInputDto
    {
        public int ComboItemId { get; set; }
        public int Quantity { get; set; }
    }

    public class OrderComboSummaryDto
    {
        public int ComboItemId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal => UnitPrice * Quantity;
    }

    public class CheckoutOrderDto
    {
        public int ShowtimeId { get; set; }
        public List<int> SeatIds { get; set; } = new();
        public string? SeatIdsCsv { get; set; }
        public List<OrderComboInputDto> Combos { get; set; } = new();
        public string? CombosJson { get; set; }
        public string PaymentMethod { get; set; } = "VnPay";
        public bool AgeConfirmed { get; set; } = true;
        public string? CustomerEmail { get; set; }

        public List<int> ResolveSeatIds()
        {
            var ids = new List<int>();
            if (SeatIds != null && SeatIds.Count > 0)
                ids.AddRange(SeatIds.Where(id => id > 0));

            if (!string.IsNullOrWhiteSpace(SeatIdsCsv))
            {
                foreach (var part in SeatIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (int.TryParse(part, out int id) && id > 0)
                        ids.Add(id);
                }
            }
            return ids.Distinct().ToList();
        }

        public List<OrderComboInputDto> ResolveCombos()
        {
            var merged = new Dictionary<int, int>();
            if (Combos != null)
            {
                foreach (var c in Combos.Where(x => x != null && x.ComboItemId > 0 && x.Quantity > 0))
                {
                    merged[c.ComboItemId] = Math.Clamp(merged.GetValueOrDefault(c.ComboItemId) + c.Quantity, 1, 10);
                }
            }

            if (!string.IsNullOrWhiteSpace(CombosJson))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<List<OrderComboInputDto>>(
                        CombosJson,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (parsed != null)
                    {
                        foreach (var c in parsed.Where(x => x != null && x.ComboItemId > 0 && x.Quantity > 0))
                        {
                            merged[c.ComboItemId] = Math.Clamp(merged.GetValueOrDefault(c.ComboItemId) + c.Quantity, 1, 10);
                        }
                    }
                }
                catch
                {
                    // Bỏ qua JSON không hợp lệ thay vì làm crash Checkout
                }
            }

            return merged.Select(kv => new OrderComboInputDto { ComboItemId = kv.Key, Quantity = kv.Value }).ToList();
        }
    }

    public class PosBookDto
    {
        public int ShowtimeId { get; set; }
        public List<int> SeatIds { get; set; } = new();
        public List<OrderComboInputDto> Combos { get; set; } = new();
        public string PaymentMethod { get; set; } = "Cash"; // Cash, CardPos
        public string? CustomerName { get; set; }
        public string? CustomerEmail { get; set; }
        public string? CustomerPhone { get; set; }
    }

    public class BookingOrderDto
    {
        public int BookingOrderId { get; set; }
        public string BookingCode { get; set; } = string.Empty;
        public string QrPayload { get; set; } = string.Empty;
        public int ShowtimeId { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public string AgeRating { get; set; } = "P";
        public string TheaterName { get; set; } = string.Empty;
        public string? TheaterAddress { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string RoomType { get; set; } = "Standard2D";
        public DateTime StartTime { get; set; }
        public string BookingChannel { get; set; } = "Online";
        public string? CustomerName { get; set; }
        public string? CustomerEmail { get; set; }
        public decimal ComboAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string Status { get; set; } = string.Empty;
        public string PaymentMethod { get; set; } = string.Empty;
        public string PaymentStatus { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? HeldUntil { get; set; }
        public DateTime? HeldUntilUtc { get; set; }
        public int RemainingSeconds { get; set; }
        public bool TicketEmailSent { get; set; }
        public List<OrderSeatItemDto> Seats { get; set; } = new();
        public List<OrderComboSummaryDto> Combos { get; set; } = new();
    }

    public class OrderSeatItemDto
    {
        public int TicketId { get; set; }
        public int SeatId { get; set; }
        public string SeatNumber { get; set; } = string.Empty;
        public string SeatType { get; set; } = "Standard";
        public decimal UnitPrice { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime? CheckedInAt { get; set; }
    }

    public class TicketDto
    {
        public int TicketId { get; set; }
        public int? BookingOrderId { get; set; }
        public string? BookingCode { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public string TheaterName { get; set; } = string.Empty;
        public string RoomName { get; set; } = string.Empty;
        public string RoomType { get; set; } = "Standard2D";
        public DateTime StartTime { get; set; }
        public string SeatNumber { get; set; } = string.Empty;
        public string SeatType { get; set; } = "Standard";
        public decimal Price { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime BookingTime { get; set; }
        public string PaymentStatus { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public DateTime? CheckedInAt { get; set; }
    }

    public class TicketEmailDto
    {
        public int BookingOrderId { get; set; }
        public string ToEmail { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string BookingCode { get; set; } = string.Empty;
        public string MovieTitle { get; set; } = string.Empty;
        public string AgeRating { get; set; } = "P";
        public string TheaterName { get; set; } = string.Empty;
        public string? TheaterAddress { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string RoomType { get; set; } = "Standard2D";
        public DateTime StartTime { get; set; }
        public List<string> SeatLabels { get; set; } = new();
        public List<OrderComboSummaryDto> Combos { get; set; } = new();
        public decimal TotalAmount { get; set; }
        public string PaymentMethod { get; set; } = "VnPay";
        public byte[] QrPngBytes { get; set; } = Array.Empty<byte>();
    }

    // ─────────── User DTOs (Admin) ───────────
    public class UserDto
    {
        public int UserId { get; set; }
        public string Username { get; set; } = string.Empty;
        public string? FullName { get; set; }
        public string? Email { get; set; }
        public string Status { get; set; } = string.Empty;
        public string RoleName { get; set; } = string.Empty;
        public int RoleId { get; set; }
    }

    // ─────────── Revenue DTOs (Admin) ───────────
    public class MovieRevenueDto
    {
        public int MovieId { get; set; }
        public string MovieTitle { get; set; } = string.Empty;
        public string? PosterUrl { get; set; }
        public decimal TotalRevenue { get; set; }
        public int TicketCount { get; set; }
    }

    public class MonthlyRevenueDto
    {
        public int Month { get; set; }
        public int Year { get; set; }
        public decimal TotalRevenue { get; set; }
        public int TicketCount { get; set; }
    }

    // ─────────── Theater DTOs ───────────
    public class TheaterFilterDto
    {
        public int TheaterId { get; set; }
        public string TheaterName { get; set; } = string.Empty;
    }

    public class TheaterCardDto
    {
        public int TheaterId { get; set; }
        public string TheaterName { get; set; } = string.Empty;
        public string? Address { get; set; }
        public string? City { get; set; }
        public string Tier { get; set; } = "Standard";
        public decimal BasePrice { get; set; }
        public int RoomCount { get; set; }
        public int SeatCount { get; set; }
        public int MoviesNow { get; set; }
        public int ShowtimesToday { get; set; }
        public DateTime? NextShowtime { get; set; }
        public List<string> RoomTypes { get; set; } = [];
        public List<ShowtimeDto> Sessions { get; set; } = [];
    }
}
