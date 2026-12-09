using System;
using System.Collections.Generic;
using System.Linq;
using CinemaManagement.Models;

namespace CinemaManagement.Services
{
    public record SeatGridCell(
        int SeatId,
        string SeatNumber,
        int RowIndex,
        int ColIndex,
        string SeatType,
        string? CoupleGroupId,
        string Status);

    public record SeatValidationResult(
        bool IsValid,
        string? ErrorMessage,
        IReadOnlyList<int> OffendingSeatIds,
        IReadOnlyList<string> OffendingSeatNumbers);

    /// <summary>
    /// Kiểm tra hợp lệ lựa chọn ghế theo chuẩn 3 quy tắc chống ghế lẻ CGV/Lotte
    /// và hỗ trợ chế độ POS (bỏ qua luật ghế lẻ cho nhân viên tại quầy).
    /// </summary>
    public static class SeatSelectionRuleValidator
    {
        public static SeatValidationResult Validate(
            IReadOnlyList<SeatGridCell> roomSeats,
            IReadOnlySet<int> occupiedSeatIds,
            IReadOnlySet<int> selectedSeatIds,
            bool bypassOrphanRule = false,
            int maxSeats = 8)
        {
            if (selectedSeatIds == null || selectedSeatIds.Count == 0)
            {
                return Fail("Vui lòng chọn ít nhất 1 ghế.");
            }

            if (!bypassOrphanRule && selectedSeatIds.Count > maxSeats)
            {
                return Fail($"Mỗi đơn đặt vé trực tuyến chỉ được chọn tối đa {maxSeats} ghế.");
            }

            var seatById = roomSeats.ToDictionary(s => s.SeatId);
            foreach (var sid in selectedSeatIds)
            {
                if (!seatById.TryGetValue(sid, out var seat))
                    return Fail("Ghế được chọn không thuộc phòng chiếu này.");

                if (!string.Equals(seat.Status, StatusConstants.SeatStatus.Active, StringComparison.OrdinalIgnoreCase))
                    return Fail($"Ghế {seat.SeatNumber} hiện đang bảo trì hoặc không khả dụng.");

                if (occupiedSeatIds.Contains(sid))
                    return Fail($"Ghế {seat.SeatNumber} đã có người đặt hoặc đang được giữ.");
            }

            // Ràng buộc ghế Couple: phải chọn trọn cả cặp
            var activeSeatsByCouple = roomSeats
                .Where(s => string.Equals(s.Status, StatusConstants.SeatStatus.Active, StringComparison.OrdinalIgnoreCase)
                         && string.Equals(s.SeatType, StatusConstants.SeatType.Couple, StringComparison.OrdinalIgnoreCase)
                         && !string.IsNullOrWhiteSpace(s.CoupleGroupId))
                .GroupBy(s => s.CoupleGroupId!)
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var sid in selectedSeatIds)
            {
                var seat = seatById[sid];
                if (string.Equals(seat.SeatType, StatusConstants.SeatType.Couple, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(seat.CoupleGroupId)
                    && activeSeatsByCouple.TryGetValue(seat.CoupleGroupId!, out var pair))
                {
                    if (pair.Any(p => !selectedSeatIds.Contains(p.SeatId)))
                    {
                        var pairNames = string.Join(" & ", pair.OrderBy(p => p.ColIndex).Select(p => p.SeatNumber));
                        return Fail($"Ghế đôi ({pairNames}) phải được chọn trọn cả cặp.", pair.Select(p => p.SeatId), pair.Select(p => p.SeatNumber));
                    }
                }
            }

            // POS (Staff/Admin tại quầy): được phép bỏ qua luật chống ghế lẻ để bán vét ghế đơn
            if (bypassOrphanRule)
            {
                return Success();
            }

            // Nhóm các ghế Active theo hàng, tách thành các đoạn liên tiếp dựa theo ColIndex (lối đi hoặc ghế bảo trì tạo ranh giới đoạn)
            var activeSeatsByRow = roomSeats
                .Where(s => string.Equals(s.Status, StatusConstants.SeatStatus.Active, StringComparison.OrdinalIgnoreCase))
                .GroupBy(s => s.RowIndex)
                .OrderBy(g => g.Key);

            foreach (var rowGroup in activeSeatsByRow)
            {
                var ordered = rowGroup.OrderBy(s => s.ColIndex).ThenBy(s => s.SeatId).ToList();
                var segments = SplitIntoContiguousSegments(ordered);

                foreach (var seg in segments)
                {
                    if (seg.Count <= 1) continue;

                    // Chỉ kiểm tra đoạn nào có ghế vừa được chọn
                    bool segHasSelection = seg.Any(s => selectedSeatIds.Contains(s.SeatId));
                    if (!segHasSelection) continue;

                    int len = seg.Count;
                    var oldOcc = new bool[len];
                    var sel = new bool[len];
                    var newOcc = new bool[len];

                    for (int k = 0; k < len; k++)
                    {
                        oldOcc[k] = occupiedSeatIds.Contains(seg[k].SeatId);
                        sel[k] = selectedSeatIds.Contains(seg[k].SeatId);
                        newOcc[k] = oldOcc[k] || sel[k];
                    }

                    // Quét từng khoảng trống liên tiếp trong newOcc
                    int idx = 0;
                    while (idx < len)
                    {
                        if (newOcc[idx])
                        {
                            idx++;
                            continue;
                        }

                        int l = idx;
                        while (idx < len && !newOcc[idx]) idx++;
                        int r = idx - 1;
                        int newRunLen = r - l + 1;

                        // Chỉ quan tâm khoảng trống bị lẻ đúng 1 ghế
                        if (newRunLen == 1)
                        {
                            int orphan = l;
                            bool touchesSelection = (orphan > 0 && sel[orphan - 1]) || (orphan < len - 1 && sel[orphan + 1]);
                            if (!touchesSelection)
                                continue; // Ghế lẻ đã tồn tại sẵn từ trước, user không chạm vào

                            // Tính độ dài khoảng trống gốc trước khi user chọn
                            int oldL = orphan;
                            while (oldL > 0 && !oldOcc[oldL - 1]) oldL--;
                            int oldR = orphan;
                            while (oldR < len - 1 && !oldOcc[oldR + 1]) oldR++;
                            int oldRunLen = oldR - oldL + 1;

                            // Quy tắc 3: Ngoại lệ cho khe 2 ghế kẹp sẵn (X _ _ X hoặc | _ _ X hoặc X _ _ |)
                            if (oldRunLen == 2)
                                continue;

                            var orphanSeat = seg[orphan];
                            bool isEdge = orphan == 0 || orphan == len - 1;
                            string msg = isEdge
                                ? $"Không được để trống 1 ghế sát biên/lối đi (ghế {orphanSeat.SeatNumber})."
                                : $"Không được để trống 1 ghế lẻ ở giữa (ghế {orphanSeat.SeatNumber}).";

                            return Fail(msg, new[] { orphanSeat.SeatId }, new[] { orphanSeat.SeatNumber });
                        }
                    }
                }
            }

            return Success();
        }

        private static List<List<SeatGridCell>> SplitIntoContiguousSegments(List<SeatGridCell> orderedRow)
        {
            var segments = new List<List<SeatGridCell>>();
            if (orderedRow.Count == 0) return segments;

            var current = new List<SeatGridCell> { orderedRow[0] };
            for (int i = 1; i < orderedRow.Count; i++)
            {
                if (orderedRow[i].ColIndex == orderedRow[i - 1].ColIndex + 1)
                {
                    current.Add(orderedRow[i]);
                }
                else
                {
                    segments.Add(current);
                    current = new List<SeatGridCell> { orderedRow[i] };
                }
            }
            segments.Add(current);
            return segments;
        }

        private static SeatValidationResult Success() =>
            new(true, null, Array.Empty<int>(), Array.Empty<string>());

        private static SeatValidationResult Fail(
            string msg,
            IEnumerable<int>? ids = null,
            IEnumerable<string>? numbers = null) =>
            new(false, msg, ids?.ToArray() ?? Array.Empty<int>(), numbers?.ToArray() ?? Array.Empty<string>());
    }
}
