(() => {
    const search = document.querySelector('#theaterSearchInput');
    const count = document.querySelector('.venue-count');
    const cards = document.querySelectorAll('.venue');
    const normalize = text => text.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd').trim();
    function filter() {
        const query = normalize(search.value);
        let visible = 0;
        for (const card of cards) {
            card.hidden = !normalize(card.dataset.name).includes(query);
            if (!card.hidden) visible++;
        }
        count.textContent = visible ? visible + ' rạp' : 'Không tìm thấy rạp phù hợp.';
    }
    search.addEventListener('input', filter);
    filter();
})();
