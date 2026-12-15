using System.Diagnostics;
using System.IO;
using System.Windows;

namespace NaPovtore;

public partial class MainWindow
{
    sealed class WaveSession(WaveTaste taste, Library reader)
    {
        internal readonly WaveQueue Mix = new(taste);
        internal readonly Library Reader = reader;
        internal Library? LikesReader;
        internal HashSet<string> KnownLikes = new();
        internal bool CheckingLikes, LikesUnavailable;
        internal readonly CancellationTokenSource Stop = new();
        internal Task<bool>? Filling;
        internal bool Started, Waiting, Repeating;
        internal int Failures;
    }

    WaveSession? wave;
    WaveTaste? taste, listeningTaste;
    string? tasteProfile;
    SongItem? listening;
    readonly Stopwatch listened = new();
    bool InWave => wave is { Started: true } && ReferenceEquals(queue, wave.Mix.Tracks);
    WaveTaste Taste
    {
        get
        {
            if (taste == null || handle != tasteProfile)
            {
                tasteProfile = handle;
                taste = new WaveTaste(folder, handle);
            }
            return taste;
        }
    }

    void StartListening()
    {
        if (current == null || current.FilePath != null) return;
        if (current != listening)
        {
            listening = current;
            listeningTaste = Taste;
            listened.Reset();
        }
        listened.Start();
    }

    void EndListening(bool finished = false, bool skipped = false)
    {
        if (listening == null) return;
        listened.Stop();
        double seconds = listened.Elapsed.TotalSeconds;
        int score = finished ? 2 : seconds >= 45 ? 1 : skipped && seconds < 25 ? -1 : 0;
        listeningTaste!.Remember(listening, score);
        listening = null;
        listeningTaste = null;
    }

    void StopWave()
    {
        if (wave == null) return;
        var old = wave;
        if (InWave) queue = current == null ? [] : [current];
        wave = null;
        old.Stop.Cancel();
        old.LikesReader?.Dispose();
        old.Reader.Dispose();
        old.Stop.Dispose();
    }

    void WaveRows()
    {
        if (tab == "Queue" && InWave && !closed) { ShowQueue(); return; }
        if (tab != "Wave" || wave == null || Connection.IsVisible || closed) return;
        SetRows(wave.Mix.Tracks, keepPosition:true);
        PlayAllText.Text = Local("Заново");
        PlayAll.ToolTip = Local("Начать новую волну");
        int index = current == null ? -1 : queue.IndexOf(current);
        Sub.Text = (eva ? "おすすめ   ·   残り " : "Рекомендации SoundCloud   ·   Впереди ")+Math.Max(0, queue.Count-index-1);
        if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
    }

