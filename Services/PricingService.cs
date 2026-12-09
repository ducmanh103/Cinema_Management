using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Models.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CinemaManagement.Services
{
    /// <summary>
    /// Engine tính giá vé động theo Cụm rạp (BasePrice) + Loại phòng (IMAX/Dolby/3D/2D) + Khung giờ + Cuối tuần + Hạng ghế.
    /// </summary>
    public class PricingService : IPricingService
    {
        private const string RulesCacheKey = "cinema_pricing_rules_v1";
        private readonly CinemaDbContext _context;
        private readonly IMemoryCache _cache;

        public PricingService(CinemaDbContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        public void InvalidatePricingCache()
        {
            _cache.Remove(RulesCacheKey);
        }

        private async Task<List<PricingRule>> GetActiveRulesAsync()
        {
            if (_cache.TryGetValue(RulesCacheKey, out List<PricingRule>? cached) && cached != null)
                return cached;

            var rules = await _context.PricingRules
                .AsNoTracking()
                .Where(r => r.IsActive)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.RuleId)
                .ToListAsync();

            _cache.Set(RulesCacheKey, rules, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2),
                Size = 1
            });

            return rules;
        }

        public static string ResolveDayType(DateTime startTimeVn)
        {
            return startTimeVn.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
                ? "Weekend"
                : "Weekday";
        }

        public static string ResolveTimeSlot(DateTime startTimeVn)
        {
            if (startTimeVn.Hour < 12) return "Morning";
            if (startTimeVn.Hour < 17) return "Afternoon";
            return "Evening";
        }

        private static bool MatchesRule(
            PricingRule rule,
            int theaterId,
            string roomType,
            string? seatType,
            string dayType,
            string timeSlot)
        {
            if (rule.TheaterId.HasValue && rule.TheaterId.Value != theaterId)
                return false;

            if (!string.IsNullOrWhiteSpace(rule.RoomType)
                && !string.Equals(rule.RoomType, roomType, StringComparison.OrdinalIgnoreCase))
                return false;

            if (seatType == null)
            {
                // Ở mức suất chiếu: chỉ lấy rule không gắn SeatType
                if (!string.IsNullOrWhiteSpace(rule.SeatType))
                    return false;
            }
            else
            {
                // Ở mức ghế: chỉ lấy rule gắn SeatType khớp hạng ghế
                if (string.IsNullOrWhiteSpace(rule.SeatType)
                    || !string.Equals(rule.SeatType, seatType, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (!string.Equals(rule.DayType, "All", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(rule.DayType, dayType, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.Equals(rule.TimeSlot, "All", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(rule.TimeSlot, timeSlot, StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }

        public async Task<ShowtimePriceQuoteDto> CalculateShowtimeBasePriceAsync(int roomId, DateTime startTimeVn)
        {
            var room = await _context.Rooms
                .AsNoTracking()
                .Include(r => r.Theater)
                .FirstOrDefaultAsync(r => r.RoomId == roomId)
                ?? throw new InvalidOperationException("Phòng chiếu không tồn tại.");

            var rules = await GetActiveRulesAsync();
            return ComputeShowtimeQuote(room, startTimeVn, rules);
        }

        public static ShowtimePriceQuoteDto ComputeShowtimeQuote(Room room, DateTime startTimeVn, IReadOnlyList<PricingRule> rules)
        {
            var localStart = startTimeVn.ToVietnamTime();
            var dayType = ResolveDayType(localStart);
            var timeSlot = ResolveTimeSlot(localStart);

            decimal theaterBase = room.Theater?.BasePrice ?? 85000m;
            decimal roomSurcharge = room.PriceSurcharge;
            decimal dayAdj = 0m;
            decimal timeAdj = 0m;

            foreach (var r in rules.Where(x => x.IsActive))
            {
                if (!MatchesRule(r, room.TheaterId, room.RoomType, seatType: null, dayType, timeSlot))
                    continue;

                if (!string.Equals(r.DayType, "All", StringComparison.OrdinalIgnoreCase))
                    dayAdj += r.AdjustmentAmount;
                else
                    timeAdj += r.AdjustmentAmount;
            }

            decimal total = Math.Max(45000m, theaterBase + roomSurcharge + dayAdj + timeAdj);

            var parts = new List<string>
            {
                $"{room.Theater?.TheaterName ?? "Rạp"} ({theaterBase:N0}đ)"
            };
            if (roomSurcharge != 0)
                parts.Add($"{StatusConstants.RoomType.GetDisplayName(room.RoomType)} ({(roomSurcharge >= 0 ? "+" : "")}{roomSurcharge:N0}đ)");
            if (dayAdj != 0)
                parts.Add($"{(dayType == "Weekend" ? "Cuối tuần" : "Ngày thường")} ({(dayAdj >= 0 ? "+" : "")}{dayAdj:N0}đ)");
            if (timeAdj != 0)
                parts.Add($"{(timeSlot == "Morning" ? "Suất sáng" : timeSlot == "Evening" ? "Suất tối" : "Suất chiều")} ({(timeAdj >= 0 ? "+" : "")}{timeAdj:N0}đ)");

            return new ShowtimePriceQuoteDto
            {
                BasePrice = total,
                TheaterBasePrice = theaterBase,
                RoomSurcharge = roomSurcharge,
                DayTypeAdjustment = dayAdj,
                TimeSlotAdjustment = timeAdj,
                RoomType = room.RoomType,
                TheaterName = room.Theater?.TheaterName ?? string.Empty,
                BreakdownLabel = string.Join(" + ", parts) + $" = {total:N0}đ"
            };
        }

        public async Task<decimal> CalculateSeatUnitPriceAsync(Showtime showtime, Room room, Seat seat)
        {
            var map = await CalculateSeatPricesAsync(showtime, room, new[] { seat });
            return map.TryGetValue(seat.SeatId, out var price) ? price : showtime.Price;
        }

        public async Task<Dictionary<int, decimal>> CalculateSeatPricesAsync(Showtime showtime, Room room, IEnumerable<Seat> seats)
        {
            var rules = await GetActiveRulesAsync();
            return ComputeSeatPrices(showtime, room, seats, rules);
        }

        public static Dictionary<int, decimal> ComputeSeatPrices(Showtime showtime, Room room, IEnumerable<Seat> seats, IReadOnlyList<PricingRule> rules)
        {
            var localStart = showtime.StartTime.ToVietnamTime();
            var dayType = ResolveDayType(localStart);
            var timeSlot = ResolveTimeSlot(localStart);

            var surchargeByType = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<int, decimal>();

            foreach (var seat in seats)
            {
                var stType = string.IsNullOrWhiteSpace(seat.SeatType)
                    ? StatusConstants.SeatType.Standard
                    : seat.SeatType;

                if (!surchargeByType.TryGetValue(stType, out decimal seatAdj))
                {
                    seatAdj = 0m;
                    bool matchedAnyRule = false;
                    foreach (var r in rules.Where(x => x.IsActive))
                    {
                        if (MatchesRule(r, room.TheaterId, room.RoomType, stType, dayType, timeSlot))
                        {
                            seatAdj += r.AdjustmentAmount;
                            matchedAnyRule = true;
                        }
                    }

                    if (!matchedAnyRule)
                    {
                        seatAdj = stType switch
                        {
                            StatusConstants.SeatType.VIP => 15000m,
                            StatusConstants.SeatType.Couple => 25000m,
                            _ => 0m
                        };
                    }
                    surchargeByType[stType] = seatAdj;
                }

                result[seat.SeatId] = Math.Max(45000m, showtime.Price + seatAdj);
            }

            return result;
        }
    }
}
