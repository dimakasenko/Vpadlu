using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NaPovtore;

// Each profile has its own recent listening history. Only public track metadata
// and the outcome of listening are stored, never media or sign-in data.
internal sealed class WaveTaste
{
    internal sealed record Entry(string Link, string Name, string Artist, int Rating);
    readonly string file;
    internal List<Entry> Recent { get; } = [];

    internal WaveTaste(string folder, string? handle)
    {
        string id = Links.Handle(handle) is string name ? "user-" + name : "guest";
        file = Path.Combine(folder, "wave-" + id + ".json");
        try
        {
            var items = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file));
            if (items != null) Recent.AddRange(items.Where(e => e != null && IsTrack(e.Link) &&
                !string.IsNullOrWhiteSpace(e.Name) && e.Artist != null).Take(500));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal static bool IsTrack(string? link) => Links.Trusted(link) &&
        Regex.IsMatch(link!, @"^https://soundcloud\.com/[\w-]+/[^/?#]+\z");

    internal void Remember(SongItem track, int rating)
    {
        if (track.IsPlaylist || !IsTrack(track.Link)) return;
        Recent.RemoveAll(e => e.Link == track.Link);
        Recent.Insert(0, new(track.Link, track.Name, track.Artist, rating));
        if (Recent.Count > 500) Recent.RemoveRange(500, Recent.Count - 500);
        try
        {
            RustCore.SaveJson(file, Recent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal void Forget()
    {
        Recent.Clear();
        File.Delete(file);
    }
}

internal sealed class WaveQueue(WaveTaste taste)
{
    readonly HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> titles = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> queried = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> roots = [];
    readonly Dictionary<string, SongItem> pool = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<SongItem> Tracks = [];
    internal readonly HashSet<string> Unavailable = new();
    internal int Remaining => pool.Count;
    internal bool HasRoots => roots.Count > 0;

    static string Key(string artist, string title) => artist.Trim() + "\n" + title.Trim();
    internal void Exclude(IEnumerable<SongItem> songs)
    {
        foreach (var song in songs.Where(s => !s.IsPlaylist))
        {
            excluded.Add(song.Link);
            titles.Add(Key(song.Artist, song.Name));
            pool.Remove(song.Link);
        }
    }

    internal void AddRoots(IEnumerable<SongItem> songs)
    {
        foreach (var song in songs)
        {
            if (song.IsPlaylist || !WaveTaste.IsTrack(song.Link)) continue;
            Exclude([song]);
            if (roots.Count < 80 && !roots.Contains(song.Link)) roots.Add(song.Link);
        }
    }

    internal string? NextSeed()
    {
        foreach (var e in taste.Recent)
        {
            excluded.Add(e.Link);
            titles.Add(Key(e.Artist, e.Name));
        }
        // Treat URLs as opaque IDs. Do not copy URLs or profile metadata to
        // the selector or send them anywhere outside this process.
        var links = new List<string>();
        var ids = new Dictionary<string,int>(StringComparer.Ordinal);
        int Id(string link)
        {
            if (ids.TryGetValue(link,out var id)) return id;
            links.Add(link);
            ids.Add(link,id=links.Count-1);
            return id;
        }
        var history=taste.Recent.Select(e=>new[]{Id(e.Link),e.Rating}).ToArray();
        var sources=roots.Select(Id).ToArray();
        var reserve=pool.Keys.Where(link=>!excluded.Contains(link)).Select(Id).ToArray();
        int? chosen=RustCore.SelectStation(new {
            history, roots=sources, reserve,
            blocked=links.Where(link=>queried.Contains(link) || Unavailable.Contains(link)).Select(link=>ids[link]),
            seed=Random.Shared.NextInt64()
        });
        if (chosen==null) return null;
        var seed=links[chosen.Value];
        queried.Add(seed);
        excluded.Add(seed);
        pool.Remove(seed);
        return seed;
    }

    internal void AddRecommendations(IEnumerable<SongItem> songs)
    {
        // Keep some variety in reserve without letting one station dominate for hours.
        var batch = songs.Where(s => WaveTaste.IsTrack(s.Link) && !s.IsPlaylist && !s.IsLiked && !IsExcluded(s))
            .DistinctBy(s => s.Link).ToArray();
        Random.Shared.Shuffle(batch);
        foreach (var item in batch.Take(22)) pool.TryAdd(item.Link, item);
    }

    internal bool IsExcluded(SongItem song) =>
        excluded.Contains(song.Link) || titles.Contains(Key(song.Artist, song.Name));

    internal int Append(int count)
    {
        int before = Tracks.Count;
        var available = pool.Values.Where(s => !IsExcluded(s)).ToArray();
        if (count > 0 && available.Length > 0)
        {
            // Keep the original OrdinalIgnoreCase identity rules. Only send
            // integer IDs to the native selector, never profile URLs or artwork.
            var ids = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            int Id(string name)
            {
                if (!ids.TryGetValue(name, out int id)) ids.Add(name, id=ids.Count);
                return id;
            }
            var selected = RustCore.SelectWave(new {
                history = taste.Recent.Take(60).Select(e => new[] {Id(e.Artist), e.Rating}),
                previous = Tracks.TakeLast(4).Select(t => Id(t.Artist)),
                pool = available.Select(s => new[] {Id(s.Artist), Id(Key(s.Artist,s.Name))}),
                limit = count, seed = Random.Shared.NextInt64()
            });
            foreach (int i in selected)
            {
                Exclude([available[i]]);
                Tracks.Add(available[i]);
            }
        }
        foreach (var key in pool.Where(p => IsExcluded(p.Value)).Select(p => p.Key).ToArray()) pool.Remove(key);
        return Tracks.Count - before;
    }
}
