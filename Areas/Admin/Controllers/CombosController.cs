using CinemaManagement.Data;
using CinemaManagement.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace CinemaManagement.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class CombosController : Controller
    {
        private readonly CinemaDbContext _context;

        public CombosController(CinemaDbContext context)
        {
            _context = context;
        }

        // GET: /Admin/Combos
        public async Task<IActionResult> Index()
        {
            var combos = await _context.ComboItems
                .AsNoTracking()
                .OrderBy(c => c.DisplayOrder)
                .ThenBy(c => c.ComboItemId)
                .ToListAsync();

            var soldCounts = await _context.BookingOrderCombos
                .AsNoTracking()
                .GroupBy(oc => oc.ComboItemId)
                .Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.Key, x => x.Qty);

            ViewBag.SoldCounts = soldCounts;
            return View(combos);
        }

        // POST: /Admin/Combos/SaveCombo
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveCombo(
            int? comboItemId,
            string name,
            string? description,
            decimal price,
            string category,
            string? imageUrl,
            int displayOrder,
            bool isActive = true)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["Error"] = "Tên combo không được để trống.";
                return RedirectToAction(nameof(Index));
            }

            if (price < 0)
            {
                TempData["Error"] = "Giá combo không hợp lệ (phải >= 0).";
                return RedirectToAction(nameof(Index));
            }

            var allowedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Combo", "Popcorn", "Drink" };
            var normalizedCategory = allowedCategories.Contains(category?.Trim() ?? string.Empty)
                ? category!.Trim()
                : "Combo";

            var cleanName = name.Trim();
            var cleanDesc = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            var cleanImg = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl.Trim();
            int? actorId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;

            string actionName;
            string entityId;
            if (comboItemId.HasValue && comboItemId.Value > 0)
            {
                var existing = await _context.ComboItems.FindAsync(comboItemId.Value);
                if (existing == null)
                {
                    TempData["Error"] = "Không tìm thấy combo cần cập nhật.";
                    return RedirectToAction(nameof(Index));
                }

                existing.Name = cleanName;
                existing.Description = cleanDesc;
                existing.Price = price;
                existing.Category = normalizedCategory;
                existing.ImageUrl = cleanImg;
                existing.DisplayOrder = displayOrder;
                existing.IsActive = isActive;

                actionName = "Combo.Updated";
                entityId = existing.ComboItemId.ToString();
                TempData["Success"] = $"Đã cập nhật combo \"{cleanName}\".";
            }
            else
            {
                var item = new ComboItem
                {
                    Name = cleanName,
                    Description = cleanDesc,
                    Price = price,
                    Category = normalizedCategory,
                    ImageUrl = cleanImg,
                    DisplayOrder = displayOrder,
                    IsActive = isActive
                };
                _context.ComboItems.Add(item);
                await _context.SaveChangesAsync();

                actionName = "Combo.Created";
                entityId = item.ComboItemId.ToString();
                TempData["Success"] = $"Đã thêm combo \"{cleanName}\".";
            }

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorUserId = actorId,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value ?? "Admin",
                Action = actionName,
                EntityName = "ComboItem",
                EntityId = entityId,
                Details = $"{cleanName} | {normalizedCategory} | {price:N0} VNĐ | Active={isActive}",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = HttpContext.Request.Path
            });
            await _context.SaveChangesAsync();

            return RedirectToAction(nameof(Index));
        }

        // POST: /Admin/Combos/ToggleActive
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleActive(int id)
        {
            var item = await _context.ComboItems.FindAsync(id);
            if (item == null)
            {
                TempData["Error"] = "Không tìm thấy combo.";
                return RedirectToAction(nameof(Index));
            }

            item.IsActive = !item.IsActive;
            int? actorId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;

            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorUserId = actorId,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value ?? "Admin",
                Action = item.IsActive ? "Combo.Activated" : "Combo.Deactivated",
                EntityName = "ComboItem",
                EntityId = id.ToString(),
                Details = $"{item.Name} -> IsActive={item.IsActive}",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = HttpContext.Request.Path
            });
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Đã {(item.IsActive ? "mở bán" : "tạm ngừng")} combo \"{item.Name}\".";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Admin/Combos/DeleteCombo
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteCombo(int id)
        {
            var item = await _context.ComboItems.FindAsync(id);
            if (item == null)
            {
                TempData["Error"] = "Không tìm thấy combo.";
                return RedirectToAction(nameof(Index));
            }

            bool hasReferences = await _context.BookingOrderCombos.AnyAsync(c => c.ComboItemId == id);
            if (hasReferences)
            {
                TempData["Error"] = $"Không thể xóa combo \"{item.Name}\" vì đã phát sinh giao dịch. Hãy dùng nút Tạm ngừng để ẩn khỏi quầy bán.";
                return RedirectToAction(nameof(Index));
            }

            int? actorId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : null;
            _context.ComboItems.Remove(item);
            _context.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = DateTime.UtcNow,
                ActorUsername = User.Identity?.Name,
                ActorUserId = actorId,
                ActorRole = User.FindFirst(ClaimTypes.Role)?.Value ?? "Admin",
                Action = "Combo.Deleted",
                EntityName = "ComboItem",
                EntityId = id.ToString(),
                Details = $"Đã xóa combo chưa có giao dịch: {item.Name} ({item.Price:N0} VNĐ)",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Path = HttpContext.Request.Path
            });
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Đã xóa combo \"{item.Name}\".";
            return RedirectToAction(nameof(Index));
        }
    }
}
