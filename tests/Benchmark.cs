using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32.SafeHandles;
using NaPovtore;

// Count the test player and its descendants, including WebViews still shutting
// down after the managed controller has already been released.
internal static class Benchmark
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public int Size, Usage, Id;
        public nint Heap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool QueryWorkingSet(nint handle, [Out] ulong[] pages, int bytes);

    static readonly HashSet<int> tree = [Environment.ProcessId];
    static readonly ulong[] pages = new ulong[250000];

    static Dictionary<int, (TimeSpan Cpu, double Memory)> Snapshot()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) throw new Win32Exception();
        var children = new List<(int Id, int Parent)>();
        do
        {
            if (entry.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
                children.Add((entry.Id, entry.Parent));
        } while (Process32NextW(snapshot, ref entry));
        while (children.Any(p => tree.Contains(p.Parent) && tree.Add(p.Id))) { }
        var results = new Dictionary<int, (TimeSpan, double)>();
        foreach (var id in tree)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                if (!QueryWorkingSet(process.Handle, pages, pages.Length * sizeof(ulong)))
                {
                    if (process.HasExited) continue;
                    throw new Win32Exception();
                }
                int count = 0;
                for (int i = 1; i <= (int)pages[0]; i++)
                    if ((pages[i] & 0x100) == 0) count++;
                results[id] = (process.TotalProcessorTime, count * (double)Environment.SystemPageSize / 1048576);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        }
        return results;
    }

    static async Task Sample(string label)
    {
        await Task.Delay(1700);
        var before = Snapshot();
        var watch = Stopwatch.StartNew();
        await Task.Delay(5500);
        var after = Snapshot();
        double cpu = after.Keys.Intersect(before.Keys).Sum(k => (after[k].Cpu - before[k].Cpu).TotalSeconds)
            * 100 / watch.Elapsed.TotalSeconds / Environment.ProcessorCount;
        Console.WriteLine($"{label}: private WS {after.Values.Sum(p => p.Memory):F1} MiB, " +
            $"WebView2 {after.Count - 1} processes, CPU {cpu:F2}%");
    }

    internal static async Task Run()
    {
        var window = new MainWindow(true, Path.Combine(AppContext.BaseDirectory, "build", "bench-" + Guid.NewGuid()));
        window.Show();
        try
        {
            await Sample("Idle");
            string path = Path.GetFullPath("build/Проба 2.mp3");
            var file = new SongItem { FilePath = path, Link = path, Name = "Tone" };
            await window.PlayItem(file, true);
            if (window.PlayButton.ToolTip?.ToString() != "Пауза (пробел)") throw new Exception("MP3 failed");
            await Sample("MP3");
            window.Query.Text = "Flickermood";
            window.SearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 160 && window.rows.Count == 0; i++) await Task.Delay(250);
            var track = window.rows.First(t => t.Link == "https://soundcloud.com/forss/flickermood");
            Snapshot();
            await window.PlayItem(track, true);
            for (int i = 0; i < 120 && window.widget.Position < 1; i++) await Task.Delay(250);
            double position = window.widget.Position;
            await Sample("SoundCloud");
            if (!window.widget.Playing || window.widget.Position <= position) throw new Exception("Stream stalled");
            window.WindowState = WindowState.Minimized;
            position = window.widget.Position;
            await Sample("SoundCloud minimized");
            if (!window.widget.Playing || window.widget.Position <= position) throw new Exception("Minimized stream stalled");
            window.WindowState = WindowState.Normal;
            await window.ShowTab("Files");
            await window.PlayItem(file, true);
            await Sample("Back to MP3");
            if (window.SeekBar.Value <= 0) throw new Exception("MP3 failed to resume");
        }
        finally { window.Close(); }
    }
}
