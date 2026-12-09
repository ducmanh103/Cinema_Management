(function (global) {
    'use strict';

    /**
     * Client-side mirror của SeatSelectionRuleValidator (3 quy tắc ghế lẻ CGV/Lotte + Couple).
     * seats: [{ seatId, seatNumber, rowIndex, colIndex, seatType, coupleGroupId, status, isBooked }]
     * selectedIds: Set<number> hoặc Array<number>
     */
    function validateSeatSelection(seats, selectedIdsInput, options) {
        var opts = options || {};
        var bypassOrphanRule = !!opts.bypassOrphanRule;
        var maxSeats = opts.maxSeats || 8;
        var selectedSet = selectedIdsInput instanceof Set ? selectedIdsInput : new Set(selectedIdsInput || []);

        if (selectedSet.size === 0) {
            return { isValid: false, errorMessage: 'Vui lòng chọn ít nhất 1 ghế.', offendingSeatIds: [] };
        }
        if (!bypassOrphanRule && selectedSet.size > maxSeats) {
            return { isValid: false, errorMessage: 'Mỗi đơn đặt vé trực tuyến tối đa ' + maxSeats + ' ghế.', offendingSeatIds: [] };
        }

        var seatById = new Map();
        var activeCoupleMap = new Map();
        seats.forEach(function (s) {
            seatById.set(s.seatId, s);
            if (s.status === 'Active' && s.seatType === 'Couple' && s.coupleGroupId) {
                if (!activeCoupleMap.has(s.coupleGroupId)) activeCoupleMap.set(s.coupleGroupId, []);
                activeCoupleMap.get(s.coupleGroupId).push(s);
            }
        });

        for (var sid of selectedSet) {
            var seat = seatById.get(sid);
            if (!seat || seat.status !== 'Active' || seat.isBooked) {
                return { isValid: false, errorMessage: 'Có ghế không khả dụng hoặc đã được giữ.', offendingSeatIds: [sid] };
            }
            if (seat.seatType === 'Couple' && seat.coupleGroupId) {
                var pair = activeCoupleMap.get(seat.coupleGroupId) || [];
                var missing = pair.some(function (p) { return !selectedSet.has(p.seatId); });
                if (missing) {
                    return {
                        isValid: false,
                        errorMessage: 'Ghế đôi (' + pair.map(function (p) { return p.seatNumber; }).join(' & ') + ') phải được chọn cả cặp.',
                        offendingSeatIds: pair.map(function (p) { return p.seatId; })
                    };
                }
            }
        }

        if (bypassOrphanRule) {
            return { isValid: true, errorMessage: null, offendingSeatIds: [] };
        }

        // Nhóm theo RowIndex
        var byRow = new Map();
        seats.forEach(function (s) {
            if (s.status !== 'Active') return;
            if (!byRow.has(s.rowIndex)) byRow.set(s.rowIndex, []);
            byRow.get(s.rowIndex).push(s);
        });

        var sortedRowKeys = Array.from(byRow.keys()).sort(function (a, b) { return a - b; });
        for (var rIdx = 0; rIdx < sortedRowKeys.length; rIdx++) {
            var rowSeats = byRow.get(sortedRowKeys[rIdx]).slice().sort(function (a, b) {
                return a.colIndex - b.colIndex || a.seatId - b.seatId;
            });

            // Tách thành đoạn liên tiếp (lối đi / ghế bảo trì chia đoạn)
            var segments = [];
            if (rowSeats.length > 0) {
                var cur = [rowSeats[0]];
                for (var k = 1; k < rowSeats.length; k++) {
                    if (rowSeats[k].colIndex === rowSeats[k - 1].colIndex + 1) {
                        cur.push(rowSeats[k]);
                    } else {
                        segments.push(cur);
                        cur = [rowSeats[k]];
                    }
                }
                segments.push(cur);
            }

            for (var sIdx = 0; sIdx < segments.length; sIdx++) {
                var seg = segments[sIdx];
                if (seg.length <= 1) continue;
                if (!seg.some(function (s) { return selectedSet.has(s.seatId); })) continue;

                var len = seg.length;
                var oldOcc = seg.map(function (s) { return !!s.isBooked; });
                var sel = seg.map(function (s) { return selectedSet.has(s.seatId); });
                var newOcc = seg.map(function (s, idx) { return oldOcc[idx] || sel[idx]; });

                var i = 0;
                while (i < len) {
                    if (newOcc[i]) { i++; continue; }
                    var l = i;
                    while (i < len && !newOcc[i]) i++;
                    var r = i - 1;
                    if (r - l + 1 === 1) {
                        var orphan = l;
                        var touchesSel = (orphan > 0 && sel[orphan - 1]) || (orphan < len - 1 && sel[orphan + 1]);
                        if (!touchesSel) continue;

                        var oldL = orphan;
                        while (oldL > 0 && !oldOcc[oldL - 1]) oldL--;
                        var oldR = orphan;
                        while (oldR < len - 1 && !oldOcc[oldR + 1]) oldR++;
                        var oldRunLen = oldR - oldL + 1;

                        if (oldRunLen === 2) continue; // Ngoại lệ khe 2 ghế kẹp sẵn

                        var oSeat = seg[orphan];
                        var isEdge = (orphan === 0 || orphan === len - 1);
                        return {
                            isValid: false,
                            errorMessage: isEdge
                                ? 'Không được để trống 1 ghế sát biên/lối đi (ghế ' + oSeat.seatNumber + ').'
                                : 'Không được để trống 1 ghế lẻ ở giữa (ghế ' + oSeat.seatNumber + ').',
                            offendingSeatIds: [oSeat.seatId]
                        };
                    }
                }
            }
        }

        return { isValid: true, errorMessage: null, offendingSeatIds: [] };
    }

    global.CinemaSeatValidator = {
        validate: validateSeatSelection
    };
})(window);
