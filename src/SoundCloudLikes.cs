using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace NaPovtore;

internal sealed partial class Library
{
    // Never use the first heart on the page. Other tracks, the mini-player
    // and recommendations can all render their own buttons.
    internal const string LikeControl = """
    (doc, loc, path, desired, signedIn=false, search=false) => {
        if (loc.origin !== 'https://soundcloud.com') return 'wait';
        const clean = p => decodeURI(p).replace(/\/$/,'');
        const route = clean(loc.pathname);
        if (route === '/signin') return 'login';
        const matches = a => a.origin === loc.origin && clean(a.pathname) === clean(path);
        if (search ? route !== '/search/sounds' : !matches(loc)) return 'wait';
        const visible = node => !node.closest('[hidden],[aria-hidden="true"]') &&
            (!doc.defaultView || node.getClientRects().length>0);
        const any = selector => [...doc.querySelectorAll(selector)].some(visible);
        if (any('header .loginButton, .header__login, .loginModal, header a[href="/signin"]')) return 'login';
        const user = doc.querySelector('header .userNav, header .header__userNavUsername, header .userNav__username, header .userNav__item--user, header .userNav__avatar, .header__userNav a[href^="/"], .userNav__item--user a[href^="/"], header a[href="/you/likes"], header .header__userNav button, header .notifications, header a[href="/messages"]');
        // A compact header can omit the profile link. Only accept that layout
        // after account discovery and with an initialized, non-guest header.
        if (!user && !(signedIn && any('header .header__moreButton'))) return 'wait';

        let scope=doc, selector='.listenEngagement__actions, .listenEngagement .soundActions, .listenEngagement__footer .soundActions';
        if (search) {
            const rows = new Set([...doc.querySelectorAll('a.soundTitle__title[href]')]
                .filter(a=>visible(a) && matches(a) && !a.closest('aside,.sidebar,.l-sidebar,.playControls,footer'))
                .map(a=>a.closest('.sound,.searchItem')).filter(Boolean));
            if (rows.size!==1) return 'wait';
            scope=[...rows][0];
            selector='.soundActions';
        } else {
            const canonical=doc.querySelector('link[rel="canonical"][href]');
            if (canonical && !matches(new URL(canonical.href,loc.origin))) return 'wait';
        }
        const label = b => (b.getAttribute('aria-label') || b.title || '').trim();
        const unlike = /^(unlike\b|remove from liked|убрать (из )?нравится|больше не нравится|いいねを取り消す)/i;
        const buttons = [...scope.querySelectorAll(':is('+selector+') :is(button,[role="button"])')]
            .filter(b=>visible(b) && !b.closest('aside,.sidebar,.l-sidebar,.playControls,.soundBadge,.relatedSounds,.commentItem,.comment,.trackItem'))
            .filter(b=>!search || b.closest('.sound,.searchItem')===scope);
        const hearts = buttons.filter(b=>b.classList.contains('sc-button-like'));
        const candidates = hearts.length ? hearts : buttons.filter(b=>unlike.test(label(b)) || /^(like(?: track)?|нравится|いいね)$/i.test(label(b)));
        if (candidates.length!==1) return 'wait';
        const button=candidates[0];
        if (button.disabled || button.getAttribute('aria-disabled')==='true') return 'disabled';
        const on=button.classList.contains('sc-button-selected') || button.getAttribute('aria-pressed')==='true' || unlike.test(label(button));
        if (desired===null || on===desired) return on ? 'liked' : 'clear';
        button.click();
        return 'sent';
    }
    """;

    // A separate controller keeps playback, search and preloading independent.
    // Reuse the catalogue's environment and its normal profile when available.
    internal Library CreateLikeReader() => new(host,folder) { environment=this.environment };

