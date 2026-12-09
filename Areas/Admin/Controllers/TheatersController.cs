using CinemaManagement.Data;
using CinemaManagement.Helpers;
using CinemaManagement.Models;
using CinemaManagement.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Claims;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class TheatersController : Controller
    {
        private const string LandingSnapshotCacheKey = "cinema_home_landing_snapshot_v1";
        private readonly CinemaDbContext _context;
        private readonly IPricingService _pricingService;
        private readonly ISeatRealtimeNotifier _seatNotifier;
        private readonly IMemoryCache _cache;

        public TheatersController(
            CinemaDbContext context,
            IPricingService pricingService,
            ISeatRealtimeNotifier seatNotifier,
            IMemoryCache cache)
        {
            _context = context;
            _pricingService = pricingService;
            _seatNotifier = seatNotifier;
            _cache = cache;
        }

        // GET: /Admin/Theaters
        public async Task<IActionResult> Index()
        {
            var theaters = await _context.Theaters
                .AsNoTracking()
                .Include(t => t.Rooms)
                    .ThenInclude(r => r.Seats)
                .OrderBy(t => t.TheaterId)
                .ToListAsync();

            ViewBag.PricingRules = await _context.PricingRules
                .AsNoTracking()
                .Include(pr => pr.Theater)
                .OrderBy(pr => pr.Priority)
                .ThenBy(pr => pr.RuleId)
                .ToListAsync();

            return View(theaters);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveTheater(int? theaterId, string theaterName, string? address, string? city, string tier, decimal basePrice, bool isActive = true)
        {
            if (string.IsNullOrWhiteSpace(theaterName) || basePrice < 30000m)
            {
                TempData["Error"] = "Tên cụm rạp và giá cơ sở (>= 30,000đ) không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            if (theaterId.HasValue && theaterId.Value > 0)
            {
                var theater = await _context.Theaters.FindAsync(theaterId.Value);
                if (theater == null) return NotFound();
                theater.TheaterName = theaterName.Trim();
                theater.Address = address?.Trim();
                theater.City = city?.Trim();
                theater.Tier = string.IsNullOrWhiteSpace(tier) ? "Standard" : tier.Trim();
                theater.BasePrice = basePrice;
                theater.IsActive = isActive;

                AddAudit("UPDATE_THEATER", "Theater", theater.TheaterId.ToString(),
                    $"Cập nhật cụm rạp '{theater.TheaterName}' ({theater.Tier}, Giá cơ sở={basePrice:N0}đ, Active={isActive})",
                    "/Admin/Theaters/SaveTheater");
            }
            else
            {
                var theater = new Theater
                {
                    TheaterName = theaterName.Trim(),
                    Address = address?.Trim(),
                    City = city?.Trim(),
                    Tier = string.IsNullOrWhiteSpace(tier) ? "Standard" : tier.Trim(),
                    BasePrice = basePrice,
                    IsActive = isActive
                };
                _context.Theaters.Add(theater);
                AddAudit("CREATE_THEATER", "Theater", null,
                    $"Tạo cụm rạp '{theater.TheaterName}' ({theater.Tier}, Giá cơ sở={basePrice:N0}đ)",
                    "/Admin/Theaters/SaveTheater");
            }

            await _context.SaveChangesAsync();
            _pricingService.InvalidatePricingCache();
            _cache.Remove(LandingSnapshotCacheKey);
            TempData["Success"] = "Đã lưu thông tin cụm rạp thành công.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SavePricingRule(int? ruleId, string name, int? theaterId, string? roomType, string? seatType, string dayType, string timeSlot, decimal adjustmentAmount, int priority = 10, bool isActive = true)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["Error"] = "Tên quy tắc giá không được để trống.";
                return RedirectToAction(nameof(Index));
            }

            if (ruleId.HasValue && ruleId.Value > 0)
            {
                var rule = await _context.PricingRules.FindAsync(ruleId.Value);
                if (rule == null) return NotFound();
                rule.Name = name.Trim();
                rule.TheaterId = theaterId > 0 ? theaterId : null;
                rule.RoomType = string.IsNullOrWhiteSpace(roomType) ? null : roomType.Trim();
                rule.SeatType = string.IsNullOrWhiteSpace(seatType) ? null : seatType.Trim();
                rule.DayType = string.IsNullOrWhiteSpace(dayType) ? "All" : dayType.Trim();
                rule.TimeSlot = string.IsNullOrWhiteSpace(timeSlot) ? "All" : timeSlot.Trim();
                rule.AdjustmentAmount = adjustmentAmount;
                rule.Priority = priority;
                rule.IsActive = isActive;
            }
            else
            {
                _context.PricingRules.Add(new PricingRule
                {
                    Name = name.Trim(),
                    TheaterId = theaterId > 0 ? theaterId : null,
                    RoomType = string.IsNullOrWhiteSpace(roomType) ? null : roomType.Trim(),
                    SeatType = string.IsNullOrWhiteSpace(seatType) ? null : seatType.Trim(),
                    DayType = string.IsNullOrWhiteSpace(dayType) ? "All" : dayType.Trim(),
                    TimeSlot = string.IsNullOrWhiteSpace(timeSlot) ? "All" : timeSlot.Trim(),
                    AdjustmentAmount = adjustmentAmount,
                    Priority = priority,
                    IsActive = isActive
                });
            }

            AddAudit("SAVE_PRICING_RULE", "PricingRule", ruleId?.ToString(),
                $"Lưu quy tắc giá '{name.Trim()}': {adjustmentAmount:+#,##0;-#,##0;0}đ",
                "/Admin/Theaters/SavePricingRule");

            await _context.SaveChangesAsync();
            _pricingService.InvalidatePricingCache();
            TempData["Success"] = "Đã lưu quy tắc giá vé.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePricingRule(int id)
        {
            var rule = await _context.PricingRules.FindAsync(id);
            if (rule != null)
            {
                _context.PricingRules.Remove(rule);
                AddAudit("DELETE_PRICING_RULE", "PricingRule", id.ToString(),
                    $"Xóa quy tắc giá '{rule.Name}'",
                    "/Admin/Theaters/DeletePricingRule");
                await _context.SaveChangesAsync();
                _pricingService.InvalidatePricingCache();
                TempData["Success"] = "Đã xóa quy tắc giá.";
            }
            return RedirectToAction(nameof(Index));
        }

        // GET: /Admin/Theaters/Rooms/1
        public async Task<IActionResult> Rooms(int id)
        {
            var theater = await _context.Theaters
                .AsNoTracking()
                .Include(t => t.Rooms)
                    .ThenInclude(r => r.Seats)
                .FirstOrDefaultAsync(t => t.TheaterId == id);

            if (theater == null) return NotFound();
            return View(theater);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveRoom(int theaterId, int? roomId, string roomName, string roomType, decimal priceSurcharge, int rowCount = 5, int colCount = 10, bool isActive = true)
        {
            if (string.IsNullOrWhiteSpace(roomName))
            {
                TempData["Error"] = "Tên phòng chiếu không được để trống.";
                return RedirectToAction(nameof(Rooms), new { id = theaterId });
            }

            rowCount = Math.Clamp(rowCount, 1, 20);
            colCount = Math.Clamp(colCount, 1, 24);

            if (roomId.HasValue && roomId.Value > 0)
            {
                var room = await _context.Rooms.FindAsync(roomId.Value);
                if (room == null) return NotFound();
                room.RoomName = roomName.Trim();
                room.RoomType = string.IsNullOrWhiteSpace(roomType) ? StatusConstants.RoomType.Standard2D : roomType.Trim();
                room.PriceSurcharge = priceSurcharge;
                room.IsActive = isActive;

                AddAudit("UPDATE_ROOM", "Room", room.RoomId.ToString(),
                    $"Cập nhật phòng '{room.RoomName}' (Loại={room.RoomType}, Phụ thu={priceSurcharge:N0}đ, Active={isActive})",
                    "/Admin/Theaters/SaveRoom");
            }
            else
            {
                var room = new Room
                {
                    TheaterId = theaterId,
                    RoomName = roomName.Trim(),
                    RoomType = string.IsNullOrWhiteSpace(roomType) ? StatusConstants.RoomType.Standard2D : roomType.Trim(),
                    PriceSurcharge = priceSurcharge,
                    RowCount = rowCount,
                    ColCount = colCount,
                    SeatCount = 0,
                    IsActive = isActive
                };
                _context.Rooms.Add(room);
                await _context.SaveChangesAsync();

                // Khởi tạo lưới ghế mặc định cho phòng mới
                await BuildSeatsForRoomAsync(room, rowCount, colCount, aisleAfterCol: null, vipFromRow: Math.Max(1, rowCount - 1), lastRowCouple: colCount >= 8 && colCount % 2 == 0);

                AddAudit("CREATE_ROOM", "Room", room.RoomId.ToString(),
                    $"Tạo phòng mới '{room.RoomName}' ({room.RoomType}, {rowCount}x{colCount})",
                    "/Admin/Theaters/SaveRoom");
            }

            await _context.SaveChangesAsync();
            _pricingService.InvalidatePricingCache();
            _cache.Remove(LandingSnapshotCacheKey);
            TempData["Success"] = "Đã lưu thông tin phòng chiếu.";
            return RedirectToAction(nameof(Rooms), new { id = theaterId });
        }

        // GET: /Admin/Theaters/SeatMap/1
        public async Task<IActionResult> SeatMap(int id)
        {
            var room = await _context.Rooms
                .AsNoTracking()
                .Include(r => r.Theater)
                .Include(r => r.Seats)
                .FirstOrDefaultAsync(r => r.RoomId == id);

            if (room == null) return NotFound();

            var seatIdsWithHistory = (await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Seat.RoomId == id)
                .Select(t => t.SeatId)
                .Distinct()
                .ToListAsync()).ToHashSet();

            var now = VietnamTime.Now;
            var activeSeatIds = (await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Seat.RoomId == id
                         && t.Showtime.StartTime >= now
                         && (t.Status == StatusConstants.Ticket.Booked
                             || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > now))))
                .Select(t => t.SeatId)
                .Distinct()
                .ToListAsync()).ToHashSet();

            ViewBag.SeatIdsWithHistory = seatIdsWithHistory;
            ViewBag.SeatIdsWithUpcomingBookings = activeSeatIds;
            return View(room);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateSeatLayout(int roomId, int rows = 6, int cols = 10, int? aisleAfterCol = null, int vipFromRow = 4, bool lastRowCouple = true)
        {
            var room = await _context.Rooms
                .Include(r => r.Seats)
                .FirstOrDefaultAsync(r => r.RoomId == roomId);
            if (room == null) return NotFound();

            rows = Math.Clamp(rows, 1, 20);
            cols = Math.Clamp(cols, 2, 24);

            bool hasAnyTickets = await _context.Tickets.AnyAsync(t => t.Seat.RoomId == roomId);
            if (hasAnyTickets)
            {
                TempData["Error"] = "Phòng đã có lịch sử vé đặt nên không thể reset toàn bộ sơ đồ. Vui lòng chỉnh sửa trực tiếp từng ghế (hoặc chuyển sang Bảo trì).";
                return RedirectToAction(nameof(SeatMap), new { id = roomId });
            }

            _context.Seats.RemoveRange(room.Seats);
            await _context.SaveChangesAsync();

            await BuildSeatsForRoomAsync(room, rows, cols, aisleAfterCol, vipFromRow, lastRowCouple);
            AddAudit("REGENERATE_SEAT_MAP", "Room", roomId.ToString(),
                $"Sinh lại sơ đồ ghế phòng '{room.RoomName}': {rows} hàng x {cols} cột (Lối đi sau cột={aisleAfterCol?.ToString() ?? "Không"})",
                "/Admin/Theaters/GenerateSeatLayout");

            await _context.SaveChangesAsync();
            await _seatNotifier.NotifyRoomLayoutChangedForRoomAsync(roomId);
            _cache.Remove(LandingSnapshotCacheKey);

            TempData["Success"] = $"Đã sinh lại sơ đồ ghế ({room.SeatCount} ghế hoạt động).";
            return RedirectToAction(nameof(SeatMap), new { id = roomId });
        }

        public record SeatCellUpdateDto(
            int RowIndex,
            int ColIndex,
            string? SeatNumber,
            string SeatType,
            string? CoupleGroupId,
            string Status,
            bool IsAisle);

        public record SaveSeatMapRequest(int RoomId, int RowCount, int ColCount, List<SeatCellUpdateDto> Cells);

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSeatMap([FromBody] SaveSeatMapRequest req)
        {
            if (req == null || req.RoomId <= 0 || req.Cells == null)
                return BadRequest(new { message = "Dữ liệu sơ đồ ghế không hợp lệ." });

            var room = await _context.Rooms
                .Include(r => r.Seats)
                .FirstOrDefaultAsync(r => r.RoomId == req.RoomId);
            if (room == null)
                return NotFound(new { message = "Không tìm thấy phòng chiếu." });

            var seatIdsWithHistory = (await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Seat.RoomId == req.RoomId)
                .Select(t => t.SeatId)
                .Distinct()
                .ToListAsync()).ToHashSet();

            var now = VietnamTime.Now;
            var upcomingConflictSeats = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Seat.RoomId == req.RoomId
                         && t.Showtime.StartTime >= now
                         && (t.Status == StatusConstants.Ticket.Booked
                             || (t.Status == StatusConstants.Ticket.Pending && (t.HeldUntil == null || t.HeldUntil > now))))
                .Select(t => new { t.SeatId, t.Seat.SeatNumber, t.ShowtimeId, t.Showtime.StartTime })
                .ToListAsync();

            var existingByCoord = room.Seats.ToDictionary(s => (s.RowIndex, s.ColIndex));
            var requestedCoords = new HashSet<(int, int)>();

            // Kiểm tra tính hợp lệ của ghế Couple (luôn phải có đủ 2 ghế cùng CoupleGroupId)
            var coupleCounts = req.Cells
                .Where(c => !c.IsAisle && c.SeatType == StatusConstants.SeatType.Couple && c.Status == StatusConstants.SeatStatus.Active)
                .GroupBy(c => c.CoupleGroupId ?? string.Empty)
                .ToList();
            foreach (var grp in coupleCounts)
            {
                if (string.IsNullOrWhiteSpace(grp.Key) || grp.Count() != 2)
                    return BadRequest(new { message = $"Ghế đôi Couple '{grp.Key}' phải gồm đúng 2 ghế liền kề." });
            }

            foreach (var cell in req.Cells)
            {
                var coord = (cell.RowIndex, cell.ColIndex);
                requestedCoords.Add(coord);
                existingByCoord.TryGetValue(coord, out var existing);

                if (cell.IsAisle)
                {
                    if (existing != null)
                    {
                        if (seatIdsWithHistory.Contains(existing.SeatId))
                        {
                            return Conflict(new
                            {
                                message = $"Ghế {existing.SeatNumber} đã có lịch sử vé đặt nên không thể xóa thành lối đi. Hãy chuyển sang trạng thái 'Bảo trì'."
                            });
                        }
                        _context.Seats.Remove(existing);
                    }
                    continue;
                }

                string safeSeatNumber = string.IsNullOrWhiteSpace(cell.SeatNumber)
                    ? $"{(char)('A' + cell.RowIndex - 1)}{cell.ColIndex}"
                    : cell.SeatNumber.Trim().ToUpperInvariant();
                string rowLabel = char.IsLetter(safeSeatNumber[0]) ? safeSeatNumber[0].ToString() : ((char)('A' + cell.RowIndex - 1)).ToString();
                string safeType = cell.SeatType is StatusConstants.SeatType.VIP or StatusConstants.SeatType.Couple
                    ? cell.SeatType
                    : StatusConstants.SeatType.Standard;
                string safeStatus = cell.Status is StatusConstants.SeatStatus.Maintenance or StatusConstants.SeatStatus.Disabled
                    ? cell.Status
                    : StatusConstants.SeatStatus.Active;

                if (existing != null)
                {
                    if (safeStatus != StatusConstants.SeatStatus.Active)
                    {
                        var conflict = upcomingConflictSeats.FirstOrDefault(x => x.SeatId == existing.SeatId);
                        if (conflict != null)
                        {
                            return Conflict(new
                            {
                                message = $"Ghế {existing.SeatNumber} đang có vé đặt ở suất chiếu #{conflict.ShowtimeId} ({conflict.StartTime:HH:mm dd/MM}). Không thể khóa bảo trì."
                            });
                        }
                    }

                    existing.SeatNumber = safeSeatNumber;
                    existing.RowLabel = rowLabel;
                    existing.SeatType = safeType;
                    existing.CoupleGroupId = safeType == StatusConstants.SeatType.Couple ? cell.CoupleGroupId : null;
                    existing.Status = safeStatus;
                }
                else
                {
                    _context.Seats.Add(new Seat
                    {
                        RoomId = req.RoomId,
                        SeatNumber = safeSeatNumber,
                        RowLabel = rowLabel,
                        RowIndex = cell.RowIndex,
                        ColIndex = cell.ColIndex,
                        SeatType = safeType,
                        CoupleGroupId = safeType == StatusConstants.SeatType.Couple ? cell.CoupleGroupId : null,
                        Status = safeStatus
                    });
                }
            }

            // Xử lý các ghế cũ không nằm trong lưới mới
            foreach (var oldSeat in room.Seats.ToList())
            {
                if (!requestedCoords.Contains((oldSeat.RowIndex, oldSeat.ColIndex)))
                {
                    if (seatIdsWithHistory.Contains(oldSeat.SeatId))
                        return Conflict(new { message = $"Không thể thu nhỏ kích thước vì ghế {oldSeat.SeatNumber} đã có lịch sử vé." });
                    _context.Seats.Remove(oldSeat);
                }
            }

            room.RowCount = Math.Clamp(req.RowCount, 1, 20);
            room.ColCount = Math.Clamp(req.ColCount, 1, 24);
            await _context.SaveChangesAsync();

            // Đồng bộ lại SeatCount = số ghế Active
            room.SeatCount = await _context.Seats.CountAsync(s => s.RoomId == req.RoomId && s.Status == StatusConstants.SeatStatus.Active);

            AddAudit("UPDATE_SEAT_MAP", "Room", req.RoomId.ToString(),
                $"Cập nhật sơ đồ ghế phòng '{room.RoomName}' (Tổng ghế hoạt động: {room.SeatCount})",
                "/Admin/Theaters/SaveSeatMap");

            await _context.SaveChangesAsync();
            await _seatNotifier.NotifyRoomLayoutChangedForRoomAsync(req.RoomId);
            _cache.Remove(LandingSnapshotCacheKey);

            return Ok(new { message = $"Đã lưu sơ đồ ghế ({room.SeatCount} ghế hoạt động).", seatCount = room.SeatCount });
        }

        private async Task BuildSeatsForRoomAsync(Room room, int rows, int cols, int? aisleAfterCol, int vipFromRow, bool lastRowCouple)
        {
            int activeCount = 0;
            int effectiveTotalCols = aisleAfterCol.HasValue && aisleAfterCol.Value > 0 && aisleAfterCol.Value < cols
                ? cols + 1
                : cols;

            for (int r = 1; r <= rows; r++)
            {
                char rowChar = (char)('A' + r - 1);
                int seatOrdinal = 0;
                for (int c = 1; c <= effectiveTotalCols; c++)
                {
                    if (aisleAfterCol.HasValue && c == aisleAfterCol.Value + 1)
                        continue; // Chừa lối đi

                    seatOrdinal++;
                    string seatNumber = $"{rowChar}{seatOrdinal}";
                    string seatType = StatusConstants.SeatType.Standard;
                    string? coupleGroup = null;

                    if (lastRowCouple && r == rows && cols % 2 == 0)
                    {
                        seatType = StatusConstants.SeatType.Couple;
                        int pairFirst = seatOrdinal % 2 == 1 ? seatOrdinal : seatOrdinal - 1;
                        coupleGroup = $"{rowChar}{pairFirst}-{rowChar}{pairFirst + 1}";
                    }
                    else if (r >= vipFromRow)
                    {
                        seatType = StatusConstants.SeatType.VIP;
                    }

                    _context.Seats.Add(new Seat
                    {
                        RoomId = room.RoomId,
                        SeatNumber = seatNumber,
                        RowLabel = rowChar.ToString(),
                        RowIndex = r,
                        ColIndex = c,
                        SeatType = seatType,
                        CoupleGroupId = coupleGroup,
                        Status = StatusConstants.SeatStatus.Active
                    });
                    activeCount++;
                }
            }

            room.RowCount = rows;
            room.ColCount = effectiveTotalCols;
            room.SeatCount = activeCount;
            await _context.SaveChangesAsync();
        }

        private void AddAudit(string action, string entity, string? entityId, string details, string path)
        {
            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value,
                Action = action,
                EntityName = entity,
                EntityId = entityId,
                Details = details,
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = path
            });
        }
    }
}