    async Task OpenWave(bool restart, int id)
    {
        if (restart) StopWave();
        if (wave is { Started:true }) { Connection.Visibility=Visibility.Collapsed; WaveRows(); return; }
        if (wave != null) return;
        rows = [];
        BlankState("Настраиваю волну…", "Ищу новые треки по твоим прослушиваниям", "", null);
        if (handle == null && (signedIn || Directory.Exists(Path.Combine(folder, "Site"))))
        {
            using var discovery = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            browsing = discovery;
            try
            {
                var name = await lib.Discover(discovery.Token);
                if (id != request || closed) return;
                if (name != null) { handle = name; signedIn = true; SetNav(); }
            }
            catch (Exception) { /* Listening history can still provide the starting point. */ }
            finally { if (browsing == discovery) browsing = null; lib.ReleaseIdle(); }
        }
        if (id != request || closed) return;
        var session = wave = new WaveSession(Taste, new Library(Root,folder));
        var token = session.Stop.Token;
        try
        {
            if (current is {FilePath:null}) session.Mix.AddRoots([current]);
            Task filters = Task.CompletedTask;
            if (handle != null || signedIn)
            {
                var profile = handle;
                var likes = WaveLikes(session, signedIn ? "/you/likes" : "/" + profile + "/likes", token);
                if (profile != null)
                {
                    var weekly = WaveFilter(session, Links.Collection("weekly",profile), "detail", token);
                    var daily = WaveFilter(session, Links.Collection("new-for-you",profile), "detail", token);
                    filters = Task.WhenAll(weekly,daily);
                }
                await likes;
                token.ThrowIfCancellationRequested();
            }
            if (signedIn && !session.Mix.HasRoots && Taste.Recent.Count == 0)
            {
                var history = await WaveFilter(session,"/you/history","history",token);
                session.Mix.AddRoots(history);
            }
            token.ThrowIfCancellationRequested();
            if (!Taste.Recent.Any(e=>e.Rating>=0) && !session.Mix.HasRoots)
            {
                StopWave();
                if (session.LikesUnavailable)
                {
                    BlankState("Волна недоступна","Проверь подключение к SoundCloud.","Повторить",
                        () => _=ShowTab("Wave",true));
                    return;
                }
                BlankState("С чего начнём?", "Включи любимый трек через поиск или укажи профиль SoundCloud, затем нажми «Моя волна».",
                    "Найти трек", OpenCatalog);
                return;
            }
            EmptyText.Text = Local("Выбираю первый трек из рекомендаций SoundCloud");
            if (!await FillWave(session,filters))
            {
                if (session != wave) return;
                StopWave();
                BlankState("Не получилось запустить волну", "Попробуй ещё раз или включи другой трек в SoundCloud.",
                    "Повторить", () => _ = ShowTab("Wave",true));
                return;
            }
            if (wave != session || closed || id != request) return;
            EndListening();
            session.Started = true;
            queue = session.Mix.Tracks;
            await PlayItem(queue[0],false);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (wave != session || closed) return;
            StopWave();
            BlankState("Волна недоступна", "Проверь подключение к SoundCloud.", "Повторить", () => _ = ShowTab("Wave",true));
        }
    }