    internal async Task<bool> SetLikeAsync(SongItem track, bool desired, bool signedIn, CancellationToken token)
    {
        if (!track.CanLike) throw new ArgumentException(nameof(track));
        string path=new Uri(track.Link).AbsolutePath.TrimEnd('/');
        string search="/search/sounds?q="+Uri.EscapeDataString(track.Name);
        string expected=desired ? "liked" : "clear";
        bool inSearch=false;

        async Task<string> Check(bool? change)
        {
            token.ThrowIfCancellationRequested();
            var script=$"({LikeControl})(document,location,{JsonSerializer.Serialize(path)},{JsonSerializer.Serialize(change)},{JsonSerializer.Serialize(signedIn)},{JsonSerializer.Serialize(inSearch)})";
            string result=await core!.ExecuteScriptAsync(script);
            token.ThrowIfCancellationRequested();
            return JsonSerializer.Deserialize<string>(result) ?? "wait";
        }

        async Task<string> ReadState(bool useSearch, bool verifying=false)
        {
            inSearch=useSearch;
            // Do not wait for every image and related track to finish loading.
            try { await Navigate(useSearch ? search : path,token,list:true); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { return "wait"; }
            string previous="";
            int stable=0;
            for (int i=0;i<36;i++)
            {
                await Task.Delay(220,token);
                string state=await Check(null);
                stable=state==previous ? stable+1 : 1;
                previous=state;
                // The first paint can briefly show a guest header and an empty heart.
                if (state=="login" && stable>=(signedIn ? 16 : 9)) throw new UnauthorizedAccessException();
                if (state=="disabled" && stable>=8)
                    throw new InvalidDataException("Для этого трека SoundCloud отключил лайки.");
                if (state is not ("liked" or "clear") || stable<3) continue;
                if (verifying && state!=expected) continue;
                if (state=="liked" || i>=6) return state;
            }
            if (previous=="login") throw new UnauthorizedAccessException();
            return "wait";
        }

        var initial=await ReadState(false);
        if (initial=="wait" && !string.IsNullOrWhiteSpace(track.Name))
            initial=await ReadState(true);
        if (initial==expected) return desired;
        if (initial=="wait")
            throw new InvalidDataException("Не удалось найти выбранный трек на SoundCloud.");

        // One explicit click can produce at most one action. Recheck the intended
        // state atomically with the click, including when retrying after a timeout.
        string result=await Check(desired);
        if (result==expected) return desired;
        if (result=="login") throw new UnauthorizedAccessException();
        if (result!="sent") throw new InvalidDataException("Не удалось найти выбранный трек на SoundCloud.");
        for (int i=0;i<16;i++)
        {
            await Task.Delay(200,token);
            var state=await Check(null);
            if (state=="login") throw new UnauthorizedAccessException();
            if (state==expected) break;
        }
        await Task.Delay(1200,token);
        // Never confirm from the optimistic animation. Read a fresh document.
        if (await ReadState(inSearch,true)==expected) return desired;
        // A new like may be visible in the account's collection before the
        // track page updates. Absence from the first page never proves removal.
        if (desired)
        {
            var likes=await ReadAsync("/you/likes","likes",false,token);
            if (likes.Any(song=>song.Link==track.Link)) return true;
        }
        else if (!inSearch && !string.IsNullOrWhiteSpace(track.Name) && await ReadState(true,true)==expected)
            return false;
        throw new InvalidDataException("SoundCloud не подтвердил изменение. Обнови вкладку «Лайки».");
    }
}

public partial class MainWindow
{
    readonly Dictionary<string,bool> confirmedLikes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,(SongItem Track,bool Liked,long Time)> recentLikes = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource? changingLike;
    string? pendingLink;

    IEnumerable<SongItem> Copies(string link)
    {
        if (current?.Link == link) yield return current;
        foreach (var song in rows.Concat(queue).Concat(cache.Values.SelectMany(list => list)))
            if (string.Equals(song.Link,link,StringComparison.OrdinalIgnoreCase)) yield return song;
    }

    void RefreshHearts(IEnumerable<SongItem> songs)
    {
        foreach (var item in songs)
        {
            if (!item.CanLike) continue;
            item.LikePending = item.Link == pendingLink;
            if (confirmedLikes.TryGetValue(item.Link, out bool value)) item.IsLiked = value;
        }
    }

    void ResetLikes()
    {
        LikesQuery.Clear();
        CancelPreload();
        changingLike?.Cancel();
        pendingLink=null;
        confirmedLikes.Clear();
        recentLikes.Clear();
        if (RetryLike.Tag!=null || LikeLogin.IsVisible) Banner.Visibility=Visibility.Collapsed;
        RetryLike.Tag=LikeLogin.Tag=null;
        if (current != null) current.IsLiked = false;
        foreach (var song in queue.Concat(rows)) song.IsLiked = false;
    }

    void RequestLogin(SongItem? requested=null)
    {
        Notify("Для лайков войди в свой аккаунт SoundCloud. После входа нажми на сердце ещё раз.");
        LikeLogin.Tag=requested;
        if (requested!=null)
            Message.Text=eva ? "ログイン後に「"+requested.Name+"」にいいねします" : "После входа добавлю в лайки «"+requested.Name+"».";
        LikeLogin.Visibility = Visibility.Visible;
        LikeLogin.ToolTip="Войти в SoundCloud для синхронизации лайков";
        infoTimer.Stop();
    }

