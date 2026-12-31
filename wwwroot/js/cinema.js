(() => {
    'use strict';
    document.querySelectorAll('.film-art img,.guide-poster img,.film-cover,.marquee-image,.film-backdrop,.home-news img,.nw-article-img,.sales-chart img,.lt-hero-poster').forEach(image => {
        function finish() {
            image.classList.remove('art-loading');
            if (!image.naturalWidth) {
                image.classList.add('art-missing');
                image.src = '/img/film-placeholder.svg';
            }
        }
        if (image.complete) finish();
        else {
            image.classList.add('art-loading');
            image.addEventListener('load', finish, {once:true});
            image.addEventListener('error', finish, {once:true});
        }
    });

    const modal = document.querySelector('#filmTrailer');
    if (modal) {
        const player = modal.querySelector('iframe');
        let origin;
        document.addEventListener('click', event => {
            const button = event.target.closest('[data-video]');
            if (!button || !/^https:\/\/www\.youtube\.com\/embed\/[\w-]{11}$/.test(button.dataset.video)) return;
            origin = button;
            modal.querySelector('h2').textContent = button.dataset.filmTitle;
            player.src = button.dataset.video + '?autoplay=1';
            bootstrap.Modal.getOrCreateInstance(modal).show();
        });
        modal.addEventListener('hidden.bs.modal', () => {
            player.removeAttribute('src');
            origin?.focus({preventScroll:true});
        });
    }

    const catalog = document.querySelector('[data-catalog]');
    if (!catalog) return;
    const key = 'cinemahub.savedMovies';
    let saved = new Set();
    try {
        const ids = JSON.parse(localStorage.getItem(key) || '[]');
        if (Array.isArray(ids)) saved = new Set(ids.map(String));
    } catch { /* Storage may be unavailable in private browsing. */ }

    const search = catalog.querySelector('[data-search]');
    const genre = catalog.querySelector('[data-genre]');
    const tabs = [...catalog.querySelectorAll('[data-filter]')];
    const cards = [...catalog.querySelectorAll('[data-film]')];
    const count = catalog.querySelector('[data-count]');
    const empty = catalog.querySelector('.catalog-empty');
    const more = catalog.querySelector('[data-more]');
    const limit = Number(catalog.dataset.limit) || Infinity;
    let active = tabs.find(t => t.getAttribute('aria-pressed') === 'true') || tabs[0];
    let expanded = false;
    const normalize = value => value.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd').trim();

    function render() {
        const query = normalize(search?.value || '');
        const filter = active.dataset.filter;
        tabs.forEach(tab => tab.setAttribute('aria-pressed', String(tab === active)));
        let matches = 0;
        for (const card of cards) {
            const {film, status, genres, title} = card.dataset;
            const matchesStatus = filter === 'saved' ? saved.has(film) : !filter || filter === status;
            const show = matchesStatus && (!genre?.value || genres.split('|').includes(genre.value)) &&
                normalize(title + ' ' + genres).includes(query);
            if (show) matches++;
            card.hidden = !show || (!expanded && matches > limit);
            const heart = card.querySelector('[data-save]');
            heart.setAttribute('aria-pressed', String(saved.has(film)));
            heart.querySelector('i').className = saved.has(film) ? 'bi bi-heart-fill' : 'bi bi-heart';
        }
        if (count) count.textContent = matches + ' phim';
        empty.hidden = matches !== 0;
        if (more) {
            more.hidden = matches <= limit;
            more.textContent = expanded ? 'Thu gọn' : 'Xem thêm ' + (matches - limit) + ' phim';
        }
    }

    tabs.forEach(tab => tab.addEventListener('click', () => {
        active = tab;
        expanded = false;
        render();
    }));
    catalog.addEventListener('click', event => {
        const button = event.target.closest('[data-save]');
        if (!button) return;
        const id = button.dataset.save;
        if (saved.has(id)) saved.delete(id);
        else saved.add(id);
        try { localStorage.setItem(key, JSON.stringify([...saved])); } catch { /* Keep this tab's selection. */ }
        render();
        if (active.dataset.filter === 'saved') active.focus({preventScroll:true});
    });
    search?.addEventListener('input', render);
    genre?.addEventListener('change', render);
    more?.addEventListener('click', () => {
        expanded = !expanded;
        render();
        if (!expanded) catalog.scrollIntoView();
    });
    catalog.querySelector('[data-reset]')?.addEventListener('click', () => {
        if (search) search.value = '';
        if (genre) genre.value = '';
        tabs[0].click();
        tabs[0].focus();
    });
    render();
})();
