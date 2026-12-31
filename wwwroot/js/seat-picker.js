(function (global) {
    'use strict';

    global.mountSeatPicker = function (selection, updateUI) {
        const byId = id => document.getElementById(id);
        const adult = byId('adultCount');
        const youth = byId('u22Count');
        const single = byId('singleMode');
        const choices = [...document.querySelectorAll('#guestQtyBar [name="adjacentCount"]')];
        const badge = byId('seatProgressBadge');
        const inspector = byId('seatHoverInfo');
        const alert = byId('step1ValidationAlert');
        const clear = byId('clearAllSeatsBtn');
        const chips = byId('barSelectedChips');
        const matrix = byId('seatMatrix');
        const available = () => selection.seats.filter(s => s.status === 'Active' && !s.isBooked).length;
        const amount = value => Math.round(value).toLocaleString('vi-VN') + ' ₫';
        const names = block => block.map(s => s.seatNumber).join(', ');

        function warn(message, ids = []) {
            alert.classList.remove('d-none');
            alert.textContent = message;
            for (const id of ids) selection.byId.get(id)?.el.classList.add('seat-orphan-warn');
            const bounds = alert.getBoundingClientRect();
            if (bounds.top < 60 || bounds.bottom > innerHeight - 145)
                alert.scrollIntoView({block: 'center'});
        }

        function changeCount() {
            const reset = selection.setTarget(Number(adult.value) + Number(youth.value));
            updateUI();
            if (reset && selection.target) warn('Đã bỏ các nhóm cũ. Hãy chọn lại ghế cho ' + selection.target + ' người.');
        }

        adult.addEventListener('change', changeCount);
        youth.addEventListener('change', changeCount);
        for (const choice of choices) {
            choice.addEventListener('change', () => {
                selection.preferred = Number(choice.value);
                updateUI();
            });
        }
        single.addEventListener('change', () => {
            selection.single = single.checked;
            selection.preferred = 0;
            updateUI();
        });
        clear.addEventListener('click', () => {
            selection.clear();
            updateUI();
        });

        function hint() {
            if (!selection.target) return 'Chọn số người để bắt đầu.';
            if (!selection.remaining) return 'Chạm lại để bỏ nhóm đã chọn.';
            if (selection.remaining === 1) return 'Chọn 1 ghế thường hoặc VIP.';
            if (selection.single) return 'Chọn từng ghế. Ghế đôi đi theo cặp.';
            const rest = selection.remaining - selection.size;
            return 'Chọn ' + selection.size + ' ghế liền nhau' + (rest ? ', sau đó thêm ' + rest + ' ghế.' : '.');
        }

        let preview = [];
        function clearPreview() {
            for (const seat of preview) seat.el.classList.remove('seat-preview');
            preview = [];
            inspector.textContent = hint();
        }

        function showPreview(seat) {
            clearPreview();
            const plan = selection.preview(seat.seatId);
            if (!plan.block) return;
            preview = plan.block;
            for (const item of preview) item.el.classList.add('seat-preview');
            inspector.textContent = (plan.removing ? 'Bỏ nhóm ' : 'Ghế ') + names(preview) +
                ' · ' + amount(preview.reduce((total, s) => total + s.price, 0));
        }

        function toggle(id) {
            clearPreview();
            const plan = selection.toggle(id);
            updateUI();
            if (plan.errorMessage) warn(plan.errorMessage, plan.offendingSeatIds);
        }

        for (const seat of selection.seats) {
            const btn = seat.el;
            btn.addEventListener('pointerenter', e => {
                if (e.pointerType !== 'touch' && !btn.disabled) showPreview(seat);
            });
            btn.addEventListener('pointerleave', clearPreview);
            // A tap also focuses the button before click. Keep the map still during that gesture.
            btn.addEventListener('focus', () => {
                if (btn.matches(':focus-visible')) showPreview(seat);
            });
            btn.addEventListener('blur', clearPreview);
            btn.addEventListener('click', () => toggle(seat.seatId));
        }

        function renderChips() {
            chips.replaceChildren();
            for (const block of selection.blocks) {
                const chip = document.createElement('button');
                chip.type = 'button';
                chip.className = 'lt-seat-chip';
                chip.textContent = names(block) + ' ×';
                chip.setAttribute('aria-label', 'Bỏ nhóm ghế ' + names(block));
                chip.addEventListener('click', () => {
                    toggle(block[0].seatId);
                    block[0].el.focus({preventScroll: true});
                });
                chips.append(chip);
            }
        }

        function render() {
            clearPreview();
            const ids = selection.ids;
            const free = available();
            const limit = Math.min(selection.limit, free);
            byId('availableSeatsCounter').textContent = free;
            for (const [control, other] of [[adult, youth], [youth, adult]]) {
                for (const option of control.options) {
                    option.disabled = Number(option.value) + Number(other.value) > limit && Number(option.value) > 0;
                }
            }
            byId('u22Note').hidden = !Number(youth.value);
            byId('step3Guests').textContent = [Number(adult.value) && adult.value + ' người lớn',
                Number(youth.value) && youth.value + ' U22'].filter(Boolean).join(' · ');
            single.checked = selection.single;
            single.disabled = selection.target < 2 || !selection.remaining;
            const sizes = selection.sizes;
            for (const choice of choices) {
                const count = Number(choice.value);
                choice.disabled = selection.single || !sizes.includes(count);
                choice.checked = !selection.single && count === selection.size;
            }
            const count = selection.target;
            badge.classList.toggle('complete', count > 0 && !selection.remaining);
            badge.textContent = !free ? 'Suất chiếu đã hết ghế.' : count > limit ?
                'Chỉ còn ' + free + ' ghế. Hãy giảm số người.' : count ?
                'Đã chọn ' + ids.size + '/' + count + ' ghế' : 'Sơ đồ ghế';
            matrix.inert = !count;
            clear.disabled = !ids.size;
            for (const seat of selection.seats) {
                const selected = ids.has(seat.seatId);
                seat.el.classList.toggle('seat-selected', selected);
                seat.el.setAttribute('aria-pressed', String(selected));
            }
            renderChips();
        }

        return {render, warn};
    };
})(window);
