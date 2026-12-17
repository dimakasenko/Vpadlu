(() => {
    if (location.origin !== 'https://soundcloud.com' || location.pathname !== '/search/people'
        || new URLSearchParams(location.search).get('q') !== QUERY) return null;
    const people = [], seen = new Set();
    const text = n => (n?.textContent || '').replace(/\s+/g,' ').trim();
    for (const row of document.querySelectorAll('.userItem, .searchList__item, .searchItem, .userBadge, .userTile')) {
        const a = row.querySelector('a.userItem__titleLink, .userBadge__title a, .userItem__title a, a.sc-link-primary, a[href^="/"]');
        if (!a || a.origin !== location.origin || !/^\/[\w-]+\/?$/.test(a.pathname)) continue;
        const handle = a.pathname.split('/')[1];
        if (seen.has(handle)) continue;
        const name = text(row.querySelector('.userItem__titleLink,.userBadge__title a,.userTile__title')) || text(a) || a.title;
        if (!name) continue;
        const avatar = row.querySelector('img[src*="sndcdn.com"]')?.src ||
            row.querySelector('[style*="sndcdn.com"]')?.style.backgroundImage?.match(/https:\/\/[^"') ]+/)?.[0] || '';
        const followers = text(row.querySelector('.userItem__followers, .userItem__followersCount, .sc-ministats-followers, .userBadge__stats .sc-ministats-followers'));
        people.push({handle, name: name.slice(0,200).replace(/\s+Verified$/i, ''), avatar, followers: followers.slice(0,60)});
        seen.add(handle);
    }
    return {people, ready: document.readyState === 'complete', empty: !!document.querySelector('.searchList__empty,.emptySearch,.searchResults__empty')};
})()
