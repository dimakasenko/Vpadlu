using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace NaPovtore;

internal record LyricWord(long At,int Offset,int Length);
internal record LyricLine(long At,string Text,LyricWord[] Words);
internal record SongLyrics(string Source,LyricLine[] Lines,int Offset=0)
{
    internal bool Timed => Lines.Length>0 && Lines[0].At>=0;
    internal bool WordTimed => Lines.Any(l=>l.Words.Length>0);
    internal string Plain => string.Join("\n",Lines.Select(l=>l.Text));

    internal int Index(long now)
    {
        if (!Timed) return -1;
        int left=0,right=Lines.Length;
        while (left<right)
        {
            int mid=(left+right)/2;
            if (Lines[mid].At<=now) left=mid+1; else right=mid;
        }
        return left-1;
    }

    internal static SongLyrics? Parse(string? input,string source) =>
        string.IsNullOrWhiteSpace(input) || input.Length > 150000 ? null : RustCore.ParseLyrics(input,source);

    internal static SongLyrics? FromYaml(string yaml)
    {
        if (yaml.Length>600000) return null;
        var stream=new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count!=1 || stream.Documents[0].RootNode is not YamlMappingNode root ||
            !root.Children.TryGetValue("lines",out var list) || list is not YamlSequenceNode rows || rows.Children.Count>2000) return null;
        static string Read(YamlMappingNode m,string key)=>m.Children.TryGetValue(key,out var n) && n is YamlScalarNode s ? s.Value??"" : "";
        static bool Start(YamlMappingNode m,out long time)=>long.TryParse(Read(m,"start_ms"),out time) && time is >=0 and <86400000;
        var lines=new List<LyricLine>();
        foreach (var row in rows.Children.OfType<YamlMappingNode>())
        {
            string text=Read(row,"text").Trim();
            if (text.Length is 0 or >2500 || !Start(row,out long at)) continue;
            var words=new List<LyricWord>();
            if (row.Children.TryGetValue("words",out var sub) && sub is YamlSequenceNode seq && seq.Children.Count<=500)
            {
                int cursor=0;
                foreach (var part in seq.Children.OfType<YamlMappingNode>())
                {
                    string value=Read(part,"text").Trim();
                    if (value.Length==0 || !Start(part,out long start)) continue;
                    int i=text.IndexOf(value,cursor,StringComparison.OrdinalIgnoreCase);
                    if (i<0 || (words.Count>0 && start<words[^1].At)) continue;
                    words.Add(new(start,i,value.Length));
                    cursor=i+value.Length;
                }
            }
            lines.Add(new(at,text,words.ToArray()));
        }
        return lines.Any(l=>l.Words.Length>0) ? new("LRCLIB",lines.OrderBy(l=>l.At).ToArray()) : null;
    }
}

internal static class LyricsCatalog
{
    static readonly HttpClient Http=new() {Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=8*1024*1024};
    static LyricsCatalog()=>Http.DefaultRequestHeaders.UserAgent.ParseAdd("Vpadlu/1.0 (WPF lyrics viewer)");
    internal record Candidate(string Artist,string Title,double Duration,SongLyrics Lyrics);
    static string Norm(string text) => Regex.Replace(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('ё','е'),@"[^\p{L}\d]+"," ").Trim();

