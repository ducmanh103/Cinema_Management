(() => {
    'use strict';
    const stage = document.querySelector('.marquee-stage');
    const slides = [...document.querySelectorAll('.marquee-slide')];
    if (slides.length > 1) {
        let index = 0;
        const two = number => String(number).padStart(2, '0');
        const change = step => {
            slides[index].hidden = true;
            index = (index + step + slides.length) % slides.length;
            slides[index].hidden = false;
            stage.querySelector('[aria-live]').textContent = two(index + 1) + ' / ' + two(slides.length);
        };
        stage.querySelectorAll('[data-step]').forEach(btn => btn.addEventListener('click', () => change(Number(btn.dataset.step))));
        let start;
        stage.addEventListener('touchstart', e => { start = e.touches[0]; }, {passive:true});
        stage.addEventListener('touchend', e => {
            if (!start || e.touches.length) return;
            const dx = e.changedTouches[0].clientX - start.clientX;
            const dy = e.changedTouches[0].clientY - start.clientY;
            if (Math.abs(dx) > 60 && Math.abs(dx) > Math.abs(dy) * 2) change(dx < 0 ? 1 : -1);
            start = null;
        }, {passive:true});
    }
    const form = document.getElementById('quickForm');
    if (!form) return;
    const toggle = document.querySelector('.quick-toggle');
    toggle.addEventListener('click', () => {
        toggle.setAttribute('aria-expanded', String(toggle.getAttribute('aria-expanded') !== 'true'));
    });
    const options = JSON.parse(document.getElementById('quickData').textContent);
    const [film, cinema, date, time] = form.querySelectorAll('select');
    const submit = form.querySelector('button');
    const price = document.getElementById('qbPrice');
    function populate(control, items) {
        control.length = 1;
        control.value = '';
        for (const item of items) control.add(new Option(item.text, item.id));
        control.disabled = !items.length;
    }
    const venues = () => options[film.value] || [];
    const dates = () => venues().find(c => String(c.id) === cinema.value)?.dates || [];
    function chooseDay() {
        const sessions = dates().find(d => d.date === date.value)?.times || [];
        time.replaceChildren(time.options[0]);
        let group;
        // Keep chronological order while showing the base price in the native picker.
        for (const session of sessions) {
            if (!group || group.label !== session.price) {
                group = document.createElement('optgroup');
                group.label = session.price;
                time.append(group);
            }
            group.append(new Option(session.text, session.id));
        }
        time.disabled = !sessions.length;
        updatePrice();
    }
    function updatePrice() {
        submit.disabled = !time.value;
        price.textContent = time.value ? 'Từ ' + time.selectedOptions[0].parentElement.label : '';
    }
    function chooseCinema() {
        populate(date, dates().map(d => ({id:d.date, text:d.date})));
        chooseDay();
    }
    function chooseFilm() {
        populate(cinema, venues().map(c => ({id:c.id, text:c.name})));
        try {
            const last = localStorage.getItem('cinemahub.lastTheater');
            if (venues().some(c => String(c.id) === last)) cinema.value = last;
        } catch { /* Storage is optional. */ }
        chooseCinema();
    }
    film.addEventListener('change', chooseFilm);
    cinema.addEventListener('change', chooseCinema);
    date.addEventListener('change', chooseDay);
    time.addEventListener('change', updatePrice);
    form.addEventListener('submit', event => {
        if (!time.value) return event.preventDefault();
        try { localStorage.setItem('cinemahub.lastTheater', cinema.value); } catch { /* Optional. */ }
    });
    chooseFilm();
})();