    async Task WaveLikes(WaveSession session, string address, CancellationToken token)
    {
        if (cache.TryGetValue(address, out var saved))
        {
            session.Mix.AddRoots(saved);
            session.KnownLikes.UnionWith(saved.Select(song=>song.Link));
            // Reuse a freshly loaded first page. Keep a reader only for the
            // subsequent exclusions, without opening another browser yet.
            if (saved.Count!=0 && IsFresh(address))
            {
                if (saved.Count>=10) session.LikesReader=new Library(Root,folder);
                return;
            }
        }
        var page = session.LikesReader = new Library(Root,folder);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            var list = await page.ReadAsync(address, "likes", false, timeout.Token);
            token.ThrowIfCancellationRequested();
            session.Mix.AddRoots(list);
            session.KnownLikes.UnionWith(list.Select(x=>x.Link));
            if (list.Count > 0 && saved == null)
            {
                if (signedIn) ApplyLikes(list,true);
                cache[address]=list;
                MarkFresh(address);
            }
            if (list.Count >= 10) return;
        }
        catch (Exception) when (!token.IsCancellationRequested) { session.LikesUnavailable = true; }
        page.Dispose();
        session.LikesReader = null;
    }

    // Load one more page as each new track starts. A long list of likes must
    // not delay playback, and fetching it must not change the main library tab.
    async Task ExtendExclusions(WaveSession session)
    {
        var page = session.LikesReader;
        if (page==null || session.CheckingLikes || handle==null) return;
        string address=page.LastRoute ?? CollectionRoute("Likes");
        session.CheckingLikes = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var next = await page.ReadAsync(address, "likes", true, timeout.Token, session.KnownLikes.Count);
            if (wave != session || closed) return;
            var extra = next.Where(x=>session.KnownLikes.Add(x.Link)).ToList();
            if (extra.Count == 0)
            {
                page.Dispose();
                session.LikesReader = null;
                return;
            }
            ExcludeFromWave(extra);
        }
        catch (Exception) { /* Already known exclusions stay in effect. */ }
        finally { session.CheckingLikes = false; page.ReleaseIdle(); }
    }

    void ExcludeFromWave(List<SongItem> items)
    {
        if (wave == null) return;
        wave.Mix.Exclude(items);
        if (!InWave || current == null) return;
        int index = queue.IndexOf(current);
        bool removed = false;
        var links = items.Select(x=>x.Link).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = queue.Count-1; i > index; i--)
            if (links.Contains(queue[i].Link)) { queue.RemoveAt(i); removed = true; }
        if (removed) WaveTrackChanged();
    }

    async Task<List<SongItem>> WaveFilter(WaveSession session, string address, string category, CancellationToken token)
    {
        // The exclusion lists are never used as a playback queue.
        if (!cache.TryGetValue(address, out var list))
        {
            // Share the station reader across filters. Only the likes page
            // needs independent scroll state while the station is loading.
            var page = session.Reader;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(32));
            try
            {
                list = await page.ReadAsync(address, category, false, timeout.Token);
                token.ThrowIfCancellationRequested();
                if (list.Count != 0 && category != "history") cache[address] = list;
            }
            catch (Exception) { return []; }
        }
        session.Mix.Exclude(list);
        return list;
    }

    async Task<bool> FillWave(WaveSession session, Task? filters = null)
    {
        var mix = session.Mix;
        var token = session.Stop.Token;
        try
        {
            // The station shares one reader with both filters. Start its
            // timeout only when the reader is available for that station.
            if (filters != null) await filters;
            token.ThrowIfCancellationRequested();
            // Pull another station before the current batch runs out. Use a
            // track's related list when a station is empty or unavailable.
            if (mix.Remaining < 19)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    string? seed = mix.NextSeed();
                    if (seed == null) break;
                    string path = new Uri(seed).AbsolutePath;
                    foreach (var (address,kind) in new[]{("/stations/track"+path,"station"),(path+"/recommended","related")})
                    {
                        token.ThrowIfCancellationRequested();
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(14));
                        try
                        {
                            var songs = await session.Reader.ReadAsync(address,kind,false,timeout.Token);
                            token.ThrowIfCancellationRequested();
                            mix.AddRecommendations(songs);
                        }
                        catch (Exception) when (!token.IsCancellationRequested) { }
                        if (mix.Remaining >= 5) break;
                    }
                    if (mix.Remaining >= 5) break;
                }
            }
            token.ThrowIfCancellationRequested();
            int added = mix.Append(8);
            if (session.Started && wave == session && added > 0) WaveRows();
            return added > 0;
        }
        catch (Exception) when (token.IsCancellationRequested) { return false; }
        finally { session.Reader.ReleaseIdle(); }
    }

    Task<bool> Refill(WaveSession session)
    {
        if (session.Filling == null || session.Filling.IsCompleted) session.Filling = FillWave(session);
        return session.Filling;
    }

    void WaveTrackChanged()
    {
        if (!InWave || current == null) return;
        WaveRows();
        if (queue.Count - queue.IndexOf(current) <= 4) _ = Refill(wave!);
    }

    async Task MoveWave(int by)
    {
        if (wave == null || current == null) return;
        var session = wave;
        int pos = queue.IndexOf(current) + by;
        while (pos >= 0 && pos < queue.Count && session.Mix.Unavailable.Contains(queue[pos].Link)) pos += by;
        if (pos < 0) { Seek(0); return; }
        if (pos >= queue.Count)
        {
            if (session.Waiting) return;
            session.Waiting = true;
            int version = turn;
            bool added = await Refill(session);
            session.Waiting = false;
            if (closed || wave != session || turn != version) return;
            if (!added || pos >= queue.Count)
            {
                Notify("Пока нет новых рекомендаций. Попробуй следующую композицию ещё раз или начни волну заново.");
                return;
            }
        }
        await PlayItem(queue[pos],false);
    }

    void WaveUnavailable()
    {
        if (!InWave || current == null || wave == null) return;
        if (!wave.Mix.Unavailable.Add(current.Link)) return;
        if (++wave.Failures >= 5)
        {
            Notify("Несколько треков подряд недоступны. Проверь подключение или нажми «Далее».");
            return;
        }
        int version = turn;
        Dispatcher.InvokeAsync(() => { if (!closed && version == turn && InWave) Move(1); });
    }
}
