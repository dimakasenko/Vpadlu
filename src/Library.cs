using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NaPovtore;

internal static class Links
{
    internal const string Origin = "https://soundcloud.com";
    internal static bool Trusted(string? text)
    {
        if(!Uri.TryCreate(text,UriKind.Absolute,out var url) || url.Scheme!="https" ||
            !url.IsDefaultPort || url.UserInfo.Length!=0) return false;
        return url.Host=="soundcloud.com" || url.Host.EndsWith(".soundcloud.com",StringComparison.OrdinalIgnoreCase);
    }
    internal static string? Handle(string? input)
    {
        if(string.IsNullOrWhiteSpace(input)) return null;
        string v=input.Trim().TrimEnd('/');
        if(v.StartsWith('@')) v=v[1..];
        if(v.Contains('/'))
        {
            if(!v.Contains("://")) v="https://"+v;
            if(!Trusted(v)) return null;
            var url=new Uri(v);
            if(url.Host is not ("soundcloud.com" or "www.soundcloud.com" or "m.soundcloud.com")) return null;
            v=Uri.UnescapeDataString(url.AbsolutePath).Trim('/');
            v=Regex.Replace(v,@"^discover/sets/(weekly|new-for-you)::","");
            v=Regex.Replace(v,@"/(likes|sets|tracks)$","");
        }
        v=v.ToLowerInvariant();
        if(v is "you" or "discover" or "search" or "signin" or "stream" or "settings" or "register" or "upload") return null;
        return Regex.IsMatch(v,@"^[a-z0-9][a-z0-9_-]{0,99}\z") ? v : null;
    }
    internal static string Collection(string type,string handle)
    {
        if(type is not ("weekly" or "new-for-you") || Handle(handle)!=handle) throw new FormatException();
        return "/discover/sets/"+type+"%3A%3A"+handle;
    }
}


public sealed class SongItem : INotifyPropertyChanged
{
    public string Name { get; set; }="";
    public string Artist { get; set; }="";
    public string Link { get; set; }="";
    public string Artwork { get; set; }="";
    public bool IsPlaylist { get; set; }
    bool liked, pending, playing;
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool CanLike => FilePath == null && !IsPlaylist && WaveTaste.IsTrack(Link);
    public bool IsPlaying
    {
        get => playing;
        set { if (playing == value) return; playing = value; PropertyChanged?.Invoke(this,new(nameof(IsPlaying))); }
    }
    public bool IsLiked
    {
        get => liked;
        set { if (liked == value) return; liked = value; PropertyChanged?.Invoke(this,new(nameof(IsLiked))); }
    }
    public bool LikePending
    {
        get => pending;
        set { if (pending == value) return; pending = value; PropertyChanged?.Invoke(this,new(nameof(LikePending))); }
    }
    public string? FilePath { get; set; }
    public int Index { get; set; }
    public string TypeLabel=>IsPlaylist?"Плейлист":FilePath!=null?Path.GetExtension(FilePath).Trim('.').ToUpperInvariant():"";
    public string Origin=>FilePath!=null?TypeLabel:"SoundCloud";
    public override string ToString()=>Name;
}

