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
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Recent));
            File.Move(file + ".tmp", file, true);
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
        // Rotate between favourite tracks and discoveries the listener stayed for.
        // A skip never becomes the source of the next station.
        var skipped = taste.Recent.Where(e => e.Rating < 0).Select(e => e.Link).ToHashSet();
        var choices = taste.Recent.Where(e => e.Rating > 0).Select(e => e.Link).Take(15)
            .Concat(roots).Concat(taste.Recent.Where(e => e.Rating == 0).Select(e => e.Link).Take(5))
            .Distinct().Where(link => !queried.Contains(link) && !skipped.Contains(link) && !Unavailable.Contains(link)).ToList();
        if (choices.Count == 0)
        {
            // When the listener skips through every suggestion, branch out via
            // a still unplayed recommendation instead of looping the same queue.
            choices = pool.Keys.Where(link => !excluded.Contains(link) && !queried.Contains(link)).ToList();
        }
        if (choices.Count == 0) return null;
        var seed = choices[Random.Shared.Next(choices.Count)];
        var positive = taste.Recent.FirstOrDefault(e => e.Rating > 0 && choices.Contains(e.Link));
        if (positive != null && Random.Shared.Next(3) != 0) seed = positive.Link;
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
        var recent = taste.Recent.Take(60).GroupBy(e => e.Artist, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Math.Clamp(g.Sum(e => e.Rating), -3, 3), StringComparer.OrdinalIgnoreCase);
        int before = Tracks.Count;
        while (count-- > 0)
        {
            var artists = Tracks.TakeLast(4).Select(t => t.Artist).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var item = pool.Values.Where(s => !IsExcluded(s))
                .MaxBy(s => Random.Shared.NextDouble() * Math.Pow(1.7, recent.GetValueOrDefault(s.Artist))
                    * (artists.Contains(s.Artist) ? 0.025 : 1));
            if (item == null) break;
            pool.Remove(item.Link);
            Exclude([item]);
            Tracks.Add(item);
        }
        foreach (var key in pool.Where(p => IsExcluded(p.Value)).Select(p => p.Key).ToArray()) pool.Remove(key);
        return Tracks.Count - before;
    }
}
