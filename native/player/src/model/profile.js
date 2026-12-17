(() => {
    if (location.origin !== 'https://soundcloud.com' || decodeURIComponent(location.pathname).replace(/\/$/,'') !== ROUTE) return null;
    const handle = location.pathname.split('/')[1];
    const text = n => (n?.textContent || '').replace(/\s+/g,' ').trim();
    const find = css => document.querySelector(css);
    const header = find('.profileHeader, .profileHeaderInfo');
    const name = text(find('.profileHeaderInfo__userName, .profileHeaderInfo__name, .profileHeader h1')).replace(/\s+Verified$/i, '');
    const avatar = header?.querySelector('img[src*="sndcdn.com"]')?.src ||
        header?.querySelector('.profileHeaderInfo__avatar [style*="sndcdn.com"],.userAvatar [style*="sndcdn.com"],.sc-artwork[style*="sndcdn.com"]')?.style.backgroundImage?.match(/https:\/\/[^"') ]+/)?.[0] ||
        find('meta[property="og:image"][content*="sndcdn.com"]')?.content || '';
    const count = key => {
        const stat = find('.infoStats a[href$="/'+key+'"],.infoStats__stat.'+key);
        if (!stat) return '';
        return ((stat.title || stat.getAttribute('aria-label') || '').match(/[\d][\d,.\s]*/)?.[0] ||
            text(stat.querySelector('.infoStats__value, .infoStats__statValue')) || text(stat).match(/[\d][\d,.\s]*[MK]?/i)?.[0] || '').trim();
    };
    const links = [];
    for (const a of document.querySelectorAll('.web-profiles a, .webProfiles a, .webProfile a, a.webProfile, .userInfoBar a[rel~="me"], .userInfoBar__webProfiles a,.userInfoBar__description a, .userDescription a,.truncatedUserDescription a, .userInfo a[target="_blank"]')) {
        if (!/^https?:$/.test(a.protocol) || a.origin === location.origin || links.some(v=>v.url===a.href)) continue;
        links.push({name:(text(a)||a.title||a.hostname).slice(0,120),url:a.href.slice(0,2048)});
        if (links.length>=40) break;
    }
    const description = find('.truncatedUserDescription__content, .truncatedUserDescription__wrapper, .profileSidebar__description, .userInfo__description, .userDescription, .userInfoBar__description') ||
        find('.truncatedUserDescription__collapse')?.parentElement;
    const bio = (description?.innerText || description?.textContent || '').replace(/\s*(Show more|Show less)\s*$/i,'').trim().slice(0,8000);
    const locationText = text(find('.profileHeaderInfo__additional, .profileHeaderInfo__city, .profileHeaderInfo__location'));
    const profile={handle,name,avatar,bio,location:locationText,followers:count('followers'),following:count('following'),tracks:count('tracks'),links};
    const items = LIST;
    return {profile, items: Array.isArray(items) ? items : [], ready: document.readyState==='complete',
        empty: !!document.querySelector('.emptyList,.userStream__empty,.emptyNetworkPage,.userPlaylists__empty,.userTracks__empty')};
})()