internal sealed partial class Library : IDisposable
{
    readonly Grid host;
    readonly string folder;
    CoreWebView2Controller? page;
    CoreWebView2? core;
    Task<CoreWebView2Environment>? environment;
    readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromSeconds(5) };
    bool closed;
    internal bool IsLoggedIn {get;private set;}
    internal string? Account {get;private set;}
    internal string? LastRoute {get; private set;}
    public Library(Grid host,string folder)
    {
        this.host=host;
        this.folder=folder;
        idle.Tick += (_, _) => ReleaseIdle();
    }
    internal Task<CoreWebView2Environment> BrowserEnvironment()
    {
        if(environment==null || environment.IsFaulted)
            environment=CoreWebView2Environment.CreateAsync(userDataFolder:Path.Combine(folder,"Site"),
                options:new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        return environment;
    }
    // Start the runtime while the user types. No page or request until Enter.
    internal async Task PrepareSearch()
    {
        if (closed || environment != null && !environment.IsFaulted) return;
        try
        {
            var warmup = BrowserEnvironment();
            await warmup;
            if (!closed && environment == warmup && mutex.CurrentCount != 0) idle.Start();
        }
        catch (Exception) { /* Navigation retries with the normal error UI. */ }
    }
    internal static void Limit(CoreWebView2 view)
    {
        view.Settings.IsPasswordAutosaveEnabled=false;
        view.Settings.IsGeneralAutofillEnabled=false;
        view.Settings.AreHostObjectsAllowed=false;
        view.Settings.IsWebMessageEnabled=false;
        view.Settings.IsStatusBarEnabled=false;
        view.DownloadStarting+=(_,args)=>args.Cancel=true;
        view.PermissionRequested+=(_,args)=>args.State=CoreWebView2PermissionState.Deny;
        view.LaunchingExternalUriScheme+=(_,args)=>args.Cancel=true;
        view.NavigationStarting+=(_,args)=>{if(!Links.Trusted(args.Uri)) args.Cancel=true;};
        view.NewWindowRequested+=(_,args)=>args.Handled=true;
    }
    readonly SemaphoreSlim mutex=new(1,1);
    void FinishRead()
    {
        mutex.Release();
        if (closed) return;
        if (page != null) page.IsVisible = false;
        idle.Stop();
        idle.Start();
    }

    // Keep an active page for rapid paging. The list, route and sign-in
    // survive closing its controller. Never interrupt a read in progress.
    internal void ReleaseIdle()
    {
        idle.Stop();
        if (mutex.CurrentCount != 0) ClosePage();
    }

    void ClosePage()
    {
        var old = page;
        page = null;
        core = null;
        environment = null;
        old?.Close();
    }

    async Task Navigate(string route,CancellationToken cancel, bool list = false)
    {
        string target=Links.Origin+route;
        if(!route.StartsWith('/')||!Links.Trusted(target)) throw new FormatException();
        if(core==null)
        {
            var env=await BrowserEnvironment();
            cancel.ThrowIfCancellationRequested();
            if(closed) throw new OperationCanceledException();
            var created=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(Window.GetWindow(host)!).Handle);
            if(closed || cancel.IsCancellationRequested) { created.Close(); throw new OperationCanceledException(); }
            page=created;
            page.Bounds=new System.Drawing.Rectangle(-1450,-2800,1240,2500);
            core=page.CoreWebView2;
            core.IsMuted=true;
            Limit(core);
        }
        cancel.ThrowIfCancellationRequested();
        page!.IsVisible=true;
        LastRoute=null;
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigation=null;
        void Start(object? _,CoreWebView2NavigationStartingEventArgs a)
        {
            if (!a.IsRedirected) navigation=a.NavigationId;
        }
        void DocumentReady(object? _,CoreWebView2DOMContentLoadedEventArgs a)
        {
            // Lists can be ready long before cover art and other page resources.
            if (navigation==a.NavigationId) ready.TrySetResult();
        }
        void Complete(object? _,CoreWebView2NavigationCompletedEventArgs a)
        {
            if(navigation!=a.NavigationId || a.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled) return;
            if(a.HttpStatusCode==404) ready.TrySetException(new InvalidDataException("SoundCloud не нашёл эту страницу. Проверь адрес профиля или выбери другую подборку."));
            else if(a.IsSuccess || a.HttpStatusCode==401) ready.TrySetResult();
            else ready.TrySetException(new IOException("SoundCloud не отвечает. Проверь подключение и повтори попытку."));
        }
        var view = core;
        view.NavigationStarting+=Start;
        if (list) view.DOMContentLoaded+=DocumentReady;
        view.NavigationCompleted+=Complete;
        try
        {
            core.Navigate(target);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(24),cancel);
            LastRoute=route;
        }
        finally
        {
            if (core == view)
            {
                view.NavigationStarting-=Start;
                if (list) view.DOMContentLoaded-=DocumentReady;
                view.NavigationCompleted-=Complete;
            }
        }
    }
    // Only read the public links of the active collection. Never access form fields, tokens or local storage.
    internal async Task<string?> Discover(CancellationToken token)
    {
        await mutex.WaitAsync(token);
        try
        {
            await Navigate("/discover",token);
            IsLoggedIn=false;
            Account=null;
            for(int i=0;i<16;i++)
            {
                token.ThrowIfCancellationRequested();
                var result=await core!.ExecuteScriptAsync("""
                (()=>{
                    if(location.origin!=='https://soundcloud.com'||location.pathname!='/discover')return '';
                    if (document.querySelector('header .loginButton, .header__login')) return '!';
                    let h=document.querySelector('a.header__userNavUsername, a.userNav__username, .userNav__item--user a[href^="/"], .header__userNav a[href^="/"]');
                    if(h&&/^\/[\w-]+\/?$/.test(h.pathname))return h.pathname.slice(1).replace(/\/$/,'');
                    for(let a of document.querySelectorAll('a[href*="/discover/sets/"]')){
                        let m=decodeURIComponent(a.pathname).match(/\/(?:weekly|new-for-you)::([\w-]+)$/);
                        if(m)return m[1];
                    }
                    return '';
                })()
                """);
                var nick=JsonSerializer.Deserialize<string>(result);
                if(nick=="!" && i>2) break;
                if(Links.Handle(nick) is string who)
                {
                    Account=who;IsLoggedIn=true;return who;
                }
                await Task.Delay(280,token);
            }
            return null;
        }
        finally { FinishRead(); }
    }

    const string ScrollDown = """
        if(location.origin==='https://soundcloud.com'&&!location.pathname.includes('/signin'))
          window.scrollTo(0,document.documentElement.scrollHeight);
        """;

    internal async Task<List<SongItem>> ReadAsync(string route,string mode,bool more,CancellationToken token, int knownCount = 0)
    {
        await mutex.WaitAsync(token);
        try
        {
            if(!more || core == null || LastRoute!=route)
            {
                try { await Navigate(route,token,list:true); }
                catch (IOException) when (!token.IsCancellationRequested)
                {
                    await Task.Delay(500,token);
                    await Navigate(route,token,list:true);
                }
            }
            else
            {
                page!.IsVisible=true;
                await core.ExecuteScriptAsync(ScrollDown);
            }
            var list=new List<SongItem>();
            string? snapshot=null;
            int last=-1,steady=0;
            var js=ReadList.Replace("EXPECTED",JsonSerializer.Serialize(Uri.UnescapeDataString(route.Split('?')[0])))
                .Replace("MODE",JsonSerializer.Serialize(mode));
            int limit = mode=="detail" ? 34 : 24;
            for(int step=0;step<limit;step++)
            {
                if (step!=0 || more) await Task.Delay(steady==0 ? 240 : 180,token);
                if(core!.Source.StartsWith(Links.Origin+"/signin")) throw new UnauthorizedAccessException();
                string raw=await core.ExecuteScriptAsync(js);
                token.ThrowIfCancellationRequested();
                if (raw=="false") break;
                if (raw=="null")
                {
                    // Still loading on a slow connection. Keep the normal read
                    // budget after load, bounded even if a resource never ends.
                    limit=Math.Min(100,limit+1);
                    continue;
                }
                // A stable list is sampled multiple times before a read completes.
                // Parse/validate the page only when the actual metadata changes.
                if (raw!=snapshot)
                {
                    snapshot=raw;
                    var items=JsonSerializer.Deserialize<List<SongItem>>(raw)??new();
                    var seen=new HashSet<string>();
                    items.RemoveAll(item=>!Links.Trusted(item.Link) || string.IsNullOrWhiteSpace(item.Name) || !seen.Add(item.Link));
                    list=items;
                }
                // A cold page starts at the top. Scroll through previously
                // loaded rows before deciding that there is no next page.
                if (more && list.Count > 0 && list.Count <= knownCount && list.Count > last)
                {
                    await core.ExecuteScriptAsync(ScrollDown);
                    limit = Math.Max(limit, Math.Min(120, step + 16));
                }
                if(list.Count>0 && list.Count==last) steady++; else steady=0;
                if(steady>=(more?8:mode=="search"?2:4)&& (list.Any(v=>v.Artwork.Length>0) || steady>9))break;
                last=list.Count;
            }
            foreach(var item in list)
            {
                if(!Uri.TryCreate(item.Artwork,UriKind.Absolute,out var art)||art.Scheme!="https"||!art.Host.EndsWith(".sndcdn.com",StringComparison.OrdinalIgnoreCase)) item.Artwork="";
            }
            return list;
        }
        finally { FinishRead(); }
    }

    const string ReadList="""
    (()=>{
        const mode=MODE, details=mode==='detail'||mode==='station', sets=mode==='sets';
        if(location.origin!=='https://soundcloud.com')return [];
        const actual=decodeURIComponent(location.pathname).replace(/\/$/,''), expected=EXPECTED;
        // SoundCloud resolves a public station link to a numbered system playlist.
        if(actual!==expected && !(mode==='station' && /^\/discover\/sets\/track-stations:\d+$/.test(actual)))return [];
        const words=node=>node?.textContent?.trim().replace(/\s+/g,' ')||'';
        const rows=[];
        const selector=details?'a.trackItem__trackTitle':sets?
          'a.soundTitle__title, .soundBadge a[href*="/sets/"], .libraryItem a[href*="/sets/"], .collection a[href*="/sets/"], .playlists a[href*="/sets/"], .l-collection a[href*="/sets/"]':
          'a.soundTitle__title, a.soundBadge__titleLink, a.soundBadge__title, .collection a.sc-link-primary[href], .l-collection a.sc-link-primary[href]';
        for(const a of document.querySelectorAll(selector)){
            if(a.origin!==location.origin || a.closest('aside,.sidebar,.l-sidebar,.playControls,header,footer'))continue;
            let path=a.pathname.replace(/\/$/,'');
            if(!/^\/[\w-]+\/(?:sets\/)?[^/]+$/.test(path) || /^\/(?:discover|you|search|pages|settings)\//.test(path))continue;
            const album=path.includes('/sets/');
            if(sets&&!album)continue;
            const row=a.closest(details?'.trackItem':'.sound,.soundBadge,.libraryItem,.collectionItem,.searchItem,.playableTile,.userPlaylists__item')||a.closest('li')||a.parentElement;
            const label=words(a)||a.getAttribute('title')||words(row.querySelector('a[title]'));
            if(!label||label==='Play'||label==='Pause')continue;
            const creator=row.querySelector('.trackItem__username,.soundTitle__username,.soundBadge__username a,.soundBadge__username,.playableTile__usernameHeading,a.sc-link-secondary');
            const img=row.querySelector('span[style*="sndcdn.com"]');
            const art=img?.style.backgroundImage?.match(/https:\/\/[^"') ]+/)?.[0]||row.querySelector('img')?.src||'';
            const liked=!!row.querySelector('.sc-button-like.sc-button-selected,.sc-button-like[aria-pressed="true"],.sc-button-like[aria-label="Unlike" i]');
            rows.push({Name:label,Artist:words(creator)||path.split('/')[1],Link:a.origin+path,Artwork:art,IsPlaylist:album,IsLiked:liked});
        }
        if(!rows.length&&location.pathname.startsWith('/you/')){
            for(const a of document.querySelectorAll('main a[href],.l-collection a[href],.l-main a[href],.l-content a[href],.collection a[href]')){
                const path=a.pathname,album=path.includes('/sets/');
                if(a.origin!==location.origin||a.closest('header,footer,.sidebar,.playControls')||!/^\/[\w-]+\/(?:sets\/)?[^/]+$/.test(path)||/^\/(?:you|pages|discover|settings|search)\//.test(path)||sets&&!album)continue;
                const text=words(a)||a.title;if(text && text.length<250) rows.push({Name:text,Artist:path.split('/')[1],Link:a.origin+path,Artwork:'',IsPlaylist:album});
            }
        }
        if (!rows.length && details && document.title.startsWith("Something went wrong") &&
            /we can[’']t find that playlist/i.test(document.body.innerText)) return false;
        return !rows.length && document.readyState!=='complete' ? null : rows;
    })()
    """;

    internal async Task ForgetAsync()
    {
        var env=await BrowserEnvironment();
        var temp=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(Window.GetWindow(host)!).Handle);
        temp.IsVisible=false;
        try {
            page?.Close();page=null;core=null;
            await temp.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            IsLoggedIn=false;Account=null;LastRoute=null;
        }
        finally{temp.Close();ReleaseIdle();}
    }
    public void Dispose()
    {
        closed=true;
        idle.Stop();
        ClosePage();
    }
}
