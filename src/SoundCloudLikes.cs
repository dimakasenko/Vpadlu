using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace NaPovtore;

internal sealed partial class Library
{
    // Restrict actions to the main track on its own page. Sidebar cards also
    // have like buttons and must never be selected by a page-wide query.
    internal const string LikeControl = """
    (doc, loc, path, desired) => {
        if (loc.origin !== 'https://soundcloud.com' || loc.pathname.replace(/\/$/,'') !== path) return 'wait';
        const canonical = doc.querySelector('link[rel="canonical"]');
        if (canonical && new URL(canonical.href).pathname.replace(/\/$/,'') !== path) return 'wait';
        if (doc.querySelector('header .loginButton, .header__login, .loginModal')) return 'login';
        const user = doc.querySelector('header .userNav, header .header__userNavUsername, header .userNav__username, header .userNav__item--user, header .userNav__avatar');
        if (!user) return 'wait';
        const buttons = doc.querySelectorAll('.listenEngagement__actions button.sc-button-like');
        if (buttons.length !== 1) return 'wait';
        const button = buttons[0];
        if (button.disabled || button.getAttribute('aria-disabled') === 'true') return 'disabled';
        const text = (button.getAttribute('aria-label') || button.title || '').trim();
        const on = button.classList.contains('sc-button-selected') ||
                   button.getAttribute('aria-pressed') === 'true' || /^unlike\b/i.test(text);
        const state = on ? 'liked' : 'clear';
        if (desired === null || on === desired) return state;
        button.click();
        return 'sent';
    }
    """;

    internal async Task SetLikeAsync(string link, bool desired, CancellationToken token)
    {
        if (!WaveTaste.IsTrack(link)) throw new ArgumentException(nameof(link));
        string path = new Uri(link).AbsolutePath;
        string expected = desired ? "liked" : "clear";
        async Task<string> Check(bool? change)
        {
            token.ThrowIfCancellationRequested();
            var script = $"({LikeControl})(document,location,{JsonSerializer.Serialize(path)},{JsonSerializer.Serialize(change)})";
            string state = JsonSerializer.Deserialize<string>(await core!.ExecuteScriptAsync(script)) ?? "wait";
            if (state == "login") throw new UnauthorizedAccessException();
            if (state == "disabled") throw new InvalidDataException("Для этого трека SoundCloud отключил лайки.");
            return state;
        }

        async Task<string> ReadState()
        {
            string previous = "";
            for (int i=0; i<36; i++)
            {
                await Task.Delay(220, token);
                string state = await Check(null);
                if (state != "wait" && state == previous) return state;
                previous = state;
            }
            throw new InvalidDataException("Не удалось проверить лайк. Проверь вход в SoundCloud и доступность трека.");
        }

        await Navigate(path,token);
        if (await ReadState() == expected) return;
        // One explicit user click can produce at most one site action. Check
        // the intended state again in the same JS task as the action.
        string result = await Check(desired);
        if (result == expected) return;
        if (result != "sent") throw new InvalidDataException("Не удалось найти выбранный трек на SoundCloud.");
        await Task.Delay(1200,token);
        // A temporary heart animation is not a confirmation. Reopen the track.
        await Navigate(path,token);
        if (await ReadState() != expected)
            throw new InvalidDataException("SoundCloud не подтвердил изменение. Обнови вкладку «Лайки».");
    }
}

public partial class MainWindow
{
    readonly Dictionary<string,bool> confirmedLikes = new(StringComparer.OrdinalIgnoreCase);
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
        changingLike?.Cancel();
        confirmedLikes.Clear();
        if (current != null) current.IsLiked = false;
        foreach (var song in queue.Concat(rows)) song.IsLiked = false;
    }

    void RequestLogin()
    {
        Notify("Для лайков войди в свой аккаунт SoundCloud. После входа нажми на сердце ещё раз.");
        LikeLogin.Visibility = Visibility.Visible;
        infoTimer.Stop();
    }

    internal void ConfirmLike(SongItem item, bool value)
    {
        confirmedLikes[item.Link] = value;
        foreach (var copy in Copies(item.Link)) copy.IsLiked = value;
        item.IsLiked = value;
        // Reload the actual collection next time, even if a cached page existed.
        cache.Remove("/you/likes");
        if (handle != null) cache.Remove("/"+handle+"/likes");
        if (value) ExcludeFromWave([item]);
        if (tab == "Likes" && detail == null && Connection.Visibility != Visibility.Visible)
        {
            var refreshed = rows.Where(x=>x.Link!=item.Link).ToList();
            if (value) refreshed.Insert(0,item);
            SetRows(refreshed, keepPosition:true);
        }
    }

    async void LikeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (closed || sender is not Button { DataContext:SongItem item } || !item.CanLike) return;
        if (changingLike != null) { Notify("Дождись ответа SoundCloud."); return; }
        if (!signedIn && (handle != null || !Directory.Exists(Path.Combine(folder,"Site"))))
        {
            RequestLogin();
            return;
        }
        bool desired = !item.IsLiked;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        changingLike = cts;
        pendingLink = item.Link;
        foreach (var copy in Copies(item.Link)) copy.LikePending = true;
        try
        {
            // Same signed-in WebView profile, independent of playback and search.
            using var page = new Library(Root,folder);
            await page.SetLikeAsync(item.Link, desired, cts.Token);
            if (closed || cts.IsCancellationRequested) return;
            signedIn = true;
            ConfirmLike(item,desired);
            Notify(desired ? "Трек добавлен в лайки SoundCloud." : "Трек убран из лайков SoundCloud.");
        }
        catch (UnauthorizedAccessException) { if (!closed) RequestLogin(); }
        catch (Exception ex)
        {
            if (!closed) Notify(ex is InvalidDataException ? ex.Message : "Не удалось подтвердить лайк. Проверь соединение и обнови «Лайки».");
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
