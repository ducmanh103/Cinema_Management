'use strict';

const assert = require('node:assert/strict');
const puppeteer = require('puppeteer-core');

const base = new URL(process.argv[2] || 'http://127.0.0.1:5074');
assert(['localhost', '127.0.0.1', '[::1]'].includes(base.hostname), 'Use a local instance with the sample database');
const chrome = process.env.CHROME_PATH || (process.platform === 'win32'
    ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : '/usr/bin/google-chrome');
const widths = [320, 360, 390, 430, 576, 768, 820, 992, 1024, 1200, 1280, 1440, 1920];

async function run() {
    const browser = await puppeteer.launch({executablePath: chrome, headless: true});
    try {
        const page = await browser.newPage();
        const failures = new Set();
        page.on('pageerror', error => failures.add(error.message));
        page.on('response', response => {
            const url = new URL(response.url());
            if (url.origin === base.origin && response.status() >= 400)
                failures.add(response.status() + ' ' + url.pathname);
        });
        // Only the trailer dialog and its source are under test.
        await page.setRequestInterception(true);
        page.on('request', request => {
            if (request.isNavigationRequest() && request.url().startsWith('https://www.youtube.com/embed/'))
                return request.respond({status: 200, contentType: 'text/html', body: '<title>Trailer</title>'});
            return request.continue();
        });
        const go = async path => {
            const response = await page.goto(new URL(path, base).href, {waitUntil: 'domcontentloaded'});
            assert.equal(response.status(), 200, path);
            await page.evaluate(() => document.fonts.ready);
        };
        const size = async width => {
            await page.setViewport({width, height: width < 370 ? 640 : 844});
            await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        };
        const navigate = async selector => {
            await Promise.all([page.waitForNavigation({waitUntil: 'domcontentloaded'}), page.click(selector)]);
        };
        const choose = async selector => {
            const id = await page.$eval(selector, e => e.options[1]?.value);
            assert(id, 'No options for ' + selector);
            await page.select(selector, id);
            return id;
        };

        await size(390);
        await go('/');
        const filmId = await page.$eval('#qbMovie', e => e.options[1].value);
        const routes = ['/', '/Movies', '/Movies/Details/' + filmId, '/Showtimes?movieId=' + filmId,
            '/Home/Theaters', '/Home/News', '/Home/About', '/Account/Login', '/Account/Register'];
        for (const route of routes) {
            await go(route);
            for (const width of widths) {
                await size(width);
                const problems = await page.evaluate(() => {
                    const selectors = [
                        'html', 'body', '.ch-masthead-inner', '.ch-mobile-dock', '.ch-dock-item',
                        '.cinema-wrap', '.show-guide', '.guide-film', '.cinema-picker', '.session-list',
                        '.catalog-bar', '.film-grid', '.film-actions', '.marquee-content', '.quick-buy',
                        '.quick-toggle', '#quickForm', '.venue-grid', '.venue', '.ch-auth-dossier',
                        '.buy-action', '.outline-action', '.session', '.nw-article-grid', '.nw-article-card'
                    ];
                    const errors = new Set();
                    for (const el of document.querySelectorAll(selectors.join(','))) {
                        const rect = el.getBoundingClientRect();
                        if (!rect.width) continue;
                        if (rect.left < -1 || rect.right > innerWidth + 1 || el.scrollWidth > el.clientWidth + 2)
                            errors.add('overflow ' + (el.className || el.tagName));
                        if (el.matches('.buy-action,.outline-action,.session,.quick-toggle') && rect.height < 40)
                            errors.add('small action ' + el.className);
                    }
                    const grid = document.querySelector('.film-grid');
                    if (grid && (innerWidth <= 430 || innerWidth >= 1200)) {
                        const columns = getComputedStyle(grid).gridTemplateColumns.split(' ').length;
                        if (columns !== (innerWidth <= 430 ? 2 : 5)) errors.add('film columns ' + columns);
                    }
                    return [...errors];
                });
                for (const problem of problems) failures.add(route + ' ' + width + 'px ' + problem);
            }
        }
        console.log('Checked ' + routes.length + ' pages at ' + widths.length + ' widths');
        await size(390);
        await go('/');
        await page.click('[data-bs-target="#cinemaMobileDrawer"]');
        await page.waitForSelector('#cinemaMobileDrawer.show:not(.showing)');
        await page.click('#cinemaMobileDrawer .btn-close');
        await page.waitForSelector('#cinemaMobileDrawer', {hidden: true});
        await page.click('#mobileDockChatBtn');
        await page.waitForSelector('#chatbot-panel.active');
        await page.keyboard.press('Escape');
        await page.waitForSelector('#chatbot-panel:not(.active)');
        const title = () => page.$eval('.marquee-slide:not([hidden]) h1', e => e.textContent);
        const first = await title();
        await page.click('[data-step="1"]');
        assert.notEqual(await title(), first);
        await page.click('[data-step="-1"]');
        assert.equal(await title(), first);

        await page.click('.quick-toggle');
        assert(await page.$eval('#quickForm button', e => e.disabled));
        await choose('#qbMovie');
        const theater = await choose('#qbTheater');
        await choose('#qbDate');
        await choose('#qbTime');
        for (const width of widths) {
            await size(width);
            const priceOk = await page.evaluate(() => {
                const price = document.querySelector('#qbPrice');
                const group = document.querySelector('#qbTime').selectedOptions[0].parentElement;
                const box = price.getBoundingClientRect();
                return group.label.endsWith('₫') && price.textContent.includes(group.label) &&
                    box.width > 0 && box.left >= 0 && box.right <= innerWidth &&
                    price.scrollWidth <= price.clientWidth + 1 && document.body.scrollWidth <= innerWidth;
            });
            assert(priceOk, 'Quick booking price at ' + width);
        }
        await size(390);
        await page.select('#qbDate', '');
        assert.equal(await page.$eval('#qbPrice', el => el.textContent), '');
        assert(await page.$eval('#quickForm button', e => e.disabled));
        await choose('#qbDate');
        const session = await choose('#qbTime');
        await navigate('#quickForm button');
        const login = new URL(page.url());
        assert.equal(login.pathname, '/Account/Login');
        assert.equal(login.searchParams.get('ReturnUrl'), '/Booking/SelectSeat?showtimeId=' + session);
        await go('/');
        await page.select('#qbMovie', filmId);
        assert.equal(await page.$eval('#qbTheater', e => e.value), theater);

        await go('/Movies');
        const card = '[data-film]:not([hidden])';
        await page.click(card + ' [data-save]');
        await go('/Movies');
        await page.click('[data-filter="saved"]');
        assert.equal((await page.$$(card)).length, 1);
        await page.click(card + ' [data-save]');
        assert.equal((await page.$$(card)).length, 0);
        await page.click('[data-reset]');
        await choose('[data-genre]');
        assert(await page.$(card));
        await page.type('[data-search]', 'xyz-987-no-matches');
        assert.equal(await page.$(card), null);
        await page.click('[data-reset]');
        await page.click(card + ' [data-video]');
        await page.waitForSelector('#filmTrailer.show');
        assert.match(await page.$eval('#filmTrailer iframe', e => e.src), /^https:\/\/www\.youtube\.com\/embed\//);
        await page.click('#filmTrailer .btn-close');
        await page.waitForSelector('#filmTrailer iframe:not([src])');

        await go('/Showtimes?movieId=' + filmId + '&theaterId=' + theater);
        assert.equal((await page.$$('.day-strip a')).length, 14);
        await navigate('.day-strip a:last-child');
        assert(await page.$('.day-strip a:last-child[aria-current="date"]'));
        assert.equal(new URL(page.url()).searchParams.get('theaterId'), theater);
        assert(await page.$eval('.day-strip a[aria-current]', el => el.getBoundingClientRect().right <= innerWidth));
        await page.setViewport({width: 390, height: 844, isMobile: true, hasTouch: true});
        await go('/');
        const beforeSwipe = await title();
        await page.touchscreen.touchStart(310, 200);
        await page.touchscreen.touchMove(190, 200);
        await page.touchscreen.touchMove(75, 200);
        await page.touchscreen.touchEnd();
        assert.notEqual(await title(), beforeSwipe);
        for (const [width, height] of [[568, 320], [667, 375], [844, 390]]) {
            await page.setViewport({width, height, isMobile: true, hasTouch: true});
            await page.tap('#mobileDockChatBtn');
            await page.waitForSelector('#chatbot-panel.active:not([inert])');
            assert(await page.$eval('#chatbot-body', e => e.clientHeight > 130));
            await page.keyboard.press('Escape');
            await page.waitForSelector('#chatbot-panel[inert]');
        }
        assert.deepEqual([...failures], []);
        console.log('PASS: responsive layout, navigation, chat, quick booking, favorites, search, trailer and calendar');
    } finally {
        await browser.close();
    }
}

run().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
