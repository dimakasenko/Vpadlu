using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace NaPovtore;

internal static unsafe partial class RustCore
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct WeatherReport
    {
        internal long Time;
        internal int First, Second;
    }
    [DllImport(Library)] static extern int vp_weather(byte* data, int length, long now, int forecast, out WeatherReport report);
    internal static WeatherReport? Weather(byte[] response, DateTimeOffset now, bool forecast)
    {
        fixed (byte* bytes=response)
            return vp_weather(bytes,response.Length,now.ToUnixTimeSeconds(),forecast ? 1 : 0,out var report)==1 ? report : null;
    }

    [DllImport(Library)] static extern int vp_save(char* path, int length, byte* data, int size);

    internal static void SaveText(string path, string text) => Save(path,Encoding.UTF8.GetBytes(text));
    internal static void SaveJson<T>(string path, T value) => Save(path,JsonSerializer.SerializeToUtf8Bytes(value));
    static void Save(string path, ReadOnlySpan<byte> content)
    {
        fixed (char* name=path)
        fixed (byte* bytes=content)
        {
            int error=vp_save(name,path.Length,bytes,content.Length);
            if (error!=0) throw new System.IO.IOException("Cannot save player settings",new System.ComponentModel.Win32Exception(error));
        }
    }

    [DllImport(Library)]
    static extern int vp_likes(byte* text, int length, int* ends, int count, byte* query, int size, int* output);

    internal static int Filter(ReadOnlySpan<byte> text, int[] ends, byte[] query, int[] matches)
    {
        if (matches.Length != ends.Length) throw new ArgumentException(nameof(matches));
        fixed (byte* data = text, words = query)
        fixed (int* offsets = ends, output = matches)
        {
            int count = vp_likes(data, text.Length, offsets, ends.Length, words, query.Length, output);
            if (count < 0 || count > matches.Length) throw new InvalidOperationException("Invalid likes index");
            return count;
        }
    }

    enum Request { ParseLyrics = 1, RankLyrics = 2, SelectWave = 3, Station = 4, Appearance = 5, Equalizer = 6, Page = 7, Genius = 8 }

    internal sealed record AppearanceSettings(int Theme, string Color, int[] Grain, int[] Glow);
    internal static AppearanceSettings? Appearance(string text) => text.Length==0 ? null :
        Call<AppearanceSettings>(Request.Appearance,Encoding.UTF8.GetBytes(text));
    internal static EqProfile? ReadEqualizer(string text) => text.Length==0 ? null :
        Call<EqProfile>(Request.Equalizer,Encoding.UTF8.GetBytes(text));

    [DllImport(Library, EntryPoint="vp_position")] internal static extern double VolumePosition(double percent);
    [DllImport(Library, EntryPoint="vp_percent")] internal static extern double VolumePercent(double pos);
    [DllImport(Library, EntryPoint="vp_step")] internal static extern double VolumeStep(double pos,int direction);

    internal static int? SelectStation<T>(T station) =>
        Call<int?>(Request.Station, JsonSerializer.SerializeToUtf8Bytes(station));

    internal static int[] SelectWave<T>(T batch) =>
        Call<int[]>(Request.SelectWave, JsonSerializer.SerializeToUtf8Bytes(batch))!;

    [DllImport(Library)] static extern byte* vp_request(Request op, byte* data, int length, out int written);
    [DllImport(Library)] static extern void vp_release(byte* data, int length);

    static T? Call<T>(Request op, ReadOnlySpan<byte> payload)
    {
        fixed (byte* data = payload)
        {
            byte* result = vp_request(op, data, payload.Length, out int size);
            if (result == null) throw new InvalidOperationException($"Vpadlu core failed to process {op}");
            try { return JsonSerializer.Deserialize<T>(new ReadOnlySpan<byte>(result, size)); }
            finally { vp_release(result, size); }
        }
    }

    sealed record ParsedLyrics(int Offset, LyricLine[] Lines);
    internal static SongLyrics? ParseLyrics(string text, string source)
    {
        var result = Call<ParsedLyrics>(Request.ParseLyrics, Encoding.UTF8.GetBytes(text));
        return result == null ? null : new SongLyrics(source, result.Lines, result.Offset);
    }

    internal static int? PickGenius<T>(T search) =>
        Call<int?>(Request.Genius, JsonSerializer.SerializeToUtf8Bytes(search));

    internal sealed record Ranking(int[] Order, int? Pick, bool HasTimed);
    internal static Ranking RankLyrics<T>(T search) =>
        Call<Ranking>(Request.RankLyrics, JsonSerializer.SerializeToUtf8Bytes(search))!;
}
