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
        long allocated = GC.GetTotalAllocatedBytes();
        var watch = Stopwatch.StartNew();
        await Task.Delay(5500);
        double kbPerSecond = (GC.GetTotalAllocatedBytes() - allocated) / 1024d / watch.Elapsed.TotalSeconds;
        var after = Snapshot();
        double scale = 100 / watch.Elapsed.TotalSeconds / Environment.ProcessorCount;
        double cpu = after.Keys.Intersect(before.Keys).Sum(k => (after[k].Cpu - before[k].Cpu).TotalSeconds) * scale;
        double hostCpu = (after[Environment.ProcessId].Cpu - before[Environment.ProcessId].Cpu).TotalSeconds * scale;
        double total = after.Values.Sum(p => p.Memory);
        double web = total - after[Environment.ProcessId].Memory;
        Console.WriteLine($"{label}: private WS {total:F1} MiB, CPU {cpu:F2}% " +
            $"(WebView2 {after.Count - 1} processes, {web:F1} MiB, CPU {cpu-hostCpu:F2}%) host allocations {kbPerSecond:F0} KiB/s");
    }

    internal static async Task Run()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "build", "bench-" + Guid.NewGuid());
        if (Environment.GetCommandLineArgs().Contains("--mono"))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder,"appearance.txt"),["Mono","#F00012","0,50,46","50,50,66"]);
        }
        var window = new MainWindow(true, folder);
        window.Show();
        Console.WriteLine($"Render tier {System.Windows.Media.RenderCapability.Tier >> 16}, {Environment.ProcessorCount} CPUs, grain {window.GrainSlider.Value}%");
        try
        {
            await Sample("Idle");
            string path = Path.GetFullPath("build/Проба 2.mp3");
            var file = new SongItem { FilePath = path, Link = path, Name = "Tone" };
            await window.PlayItem(file, true);
            if (!window.IsRunning) throw new Exception("MP3 failed");
            await Sample("MP3");
            if (Environment.GetCommandLineArgs().Contains("--local"))
            {
                window.PlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Sample("Paused");
                window.WindowState=WindowState.Minimized;
                await Sample("Minimized");
                return;
            }
            var elapsed = Stopwatch.StartNew();
            window.Query.Text = "Flickermood";
            window.SearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 160 && window.rows.Count == 0; i++) await Task.Delay(250);
            Console.WriteLine($"Search: {window.rows.Count} rows in {elapsed.Elapsed.TotalSeconds:F2}s");
            var track = window.rows.First(t => t.Link == "https://soundcloud.com/forss/flickermood");
            Snapshot();
            elapsed.Restart();
            await window.PlayItem(track, true);
            for (int i = 0; i < 120 && window.widget.Position < 1; i++) await Task.Delay(250);
            if (!window.widget.Playing || window.widget.Position < 1)
                throw new Exception($"No playback after {elapsed.Elapsed.TotalSeconds:F2}s, ready={window.widget.Loaded}, playing={window.widget.Playing}");
            Console.WriteLine($"Playback reached 1s in {elapsed.Elapsed.TotalSeconds:F2}s");
            double position = window.widget.Position;
            await Sample("SoundCloud");
            if (!window.widget.Playing || window.widget.Position <= position) throw new Exception("Stream stalled");
            await window.ShowTab("Home");
            position = window.widget.Position;
            await Sample("SoundCloud visualizers");
            if (!window.widget.Playing || window.widget.Position <= position) throw new Exception("Dashboard stream stalled");
            if (window.Spectrum.Frames<10) throw new Exception("Missing live spectrum");
            window.WindowState = WindowState.Minimized;
            position = window.widget.Position;
            await Sample("SoundCloud minimized");
            if (!window.widget.Playing || window.widget.Position <= position) throw new Exception("Minimized stream stalled");
            window.WindowState = WindowState.Normal;
            position = window.widget.Position;
            await Sample("SoundCloud restored");
            if (!window.widget.Playing || window.widget.Position <= position) throw new Exception("Restored stream stalled");
            window.SetCovered(true);
            position=window.widget.Position;
            await Sample("SoundCloud covered");
            if (window.Sampling || window.widget.Position<=position || window.GrainOffset.HasAnimatedProperties)
                throw new Exception("Covered player must keep playing without effects");
            window.SetCovered(false);
            await window.ShowTab("Files");
            await window.PlayItem(file, true);
            await Sample("Back to MP3");
            if (window.SeekBar.Value <= 0) throw new Exception("MP3 failed to resume");
        }
        finally { window.Close(); }
    }
}
