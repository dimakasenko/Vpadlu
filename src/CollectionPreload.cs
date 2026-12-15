using System.Windows;

namespace NaPovtore;

public partial class MainWindow
{
    // One foreground-aware reader, shared with the library. Results never leave
    // this profile's in-memory cache. A change of profile cancels every step.
    readonly Dictionary<string,long> freshAt = new();
    readonly HashSet<string> prefetched = new();
    CancellationTokenSource? preload;
    Task preloadStep = Task.CompletedTask;
    string? preloading;
    static bool IsPreloadedTab(string key,string? path) => path==null && key is "Likes" or "Weekly" or "Daily";
    bool IsFresh(string route) => freshAt.TryGetValue(route,out long time) && Environment.TickCount64-time < 120000;
    void MarkFresh(string route) => freshAt[route] = Environment.TickCount64;

    void InterruptPreload()
    {
        preload?.Cancel();
        preload=null;
        preloading=null;
    }
    void CancelPreload()
    {
        InterruptPreload();
        freshAt.Clear();
        prefetched.Clear();
    }

    async Task PrioritizeCollection(string key,CancellationToken token)
    {
        if (preload == null) return;
        // Reuse a matching request (including account discovery), never queue
        // a foreground click behind an unrelated background page.
        if (preloading == key || preloading == "Account")
            await preloadStep.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (preloading!=key) InterruptPreload();
    }

    internal void StartPreload(string? skip=null)
    {
        if (closed || preload!=null) return;
        preload = new CancellationTokenSource();
        _ = PreloadCollections(preload,skip);
    }

    async Task PreloadCollections(CancellationTokenSource job,string? skip)
    {
        var token=job.Token;
        try
        {
            await Task.Delay(750,token);
            foreach (string key in new[]{"Account","Likes","Daily","Weekly"})
            {
                if (closed || token.IsCancellationRequested || WindowState==WindowState.Minimized) return;
                if (key==skip || key=="Account" && handle!=null) continue;
                if (key!="Account" && handle==null) return;
                if (key!="Account" && IsFresh(CollectionRoute(key)) && cache.TryGetValue(CollectionRoute(key),out _)) continue;
                preloading=key;
                preloadStep=PreloadOne(key,token);
                await preloadStep;
                token.ThrowIfCancellationRequested();
                preloading=null;
                await Task.Delay(120,token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (job==preload)
            {
                preload=null;
                preloading=null;
                lib.ReleaseIdle();
            }
            job.Dispose();
        }
    }

    string CollectionRoute(string key) => key switch
    {
        "Weekly" => Links.Collection("weekly",handle!),
        "Daily" => Links.Collection("new-for-you",handle!),
        "Likes" => signedIn ? "/you/likes" : "/"+handle+"/likes",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    async Task PreloadOne(string key,CancellationToken token)
    {
        using var step=CancellationTokenSource.CreateLinkedTokenSource(token);
        step.CancelAfter(TimeSpan.FromSeconds(24));
        try
        {
            if (key=="Account")
            {
                var name=await lib.Discover(step.Token);
                step.Token.ThrowIfCancellationRequested();
                if (name!=null && handle==null) { handle=name; signedIn=true; }
                return;
            }
            var address=CollectionRoute(key);
            var songs=await lib.ReadAsync(address,key=="Likes"?"likes":"detail",false,step.Token);
            step.Token.ThrowIfCancellationRequested();
            if (closed || songs.Count==0 || address!=CollectionRoute(key)) return;
            if (signedIn && key=="Likes") ApplyLikes(songs,true);
            cache[address]=songs;
            MarkFresh(address);
            prefetched.Add(address);
            ExcludeFromWave(songs);
        }
        catch (Exception ex)
        {
            // Foreground loading can retry with the usual error UI.
            System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
        }
    }

    void ApplyLikes(List<SongItem> songs,bool firstPage)
    {
        MergeRecentLikes(songs,firstPage);
        var links=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in songs.Where(x=>x.CanLike))
        {
            song.IsLiked=true;
            confirmedLikes[song.Link]=true;
            links.Add(song.Link);
        }
        // Scan existing rows once instead of traversing the entire library per like.
        if (current!=null && links.Contains(current.Link)) current.IsLiked=true;
        foreach (var copy in queue.Concat(rows).Concat(cache.Values.SelectMany(x=>x)))
            if (links.Contains(copy.Link)) copy.IsLiked=true;
    }
}