    // Remove release announcements and credits, but keep version names (remix, live, slowed, etc.).
    static readonly Regex Trailer=new(
        @"(?:^|\s+[-–—|/]\s+|\s*[\[(【])\s*(?:(?:уже\s+)?на\s+всех\s+(?:цифровых\s+)?(?:площадках|платформах)|(?:доступно|вышел|слушай|слушать)\s+на\s+всех\s+(?:площадках|платформах)|(?:out\s+now|available)(?:\s+on\s+all\s+(?:platforms|stores))?|out\s+everywhere|official\s+(?:audio|video|music\s+video|lyrics?|visualizer)|lyrics?|премьера(?:\s+трека)?|песня\s+целиком|(?:prod(?:uced)?\.?(?:\s+by)?|прод\.?|beat\s+by|feat\.?|ft\.?|при\s+уч\.?)\s+[^\]\)】]{1,100})\s*[.!🔥️\s]*[\])】]?\s*$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    static string Clean(string value)
    {
        string clean=Regex.Replace(value.Normalize(NormalizationForm.FormKC),@"\s+"," ").Trim();
        if (clean.Length>500) return clean[..500];
        for (int i=0;i<5;i++)
        {
            string stripped=Trailer.Replace(clean,"").Trim();
            if (stripped==clean || stripped.Length==0) break;
            clean=stripped;
        }
        var tail=Regex.Match(clean,@"(?i)\s+(?:prod(?:uced)?\.?(?:\s+by)?|прод\.?|beat by)\s+.+$");
        return tail.Success ? clean[..tail.Index].Trim() : clean;
    }
    internal static (string Artist,string Title) Query(SongItem song,string widgetTitle="",string widgetArtist="")
    {
        string title=Clean(song.FilePath==null && widgetTitle.Length>0 ? widgetTitle : song.Name);
        string artist=song.FilePath!=null ? "" : (widgetArtist.Length>0 ? widgetArtist : song.Artist).Trim().TrimStart('@');
        var split=Regex.Split(title,@"\s+[-–—]\s+");
        if (split.Length>1 && split[0].Length>0)
        {
            artist=split[0];
            title=string.Join(" - ",split.Skip(1));
        }
        artist=Regex.Replace(artist.Normalize(NormalizationForm.FormKC),@"(?i)\s+(?:#\S+|official|music\s+official)$","").Trim();
        return (artist,Clean(title));
    }

    static bool TitleMatches(string track,string artist,string wanted)
    {
        string name=Norm(Clean(track));
        return wanted.Length>0 && (name==wanted || name==Norm(artist)+" "+wanted);
    }

    static RustCore.Ranking Rank(IReadOnlyList<Candidate> hits,string artist,string title,double duration) =>
        hits.Count == 0 ? new([],null,false) : RustCore.RankLyrics(new {
            artist=Norm(artist), title=Norm(title), duration,
            hits=hits.Select(c=>new { artist=Norm(c.Artist), title=Norm(Clean(c.Title)),
                                      duration=c.Duration, timed=c.Lyrics.Timed })
        });

    internal static Candidate? Pick(IReadOnlyList<Candidate> hits,string artist,string title,double duration) =>
        Rank(hits,artist,title,duration).Pick is int i ? hits[i] : null;

    static async Task ReadLrc(string query,List<Candidate> found,CancellationToken cancel,
        string title,double duration,bool automatic)
    {
        var bytes=await Http.GetByteArrayAsync("https://lrclib.net/api/search?"+query,cancel).ConfigureAwait(false);
        using var doc=JsonDocument.Parse(bytes);
        string wanted=Norm(title);
        foreach(var entry in doc.RootElement.EnumerateArray().Take(20))
        {
            cancel.ThrowIfCancellationRequested();
            string Field(string key)=>entry.TryGetProperty(key,out var p) && p.ValueKind==JsonValueKind.String ? p.GetString()??"" : "";
            double seconds=entry.TryGetProperty("duration",out var d) && d.ValueKind==JsonValueKind.Number ? d.GetDouble() : 0;
            string artist=Field("artistName"),track=Field("trackName");
            // Auto-pick never accepts a different title or a large duration gap.
            // Reject those before materializing any of the (often large) lyrics.
            if (automatic && ((duration>0 && seconds>0 && Math.Abs(seconds-duration)>Math.Max(4,duration*.025)) || !TitleMatches(track,artist,wanted))) continue;
            // The player displays whole lines. Only parse the YAML word graph
            // if line timestamps are missing or a caller requests word data.
            SongLyrics? lyrics=automatic ? SongLyrics.Parse(Field("syncedLyrics"),"LRCLIB") : null;
            if (lyrics?.Timed!=true && entry.TryGetProperty("hasWordSync",out var word) && word.ValueKind==JsonValueKind.True)
            {
                try { lyrics=SongLyrics.FromYaml(Field("lyricsfile")) ?? lyrics; }
                catch(YamlDotNet.Core.YamlException) { }
            }
            if (!automatic) lyrics??=SongLyrics.Parse(Field("syncedLyrics"),"LRCLIB");
            lyrics??=SongLyrics.Parse(Field("plainLyrics"),"LRCLIB");
            if (lyrics==null) continue;
            found.Add(new(artist,track,seconds,lyrics));
        }
    }

    internal static async Task<List<Candidate>> Search(string artist,string title,double duration,CancellationToken cancel,bool automatic=false)
    {
        if (string.IsNullOrWhiteSpace(title)) return [];
        var query=(artist+" "+title).Trim();
        if (query.Length>300) return [];
        var found=new List<Candidate>();
        // Each page only appends candidates. Reuse its native ranking until
        // another page or provider actually adds a result.
        RustCore.Ranking? ranking=null;
        RustCore.Ranking Results()
        {
            if (ranking == null || ranking.Order.Length != found.Count)
                ranking = Rank(found,artist,title,duration);
            return ranking;
        }
        Exception? error=null;
        try
        {
            await ReadLrc("q="+Uri.EscapeDataString(query),found,cancel,title,duration,automatic);
            if (automatic && artist.Length>0 && !Results().HasTimed)
                await ReadLrc("track_name="+Uri.EscapeDataString(title),found,cancel,title,duration,automatic);
        }
        catch(Exception ex) when(!cancel.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
        { error=ex; }

        if (!automatic && Results().Pick==null)
        {
            try
            {
                if (await Ovh(artist,title,cancel) is {} text) found.Add(new(artist,title,0,text));
            }
            catch(Exception ex) when(!cancel.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException) { error??=ex; }
        }
        cancel.ThrowIfCancellationRequested();
        if (error!=null && found.Count==0) throw new HttpRequestException("Lyrics service unavailable",error);
        var sorted=Results().Order.Select(i=>found[i]);
        return automatic ? sorted.ToList() : sorted.DistinctBy(c=>(Norm(c.Artist),Norm(c.Title),c.Duration,c.Lyrics.Plain)).ToList();
    }

    internal static async Task<SongLyrics?> Ovh(string artist,string title,CancellationToken cancel)
    {
        if (artist.Length==0 || artist==".." || title==".." || artist.Length+title.Length>299) return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var bytes=await Http.GetByteArrayAsync("https://api.lyrics.ovh/v1/"+Uri.EscapeDataString(artist)+"/"+Uri.EscapeDataString(title),limit.Token).ConfigureAwait(false);
            using var doc=JsonDocument.Parse(bytes);
            if (doc.RootElement.TryGetProperty("lyrics",out var raw) && raw.ValueKind==JsonValueKind.String)
                return SongLyrics.Parse(raw.GetString(),"LYRICS.OVH");
        }
        catch(HttpRequestException ex) when (ex.StatusCode==HttpStatusCode.NotFound) { }
        return null;
    }
}