    internal void ConfirmLike(SongItem item, bool value)
    {
        confirmedLikes[item.Link] = value;
        recentLikes[item.Link]=(item,value,Environment.TickCount64);
        foreach (var copy in Copies(item.Link)) copy.IsLiked = value;
        item.IsLiked = value;
        // Reflect the confirmed result immediately without another cold page load.
        const string address="/you/likes";
        if (!cache.TryGetValue(address,out var saved))
        {
            // A newly created list is partial. Show it immediately and still fetch the rest.
            saved=[];
            freshAt.Remove(address);
            prefetched.Remove(address);
        }
        var updated=saved.Where(x=>!StringComparer.OrdinalIgnoreCase.Equals(x.Link,item.Link)).ToList();
        if (value) updated.Insert(0,item);
        cache[address]=updated;
        if (handle != null) cache.Remove("/"+handle+"/likes");
        if (value) ExcludeFromWave([item]);
        if (tab == "Likes" && detail == null && Connection.Visibility != Visibility.Visible)
        {
            var refreshed = rows.Where(x=>!StringComparer.OrdinalIgnoreCase.Equals(x.Link,item.Link)).ToList();
            if (value) refreshed.Insert(0,item);
            SetRows(refreshed, keepPosition:true);
        }
    }

    // A track page may confirm before the collection's first page catches up.
    // Only reconcile actual confirmations, never a click or pending request.
    internal void MergeRecentLikes(List<SongItem> list,bool firstPage)
    {
        foreach (var (track,liked,time) in recentLikes.Values.OrderBy(x=>x.Time).ToArray())
        {
            if (Environment.TickCount64-time>90000) { recentLikes.Remove(track.Link); continue; }
            if (!liked || firstPage)
                list.RemoveAll(s=>string.Equals(s.Link,track.Link,StringComparison.OrdinalIgnoreCase));
            if (liked && firstPage) list.Insert(0,track);
        }
    }

    sealed record LikeRequest(SongItem Track, bool Desired);

    internal void OfferRetry(SongItem item, bool desired, string reason)
    {
        Notify(reason);
        RetryLike.Content=Local("Повторить");
        RetryLike.Tag=new LikeRequest(item,desired);
        RetryLike.ToolTip=item.Name;
        RetryLike.Visibility=Visibility.Visible;
        infoTimer.Stop();
    }

    async void RetryLikeClick(object sender,RoutedEventArgs e)
    {
        if (RetryLike.Tag is not LikeRequest request) return;
        // Repeat the original intent, even if playback has moved to another song.
        await ChangeLike(request.Track,request.Desired);
    }

    async void LikeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (closed || sender is not Button { DataContext:SongItem item } || !item.CanLike) return;
        if (changingLike != null) return;
        if (!signedIn && (handle != null || !Directory.Exists(Path.Combine(folder,"Site"))))
        {
            RequestLogin(item.IsLiked ? null : item);
            return;
        }
        await ChangeLike(item,!item.IsLiked);
    }

    async Task ChangeLike(SongItem item,bool desired)
    {
        if (closed || changingLike!=null || !item.CanLike) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        changingLike = cts;
        pendingLink = item.Link;
        foreach (var copy in Copies(item.Link)) copy.LikePending = true;
        // Dismiss a previous retry/login prompt without showing a progress banner.
        if (RetryLike.IsVisible || LikeLogin.IsVisible)
        {
            LikeLogin.Visibility=RetryLike.Visibility=Banner.Visibility=Visibility.Collapsed;
            LikeLogin.Tag=RetryLike.Tag=null;
            infoTimer.Stop();
        }
        try
        {
            // Same signed-in WebView profile, independent of playback and search.
            using var page = lib.CreateLikeReader();
            bool confirmed=await page.SetLikeAsync(item, desired, signedIn, cts.Token);
            if (closed || cts.IsCancellationRequested) return;
            if (confirmed!=desired) throw new InvalidDataException("SoundCloud не подтвердил изменение.");
            signedIn = true;
            ConfirmLike(item,desired);
            if (!desired) Notify("Трек убран из лайков SoundCloud.");
        }
        catch (UnauthorizedAccessException) { if (!closed && !cts.IsCancellationRequested) RequestLogin(desired ? item : null); }
        catch (Exception ex)
        {
            if (!closed && pendingLink!=null)
                OfferRetry(item,desired,ex is InvalidDataException ? ex.Message : "Не удалось подтвердить лайк. Проверь соединение и обнови «Лайки».");
        }
        finally
        {
            pendingLink = null;
            changingLike = null;
            item.LikePending = false;
            if (!closed) foreach (var copy in Copies(item.Link)) copy.LikePending = false;
        }
    }
}
