// Groups describe one interaction on the map. Only the resulting seat IDs are sent to checkout.
(function (global) {
    'use strict';

    function sizesFor(remaining) {
        if (!remaining) return [];
        if (remaining <= 3) return [remaining];
        if (remaining === 4) return [4, 2];
        // Split larger parties into the fewest groups of 2–4, preferring balanced sizes.
        const groups = Math.ceil(remaining / 4);
        const preferred = Math.floor(remaining / groups);
        return [2, 3, 4]
            .filter(n => remaining - n >= (groups - 1) * 2 && remaining - n <= (groups - 1) * 4)
            .sort((a, b) => Math.abs(a - preferred) - Math.abs(b - preferred));
    }

    class SeatGroups {
        constructor(seats, limit) {
            this.seats = seats;
            this.limit = limit;
            this.target = 0;
            this.blocks = [];
            this.single = false;
            this.preferred = 0;
            this.rows = new Map();
            this.pairs = new Map();
            this.byId = new Map();
            for (const seat of seats) {
                this.byId.set(seat.seatId, seat);
                if (!this.rows.has(seat.rowIndex)) this.rows.set(seat.rowIndex, new Map());
                this.rows.get(seat.rowIndex).set(seat.colIndex, seat);
                if (seat.seatType === 'Couple' && seat.coupleGroupId) {
                    if (!this.pairs.has(seat.coupleGroupId)) this.pairs.set(seat.coupleGroupId, []);
                    this.pairs.get(seat.coupleGroupId).push(seat);
                }
            }
        }

        get ids() { return new Set(this.blocks.flat().map(s => s.seatId)); }
        get remaining() { return this.target - this.blocks.reduce((sum, block) => sum + block.length, 0); }
        get sizes() { return sizesFor(this.remaining); }
        get size() {
            if (!this.remaining) return 0;
            if (this.single) return 1;
            const sizes = this.sizes;
            return sizes.includes(this.preferred) ? this.preferred : sizes[0];
        }

        setTarget(count) {
            if (!Number.isInteger(count) || count < 0 || count > this.limit) return false;
            const reset = this.ids.size > count;
            if (reset) this.clear();
            this.target = count;
            this.preferred = 0;
            if (count < 2) this.single = false;
            return reset;
        }

        clear() {
            this.blocks = [];
            this.preferred = 0;
        }

        // A server update invalidates the whole block containing the changed seat.
        updateAvailability(ids, state) {
            for (const id of ids) {
                const seat = this.byId.get(id);
                if (!seat || seat.status !== 'Active') continue;
                seat.seatState = state;
                seat.isBooked = state !== 'Available';
            }
            const before = this.blocks.length;
            this.blocks = this.blocks.filter(block => !block.some(s => s.isBooked));
            if (before === this.blocks.length) return false;
            this.preferred = 0;
            return true;
        }

        preview(id) {
            const existing = this.blocks.find(block => block.some(s => s.seatId === id));
            if (existing) return {block: existing, removing: true};
            if (!this.target) return {errorMessage: 'Chọn số người trước khi chọn ghế.'};
            if (!this.remaining) return {errorMessage: 'Đã đủ số ghế. Chạm vào nhóm đã chọn để đổi chỗ.'};

            const anchor = this.byId.get(id);
            if (!anchor || anchor.status !== 'Active' || anchor.isBooked)
                return {errorMessage: 'Ghế này không còn trống.'};

            let size = this.size;
            if (anchor.seatType === 'Couple') {
                if (this.single) size = 2;
                if (this.remaining < 2 || size % 2)
                    return {errorMessage: 'Ghế đôi cần chọn trọn cặp. Hãy chọn nhóm 2 hoặc 4 ghế.'};
            }

            const row = this.rows.get(anchor.rowIndex);
            const selected = this.ids;
            let invalid;
            // Try starting at the clicked seat, then slide left. The anchor must stay in the block.
            for (let shift = 0; shift < size; shift++) {
                const block = Array.from({length: size}, (_, i) => row.get(anchor.colIndex - shift + i));
                if (block.some(s => !s || s.status !== 'Active' || s.isBooked || selected.has(s.seatId)
                    || s.seatType !== anchor.seatType)) continue;

                if (block.some(s => {
                    if (s.seatType !== 'Couple') return false;
                    const pair = this.pairs.get(s.coupleGroupId);
                    return pair?.length !== 2 || !pair.every(other => block.includes(other));
                })) continue;

                const next = new Set([...selected, ...block.map(s => s.seatId)]);
                const check = global.CinemaSeatValidator.validate(this.seats, next, {maxSeats: this.limit});
                if (check.isValid) return {block};
                // An intermediate one-seat gap may be filled by the next group.
                invalid ??= size < this.remaining ? {block} : check;
            }
            return invalid || {errorMessage: 'Không đủ ' + size + ' ghế liền nhau cùng loại ở đây. Hãy chọn vị trí khác hoặc chọn từng ghế.'};
        }

        toggle(id) {
            const plan = this.preview(id);
            if (plan.block) {
                if (plan.removing) this.blocks.splice(this.blocks.indexOf(plan.block), 1);
                else this.blocks.push(plan.block);
                this.preferred = 0;
            }
            return plan;
        }
    }

    global.CinemaSeatGroups = SeatGroups;
})(window);
