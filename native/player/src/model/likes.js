// Read the public cards as SoundCloud appends them. The generator lets the
// existing catalog parser skip previously processed DOM elements.
(() => {
    if (location.origin !== 'https://soundcloud.com' ||
        decodeURIComponent(location.pathname).replace(/\/$/, '') !== ROUTE) return null;
    const state = window.__vpadluLikes ??= {seen: new WeakMap(), stable: 0};
    const list = document.querySelector('.soundList.lazyLoadingList .lazyLoadingList__list');
    // Visit appended cards and the last batch that was still rendering.
    // Recheck the whole list once when the loading footer disappears.
    function* titles(selector) {
        if (!list) return;
        const cards = list.children;
        const verify = !list.nextElementSibling && !state.checked;
        const start = !verify && state.last && cards[state.count - 1] === state.last
            ? state.previous : 0;
        state.previous = Math.max(0, (state.count || 0) - 12);
        state.count = cards.length;
        state.last = list.lastElementChild;
        state.checked = !list.nextElementSibling;
        for (let i = start; i < cards.length; i++) {
            yield* cards[i].querySelectorAll(selector);
        }
    }
    function* pending(selector, rows) {
        for (const a of titles(selector)) {
            const previous = state.seen.get(a);
            const retry = previous?.path === a.pathname;
            if (retry && previous.complete) continue;
            // Revisit cards without artwork in the moving tail and at the final
            // pass. Return an existing card only if its image has appeared.
            if (!retry && previous !== null && list.nextElementSibling) {
                state.seen.set(a, null);
                continue;
            }
            const before = rows.length;
            yield a;
            if (rows.length === before) continue;
            const complete = /^https:\/\/[^/]+\.sndcdn\.com\//i.test(rows[before].Artwork);
            state.seen.set(a, {path: a.pathname, complete});
            if (retry && !complete) rows.pop();
        }
    }
    const items = LIST;
    if (!Array.isArray(items)) return null;
    // On the signed-in user's own list, membership is reliable even
    // before SoundCloud has hydrated a card's heart. A public profile
    // selected manually is not evidence that these are our likes.
    const profile = document.querySelector('header a.header__userNavUsername[href], header a.userNav__username[href], header .userNav__item--user a[href^="/"]');
    if (profile?.origin === location.origin && profile.pathname.replace(/\/$/, '') + '/likes' === ROUTE) {
        for (const item of items) if (!item.IsPlaylist) item.IsLiked = true;
    }
    const bottom = document.documentElement.scrollHeight;
    const atBottom = window.innerHeight + scrollY >= bottom - 2;
    const empty = !list && !!document.querySelector('.userLikes__empty, .userStream__empty, .emptyNetworkPage');
    // While more pages are available the list has a loading footer. Never
    // use a slow response or an unrecognised error page as an end marker.
    const terminal = list && list.childElementCount > 0 && !list.nextElementSibling &&
        !list.parentElement.querySelector('.loading, .error, [role="alert"]');
    if ((terminal && atBottom || empty) && !items.length && state.height === bottom) {
        state.stable++;
    } else {
        state.stable = 0;
    }
    state.height = bottom;
    if (!atBottom) window.scrollTo(0, bottom);
    else if (!terminal && !empty) window.scrollBy(0, -180);
    return {items, end: !!terminal && state.stable >= 4, empty: empty && state.stable >= 4};
})()
