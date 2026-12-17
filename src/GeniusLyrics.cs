using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace NaPovtore;

// Use the same WebView2 runtime as the library, with a temporary private profile.
// Only the text reaches WPF. No window, signed-in SoundCloud session or disk cache of lyrics.
internal static class GeniusLyrics
{
    const string Search="https://genius.com/search?q=";
    internal sealed record Card(string Artist,string Title,string Url);

    internal static bool SongUrl(string? text) =>
        text is {Length: <= 2048} && Uri.TryCreate(text,UriKind.Absolute,out var url) &&
        url.Scheme=="https" && url.Host=="genius.com" && url.IsDefaultPort && url.UserInfo.Length==0 &&
        url.Segments.Length==2 && url.Query.Length==0 && url.Fragment.Length==0 &&
        url.AbsolutePath.EndsWith("-lyrics",StringComparison.Ordinal);

    internal static string? Match(string artist,string title,IEnumerable<Card> cards)
    {
        var unique=cards.Where(c=>SongUrl(c.Url) && !string.IsNullOrWhiteSpace(c.Artist) && !string.IsNullOrWhiteSpace(c.Title))
                        .DistinctBy(c=>c.Url).Take(20).ToArray();
        if (unique.Length==0) return null;
        static string Form(string name)=>name.Normalize(NormalizationForm.FormKC);
        var index=RustCore.PickGenius(new {
            artist=Form(artist), title=Form(title),
            hits=unique.Select(c=>new {artist=Form(c.Artist),title=Form(c.Title)})
        });
        return index is int i ? unique[i].Url : null;
    }

    const string Cards="""
        (()=>{
            if(location.origin!=='https://genius.com'||location.pathname!=='/search')return null;
            const cards=[...document.querySelectorAll('a.mini_card[href$="-lyrics"]')].slice(0,20);
            if(!cards.length)return null;
            const label=(c,selector)=>(c.querySelector(selector)?.textContent||'').trim().slice(0,500);
            return cards.map(c=>({Artist:label(c,'.mini_card-subtitle'),Title:label(c,'.mini_card-title'),Url:c.href.slice(0,2049)}));
        })()
        """;

    const string Lines="""
        (()=>{
            if(location.origin!=='https://genius.com'||!location.pathname.endsWith('-lyrics')||document.readyState==='loading')return null;
            const blocks=[...document.querySelectorAll('[data-lyrics-container="true"]')];
            if(!blocks.length)return null;
            const lines=blocks.map(el=>{
                const block=el.cloneNode(true);
                block.querySelectorAll('[data-exclude-from-selection],script,style,button,[hidden],noscript').forEach(n=>n.remove());
                block.querySelectorAll('br').forEach(br=>br.replaceWith('\n'));
                return block.textContent.trim();
            }).filter(Boolean).join('\n');
            return lines.length<=150000?lines:'';
        })()
        """;

    static async Task<T?> Read<T>(CoreWebView2 view,string target,string script,CancellationToken cancel) where T:class
    {
        bool failed=false;
        void Complete(object? _,CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled && e.HttpStatusCode>=400)
                failed=true;
        }
        view.NavigationCompleted+=Complete;
        try
        {
            view.Navigate(target);
            for (int i=0;i<36 && !failed;i++)
            {
                await Task.Delay(250,cancel);
                if (failed || view.Source!=target) continue;
                var raw=await view.ExecuteScriptAsync(script).WaitAsync(cancel);
                if (raw!="null" && view.Source==target) return JsonSerializer.Deserialize<T>(raw);
            }
            return null;
        }
        finally { view.NavigationCompleted-=Complete; }
    }

    internal static async Task<SongLyrics?> Find(Window owner,Library library,string artist,string title,CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title) || artist.Length+title.Length>299) return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token=limit.Token;
        CoreWebView2Controller? controller=null;
        try
        {
            token.ThrowIfCancellationRequested();
            var env=await library.BrowserEnvironment(lyrics:true).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var options=env.CreateCoreWebView2ControllerOptions();
            options.ProfileName="Genius";
            options.IsInPrivateModeEnabled=true;
            controller=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).Handle,options);
            controller.IsVisible=false;
            token.ThrowIfCancellationRequested();
            var view=controller.CoreWebView2;
            view.IsMuted=true;
            string query=Search+Uri.EscapeDataString(artist+" "+title);
            string? song=null;
            Library.Limit(view,url=>url==query || url==song);
            // The page is used only for text. Skip covers, videos and web fonts.
            view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.Image);
            view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.Media);
            view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.Font);
            view.WebResourceRequested+=(_,args)=>args.Response=env.CreateWebResourceResponse(null,204,"No Content","");
            var results=await Read<Card[]>(view,query,Cards,token);
            if (results==null || (song=Match(artist,title,results))==null) return null;
            var text=await Read<string>(view,song,Lines,token);
            token.ThrowIfCancellationRequested();
            return SongLyrics.Parse(text,"GENIUS");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or IOException
            or WebView2RuntimeNotFoundException or DllNotFoundException or NotSupportedException or UnauthorizedAccessException or JsonException)
        { return null; }
        finally { controller?.Close(); }
    }
}
