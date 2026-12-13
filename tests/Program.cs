using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using NaPovtore;
using NAudio.Wave;
static class Program
{
    [STAThread] static int Main()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{try{await Test();app.Shutdown(0);}catch(Exception ex){Console.WriteLine(ex);app.Shutdown(1);}};
        return app.Run();
    }
    static void Check(bool good,string msg){if(!good)throw new Exception(msg); Console.WriteLine("OK "+msg);}
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Capture(MainWindow w,string file)
    {
        w.UpdateLayout();
        var root=w.Root;
        var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Create("build/studioQA/"+file+".png");enc.Save(output);
    }
    static void PrepareSamples()
    {
        Directory.CreateDirectory("build/studioQA");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tone.mp3"), "build/Проба 2.mp3", true);
        using var wav = new WaveFileWriter("build/Проба 1.wav", new WaveFormat(44100, 16, 2));
        for (int i = 0; i < 70560; i++)
        {
            float sample = 0.02f * MathF.Sin(2 * MathF.PI * 440 * i / 44100);
            wav.WriteSample(sample);
            wav.WriteSample(sample);
        }
        using var silent = new WaveFileWriter("build/Тишина.wav", new WaveFormat(48000, 16, 1));
        silent.Write(new byte[144000], 0, 144000);
    }

    static async Task Test()
    {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        PrepareSamples();
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--bench")) { await Benchmark.Run(); return; }
        if (args.Contains("--look")) { await CheckAppearance(); return; }
        if (args.Contains("--preview")) { await Preview(); return; }
        if (args.Contains("--paging")) { await CheckPaging(); return; }
        if (args.Contains("--catalog")) { await CheckSearchAndCloudVolume(); return; }
        if (args.Contains("--wave")) { await CheckWave(); return; }
        await CheckGlobalKeys();
        if (args.Contains("--keys")) return;
        await CheckQuietVolume();
        await CheckSavedFiles();
        await CheckSearchAndCloudVolume();
        var limiterFile = Path.GetFullPath("build/studioQA/gain-test.wav");
        using (var file = new WaveFileWriter(limiterFile, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            file.WriteSamples(new float[] { 0.2f, -0.1f, 0.95f, -0.475f }, 0, 4);
        using (var sample = new LoopSource(limiterFile) { Gain = 2, Repeat = false })
        {
            var frames = new float[4];
            Check(sample.Read(frames) == 4 && Math.Abs(frames[0] - 0.4f) < 0.00001f, "Quiet samples receive 200% gain");
            Check(frames[2] > 0.9f && frames[2] < 0.98f && Math.Abs(frames[3] + frames[2] / 2) < 0.00001f,
                "Limiter avoids clipping and preserves channel balance");
            sample.Gain = 3;
            sample.Seek(0);
            Check(sample.Read(frames) == 4 && Math.Abs(frames[0] - 0.6f) < 0.00001f &&
                frames[2] > 0.9f && frames[2] < 0.98f && Math.Abs(frames[3] + frames[2] / 2) < 0.00001f,
                "WAV boost reaches 300% while limiting loud peaks");
            sample.Gain = 1;
            sample.Seek(0);
            Check(sample.Read(frames) == 4 && frames.SequenceEqual(new float[] { 0.2f, -0.1f, 0.95f, -0.475f }), "100% gain preserves samples");
        }
        var w=new MainWindow(true);w.Show();await Task.Delay(250);
        await w.ShowTab("Files");Capture(w,"files");
        w.Account.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Task.Delay(100);Capture(w,"profile");
        var wav=Path.GetFullPath("build/Проба 1.wav");
        var mp3=Path.GetFullPath("build/Проба 2.mp3");
        foreach(var path in new[]{wav,mp3})
        {
            using (var clip = new LoopSource(path) { Gain = 3, Repeat = false })
            {
                var boosted = new float[Math.Min(clip.Samples, 48000)];
                int count = clip.Read(boosted);
                clip.Gain = 1;
                clip.Seek(0);
                var dry = new float[count];
                Check(clip.Read(dry) == count && boosted.All(x => Math.Abs(x) <= 0.98f) &&
                    boosted.Zip(dry).Any(p => Math.Abs(p.Second) > 0.00001f && Math.Abs(p.First / p.Second - 3) < 0.001f),
                    $"300% gain on real {Path.GetExtension(path)} samples");
            }
            await w.PlayItem(new(){Link=path,Name="Проба",FilePath=path},false);
            await Task.Delay(650);Check(w.SeekBar.Value>0 && w.Next.IsEnabled,"local "+Path.GetExtension(path));Click(w.PlayButton);
        }
        w.Profile.Text="forss";
        Click(w.ProfileGo);
        for(int i=0;i<100&&w.rows.Count==0;i++)await Task.Delay(200);
        Console.WriteLine("profile "+w.tab+" "+w.rows.Count);
        Check(w.rows.Count>0,"Liked list");
        await Task.Delay(350);
        Capture(w,"liked");
        var first=w.rows.FirstOrDefault(x=>x.IsPlaylist);
        if(first!=null)
        {
            await w.ShowTab("Likes",false,new Uri(first.Link).AbsolutePath,first.Name);
            Check(w.rows.Count>0,"playlist "+w.rows.Count);
            Capture(w,"list");
        }
        await w.PlayItem(new(){Link=wav,Name="Проба",FilePath=wav},false);
        await w.ShowTab("Files");
        w.Account.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        w.Profile.Text=Environment.GetEnvironmentVariable("VPADLU_WEEKLY_PROFILE") ?? "forss";
        Click(w.ProfileGo);
        await w.ShowTab("Weekly");
        Check(w.rows.Count > 0, "Weekly Wave loaded");
        var firstTrack = w.rows[0];
        string title = firstTrack.Name;
        firstTrack.Name = "Stale title";
        var refreshTimer = (DispatcherTimer)typeof(MainWindow)
            .GetField("collectionTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        refreshTimer.Interval = TimeSpan.FromMilliseconds(250);
        for (int i = 0; i < 80 && ReferenceEquals(w.rows[0], firstTrack); i++) await Task.Delay(250);
        Check(w.rows[0].Name == title, "Weekly Wave refreshed by timer");
        Check(w.current?.FilePath == wav && w.IsRunning, "Playback continues");
        refreshTimer.Interval = TimeSpan.FromMinutes(30);
        // Change profiles from the offline tab so ProfileGo does not start
        // a second, unrelated Weekly request just as we navigate to Daily.
        await w.ShowTab("Files");
        w.Account.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        w.Profile.Text = Environment.GetEnvironmentVariable("VPADLU_DAILY_PROFILE") ?? "forss";
        Click(w.ProfileGo);
        await w.ShowTab("Daily");
        Check(w.rows.Count > 0, $"Daily Drops loaded ({w.EmptyTitle.Text}, {w.EmptyText.Text})");
        var daily = w.rows[0];
        daily.Name = "Stale title";
        await w.ShowTab("Files");
        Check(!refreshTimer.IsEnabled, "Timer stops outside recommendations");
        await w.ShowTab("Daily");
        Check(w.rows[0].Name != "Stale title", "Daily Drops refreshed when reopened");
        w.Close();
        Check(!refreshTimer.IsEnabled, "Timer stops when the window closes");
    }

    [DllImport("user32.dll")] static extern nint SendMessage(nint hwnd, int message, nint id, nint data);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint hwnd, bool enabled);

    static async Task CheckWave()
    {
        string folder = Path.GetFullPath("build/studioQA/wave-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        SongItem Song(int n) => new() {Name = "Track " + n, Artist = "Artist " + n, Link = "https://soundcloud.com/test/track-" + n};
        var taste = new WaveTaste(folder, "demo");
        taste.Remember(Song(1), -1);
        taste.Remember(Song(2), 2);
        var mix = new WaveQueue(new WaveTaste(folder,"demo"));
        Check(mix.NextSeed() == Song(2).Link && mix.NextSeed() == null, "Completed track seeds radio, skipped track does not");
        mix.Exclude([Song(3),Song(4)]);
        var liked = Song(5); liked.IsLiked = true;
        var duplicate = Song(9); duplicate.Artist = Song(6).Artist; duplicate.Name = Song(6).Name;
        mix.AddRecommendations([Song(1),Song(2),Song(3),Song(4),liked,Song(6),Song(7),Song(8),duplicate,Song(7)]);
        Check(mix.Append(8) == 3 && mix.Tracks.All(t => t.Name is "Track 6" or "Track 7" or "Track 8"),
            "Exclude known tracks, profile lists, liked songs and duplicate titles");
        Check(new WaveTaste(folder,"another").Recent.Count == 0, "Separate listening histories per profile");

        var guest = new MainWindow(true, folder);
        guest.Show();
        await guest.ShowTab("Wave");
        Check(guest.EmptyTitle.Text.Contains("一曲") && guest.current == null, "New listener can choose a first track");
        guest.Close();
        File.WriteAllText(Path.Combine(folder, "collection.txt"), "forss");
        var w = new MainWindow(true, folder);
        w.Show();
        await Task.Delay(150);
        try
        {
            var start = w.ShowTab("Wave");
            await Task.Delay(400);
            Capture(w,"wave-finding");
            await start;
            Console.WriteLine($"Wave {w.rows.Count} rows | {w.EmptyTitle.Text} {w.EmptyText.Text} {w.Message.Text}");
            Check(w.rows.Count >= 3 && w.current != null, "One click starts a station using a real public profile");
            var excluded = w.cache.Values.SelectMany(x=>x).Select(t=>t.Link).ToHashSet();
            Console.WriteLine("Excluded " + excluded.Count);
            Check(excluded.Count > 0 && !w.rows.Any(t => excluded.Contains(t.Link)), "Live recommendations exclude profile collections");
            for(int i=0;i<165 && w.widget.Position<0.7;i++) await Task.Delay(200);
            Check(w.widget.Playing && w.widget.Position>0 && w.widget.Player!.IsMuted, "Live station streams in the muted test player");
            var first = w.current;
            Console.WriteLine("Playing "+first!.Artist+" / "+first.Name);
            Capture(w,"wave-playing");
            await w.ShowTab("Files");
            Check(w.current == first && w.widget.Playing, "Browsing does not interrupt radio");
            Click(w.SearchTab);
            Check(w.tab == "Search" && w.SearchBar.IsVisible && w.widget.Playing && w.current == first,
                "Open global catalog inside the wave without stopping audio");
            Click(w.WaveTab);
            Check(w.current == first && w.Rows.SelectedItem == first, "Return to the same station");
            await w.widget.Player!.ExecuteScriptAsync("notify('end')");
            for(int i=0;i<25 && w.current == first;i++) await Task.Delay(100);
            Check(w.current != first, "End event autoplays next recommendation");
            w.RunGlobalCommand(1);
            Check(w.current == first, "Previous returns to actual track history");
            int before = w.rows.Count;
            for(int i=w.rows.IndexOf(first);i<before-2;i++) w.RunGlobalCommand(2);
            for(int i=0;i<190 && w.rows.Count<=before;i++) await Task.Delay(200);
            Check(w.rows.Count>before && w.rows.Select(t => t.Link).Distinct().Count()==w.rows.Count,
                "Refill adds new tracks without repeats");
            Check(!w.rows.Any(t => excluded.Contains(t.Link)), "Refill still respects exclusions");
            var blocked = w.current;
            for(int i=0;i<80 && !w.widget.Loaded;i++) await Task.Delay(200);
            await w.widget.Player!.ExecuteScriptAsync("notify('blocked')");
            for(int i=0;i<25 && w.current==blocked;i++)await Task.Delay(100);
            Check(w.current!=blocked, "Unavailable song is skipped");
            var silent = Path.GetFullPath("build/Тишина.wav");
            await w.ShowTab("Files");
            await w.PlayItem(new(){Link=silent,Name="Тишина",FilePath=silent},true);
            await Task.Delay(500);
            Check(w.current?.FilePath==silent,"Manual playback replaces radio");
            Check(new WaveTaste(folder,"forss").Recent.Any(x=>x.Link==first.Link), "Playback history stored");
        }
        finally { w.Close(); }
    }

    static async Task Preview()
    {
        var w = new MainWindow(true, Path.GetFullPath("build/studioQA/preview-" + Guid.NewGuid()));
        w.Show();
        await Task.Delay(350);
        Directory.CreateDirectory("build/studioQA/frames");
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i=0;i<120;i++)
            {
                if (i==46) Click(w.PhaseMode);
                if (i==80) { Click(w.PhaseMode); Click(w.LevelsMode); }
                if (i==110) Click(w.PhaseMode);
                Capture(w,$"frames/eva-{i:D3}");
                await Task.Delay(Math.Max(1,(int)((i+1)*1000/15-watch.ElapsedMilliseconds)));
            }
        }
        finally { w.Close(); }
    }

    static async Task CheckPaging()
    {
        var w = new MainWindow(true, Path.GetFullPath("build/studioQA/pages-" + Guid.NewGuid()));
        w.Show();
        try
        {
            Click(w.SearchTab);
            w.Query.Text="ambient";
            Click(w.SearchButton);
            for (int i=0; i<160 && w.rows.Count==0; i++) await Task.Delay(250);
            int count=w.rows.Count;
            Check(count>0,"Initial search page");
            Click(w.HomeTab);
            await Task.Delay(1600);
            Click(w.SearchTab);
            Check(w.rows.Count==count, "Return to cached results");
            await w.ShowTab("Search",true,more:true);
            Check(w.rows.Count>count && w.rows.Select(s=>s.Link).Distinct().Count()==w.rows.Count,
                $"Scroll after releasing WebView ({count} to {w.rows.Count})");
        }
        finally { w.Close(); }
    }

    static async Task CheckAppearance()
    {
        string profile = Path.GetFullPath("build/studioQA/ui-" + Guid.NewGuid());
        var w = new MainWindow(true, profile);
        w.Show();
        await Task.Delay(550);
        Capture(w,"eva-start");
        static IEnumerable<GlyphRun> FindGlyphs(Drawing? drawing)
        {
            if (drawing is GlyphRunDrawing text) yield return text.GlyphRun;
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children)
                    foreach (var glyph in FindGlyphs(child)) yield return glyph;
        }
        var faces = FindGlyphs(VisualTreeHelper.GetDrawing(w.ScopeTitle))
            .Select(g=>g.GlyphTypeface.FontUri.ToString()).Distinct().ToList();
        Console.WriteLine("Kanji glyphs: " + string.Join(", ",faces));
        Check(w.tab=="Home" && w.FullScope.IsVisible && w.BigClock.IsVisible, "EVA homepage by default");
        Check(w.Title=="面倒" && w.FindName("FxButton")==null && w.LibraryTab.ContextMenu!=null,
            "Japanese title and no persistent effects or account buttons");
        Click(w.PhaseMode);
        await Task.Delay(250);
        Capture(w,"eva-phase");
        var frames = 0;
        var sample = System.Diagnostics.Stopwatch.StartNew();
        void CountFrame(object? sender, EventArgs e) => frames++;
        CompositionTarget.Rendering += CountFrame;
        try { await Task.Delay(1700); }
        finally { CompositionTarget.Rendering -= CountFrame; }
        Console.WriteLine($"WPF composition callbacks/s: {frames/sample.Elapsed.TotalSeconds:F1}, tier: {RenderCapability.Tier >> 16}");
        Check(w.FullScope.IsVisible && !w.Meters.IsVisible, "Only the selected instrument is shown");
        Click(w.PhaseMode);
        Click(w.LevelsMode);
        await Task.Delay(250);
        Capture(w,"eva-levels");
        Click(w.PhaseMode);
        Click(w.HistoryMode);
        await Task.Delay(250);
        Capture(w,"eva-history");
        Click(w.PhaseMode);
        Click(w.LibraryTab);
        await Task.Delay(220);
        Capture(w,"eva-library");
        Click(w.ThemeButton);
        await Task.Delay(240);
        Capture(w,"eva-picker");
        Click(w.ClassicTheme);
        Check(!w.AccentLine.IsVisible && !w.LargeScope.IsVisible,"Classic hides EVA graphics");
        await Task.Delay(150);
        Capture(w,"classic");
        w.Close();
        w = new MainWindow(true, profile);
        w.Show();
        await Task.Delay(230);
        Check(!w.AccentLine.IsVisible, "Theme survives restart");
        Click(w.ThemeButton);
        Click(w.EvaTheme);
        Check(w.AccentLine.IsVisible, "EVA effects always active");
        await w.AddFiles(["build/Проба 1.wav","build/Проба 2.mp3","build/Тишина.wav"]);
        await Task.Delay(480);
        Capture(w,"eva-files");
        var selected = w.current;
        Click(w.HomeTab);
        await Task.Delay(250);
        Capture(w,"eva-home");
        Click(w.DockQueue);
        await Task.Delay(250);
        Capture(w,"eva-queue");
        Check(w.QueueConsole.IsVisible,"Queue monitor shows the playing track");
        Check(w.tab=="Queue" && w.rows.Count==3 && w.current==selected,"Open queue without interrupting playback");
        w.RunGlobalCommand(2);
        Check(w.current==w.rows[1], "Moving through the queue updates the selected track");
        for (int i=0;i<60 && !w.IsRunning;i++) await Task.Delay(100);
        selected = w.current;
        Click(w.SearchTab);
        Check(w.tab=="Search" && w.SearchBar.IsVisible && w.current==selected,"Search is separate from the wave");
        Click(w.HomeTab);
        Click(w.ThemeButton);
        Click(w.ClassicTheme);
        await Task.Delay(240);
        Capture(w,"classic-playing");
        Check(w.current != null && w.IsRunning, "Switching themes keeps playing");
        Click(w.ThemeButton); Click(w.EvaTheme);
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await w.ShowTab("Home");
        await Task.Delay(320);
        Capture(w,"eva-small");
        Click(w.LibraryTab); await Task.Delay(250); Capture(w,"eva-library-small");
        w.Close();
    }

    static async Task CheckQuietVolume()
    {
        string profile = Path.GetFullPath("build/studioQA/volume-" + Guid.NewGuid());
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "studio-volume.txt"), "200");
        Check(VolumeSlider.ReadLevel(profile) == 0.5, "Start quietly even after old boost");
        File.WriteAllText(Path.Combine(profile, "studio-volume.txt"), "0");
        Check(VolumeSlider.ReadLevel(profile) == 0, "Previous mute stays silent");
        var w = new MainWindow(true, profile);
        w.Show();
        await Task.Delay(150);
        var v = w.Volume;
        var steps = new List<double> { v.Percent };
        while (v.Percent < 300 && steps.Count < 120) { v.Step(1); steps.Add(v.Percent); }
        Check(steps[^1] == 300 && steps[1] == 0.01 && steps[10] == 0.1 && steps[19] == 1 &&
            steps[28] == 10 && steps[29] == 15 && steps[46] == 100, "Fine quiet range and 5% steps at normal volume");
        for (int i = steps.Count - 1; i > 0; i--)
        {
            v.Step(-1);
            if (v.Percent != steps[i-1]) throw new Exception($"Asymmetric steps near {steps[i]}");
        }
        Check(v.Percent == 0, "Quiet range steps back down to zero");
        v.Percent = 0.01;
        Check(w.Percent.Text == "0.01%" || w.Percent.Text == "0,01%", "Minimum volume is visible");
        Capture(w,"quiet-slider");
        foreach (var level in new[] { 0.01, 0.05, 0.1, 0.5, 1, 11, 99, 100, 147, 300 })
        {
            v.Percent = level;
            v.SaveLevel(profile);
            Check(VolumeSlider.ReadLevel(profile) == level, "Restore exact percent " + level);
            Click(w.MuteButton);
            Click(w.MuteButton);
            if (v.Percent != level) throw new Exception("Unmute lost volume");
        }
        v.Percent = 0;
        w.Close();
        var path = Path.GetFullPath("build/Проба 1.wav");
        using var sample = new LoopSource(path) { Gain = 1 };
        var normal = new float[8192];
        var quiet = new float[normal.Length];
        sample.Read(normal);
        sample.Seek(0);
        sample.Gain = 0.0001f;
        sample.Read(quiet);
        Check(quiet.Any(q => q != 0) && quiet.Zip(normal).All(p => Math.Abs(p.First - p.Second * 0.0001f) < 1e-8),
            "0.01% preserves quiet samples without rounding down to mute");
    }

    static async Task CheckGlobalKeys()
    {
        uint[] keys = [0xC0, 0x31, 0x32, 0x33, 0x34];
        const uint alt = 1;
        bool Available(uint key, uint modifiers)
        {
            if (!RegisterHotKey(0, 0x6280, modifiers, key)) return false;
            UnregisterHotKey(0, 0x6280);
            return true;
        }
        bool Free(uint key) => Available(key, alt);
        var plain = keys.Select(k => Available(k, 0)).ToArray();
        bool available = keys.All(Free);
        var w = new MainWindow(true, testGlobalKeys:true);
        w.Show();
        await Task.Delay(150);
        var path = Path.GetFullPath("build/Тишина.wav");
        w.rows = Enumerable.Range(1, 3).Select(i =>
            new SongItem { Link = path + i, FilePath = path, Name = $"Трек {i}" }).ToList();
        await w.PlayItem(w.rows[1], true);
        var hwnd = new WindowInteropHelper(w).Handle;
        // Only send WM_HOTKEY to our own test HWND. Never type in the user's active application.
        void Press(int i, uint modifiers = alt) => SendMessage(hwnd, 0x0312, 0x4E30+i, (nint)((keys[i]<<16) | modifiers));
        try
        {
            if (!available)
            {
                Check(w.Message.Text.Contains("Alt +"), "Existing app owns shortcuts, show a conflict warning");
                Console.WriteLine("Testing player commands directly while global keys are busy");
                w.RunGlobalCommand(0);
                Check(!w.IsRunning, "Pause action");
                w.RunGlobalCommand(0);
                w.RunGlobalCommand(3);
                Check(w.Volume.Percent == 0.01, "Alt+3 action increases from zero to 0.01%");
                w.RunGlobalCommand(4);
                Check(w.Volume.Percent == 0, "Alt+4 action returns to zero");
                w.RunGlobalCommand(1);
                Check(w.current == w.rows[0], "Alt+1 action selects the previous track");
                w.RunGlobalCommand(2);
                Check(w.current == w.rows[1], "Alt+2 action selects the next track");
                return;
            }
            Check(w.FindName("GlobalKeys") == null && keys.All(k => !Free(k)) && Free(0x61),
                "Alt+Ё and Alt+1–4 are active at startup without a switch, numpad stays free");
            Check(plain.SequenceEqual(keys.Select(k => Available(k, 0))), "Plain keys unchanged");
            Console.WriteLine("Plain keys available to other apps: " + plain.Count(x => x));
            Capture(w, "keys-alt");
            Press(0, 0);
            Press(1, 0);
            Press(3, 0);
            Press(3, alt | 2);
            Check(w.IsRunning && w.current == w.rows[1] && w.Volume.Percent == 0,
                "Ignore plain keys and Ctrl+Alt combinations");
            Press(0);
            Check(!w.IsRunning, "Alt+Ё pauses");
            Press(0);
            Check(w.IsRunning, "Alt+Ё resumes");
            Press(3);
            Check(w.Volume.Percent == 0.01, "Alt+3 raises from mute to 0.01%");
            Press(4);
            Check(w.Volume.Percent == 0, "Alt+4 steps down to silence");
            Press(2);
            Check(w.current == w.rows[2], "Alt+2 selects the next track");
            Press(1);
            Check(w.current == w.rows[1], "Alt+1 selects the previous track");
            EnableWindow(hwnd, false);
            Check(keys.All(Free), "Modal dialogs release keys");
            Press(3);
            Check(w.Volume.Percent == 0, "Ignore stale messages during dialogs");
            Check(RegisterHotKey(0, 0x6281, alt, 0x33), "Simulate another app owning Alt+3");
            try
            {
                EnableWindow(hwnd, true);
                Press(3);
                Check(w.Message.Text.Contains("Alt + 3") && w.Volume.Percent == 0, "Unavailable shortcut skipped");
                Press(2);
                Check(w.current == w.rows[2], "Other shortcuts still work");
            }
            finally { UnregisterHotKey(0, 0x6281); }
            EnableWindow(hwnd, false);
            EnableWindow(hwnd, true);
            Check(keys.All(k => !Free(k)), "Keys resume when dialog closes");
        }
        finally { w.Close(); }
        Check(keys.All(Free), "Window close releases keys");
    }

    static async Task CheckSearchAndCloudVolume()
    {
        var w = new MainWindow(true, Path.GetFullPath("build/studioQA/SearchTest-" + Guid.NewGuid()));
        w.Show();
        await Task.Delay(150);
        Check(w.SearchHint.Text.Contains("全曲"), "Search scope is visible");
        Click(w.SearchTab);
        await Task.Delay(75);
        Check(w.tab == "Search" && w.SearchBar.IsVisible && w.current == null, "Dedicated search opens without autoplay");
        Capture(w, "wave-catalog");
        w.Query.Text = "Flickermood";
        Click(w.SearchButton);
        for (int i = 0; i < 145 && w.rows.Count == 0; i++) await Task.Delay(250);
        var track = w.rows.FirstOrDefault(x => x.Link == "https://soundcloud.com/forss/flickermood");
        Check(w.tab == "Search" && track != null && w.rows.Select(x => x.Artist).Distinct().Count() > 1,
            $"Global SoundCloud search returns tracks from different artists without a profile ({w.rows.Count})");
        w.Volume.Percent = 300;
        w.Rows.UpdateLayout();
        var firstItem = (ListBoxItem)w.Rows.ItemContainerGenerator.ContainerFromIndex(w.rows.IndexOf(track!));
        var row = FindRowButton(firstItem) ?? throw new Exception("Search row missing");
        Click(row);
        for (int i = 0; i < 120 && w.widget.Position < 1; i++) await Task.Delay(250);
        var web = w.widget.Player!;
        Check(web.IsMuted && w.widget.Playing && w.widget.Position >= 1, "Search result plays in the app with test output muted");
        Check(w.NowLike.IsEnabled && w.NowLike.DataContext == track && track!.IsPlaying, "Playing row and heart reflect the selected track");
        var controls = (StackPanel)w.PlayButton.Parent;
        Check(controls.Children.Cast<Button>().SequenceEqual(new[]{w.NowLike,w.Prev,w.PlayButton,w.Next,w.RepeatButton}), "Bottom controls order and no external link");
        var heart = Descendant<Button>(firstItem, b=>b.Style==w.FindResource("HeartButton")) ?? throw new Exception("Like button missing");
        Click(heart);
        for(int i=0;i<145 && track!.LikePending;i++) await Task.Delay(250);
        Check(w.LikeLogin.IsVisible && w.widget.Playing && !track!.IsLiked && !track.LikePending,
            "Real signed-out page asks to log in and row heart does not trigger pause");
        w.Banner.Visibility = Visibility.Collapsed;
        await CheckLikeControl(w);
        w.ConfirmLike(track!,true);
        await Task.Delay(100);
        Check(w.NowLike.ToolTip.ToString()!.Contains("削除") && track!.IsLiked, "Heart updates after confirmation");
        Check(w.Volume.Limit == 300 && w.Volume.Percent == 300 &&
            await web.ExecuteScriptAsync("boostReady && !disabled && volume===300") == "true",
            "SoundCloud output processor active at 300%");
        w.ConfirmLike(track!,false);
        Check(!track!.IsLiked, "Confirmed unlike");
        w.Volume.Percent = 74;
        await Task.Delay(180);
        Capture(w, "global-search");
        await w.ShowTab("Home");
        await Task.Delay(380);
        Capture(w, "cloud-home");
        foreach (var (button, name) in new[] { (w.PhaseMode,"phase"), (w.LevelsMode,"levels"), (w.HistoryMode,"history") })
        {
            Click(button);
            await Task.Delay(360);
            Capture(w,"cloud-"+name);
            Click(w.PhaseMode);
        }
        Click(w.ThemeButton); Click(w.ClassicTheme);
        await Task.Delay(250);
        Capture(w,"cloud-classic");
        Click(w.ThemeButton); Click(w.EvaTheme);
        Check(w.current==track && w.widget.Playing,"Switching instruments and themes keeps the SoundCloud stream playing");
        Click(w.DockQueue);
        await Task.Delay(300);
        Capture(w, "cloud-queue");
        Click(w.SearchTab);
        await Task.Delay(350);
        w.Width = w.MinWidth;
        await Task.Delay(100);
        Capture(w, "global-narrow");
        w.Volume.Percent = 300;
        Click(w.MuteButton);
        Check(w.Volume.Percent == 0, "Boosted playback mutes");
        Click(w.MuteButton);
        Check(w.Volume.Percent == 300, "Unmute restores boosted level");
        w.Volume.Percent = 100;
        await Task.Delay(200);
        Check(await web.ExecuteScriptAsync("volume===100") == "true", "Back to unity on SoundCloud");
        w.Volume.Percent = 1;
        w.Volume.Step(-1);
        await Task.Delay(160);
        Check(await web.ExecuteScriptAsync("volume===0.9") == "true", "Step down smoothly from 1%");
        w.Volume.Percent = 0.01;
        Click(w.MuteButton);
        Click(w.MuteButton);
        await Task.Delay(160);
        Check(await web.ExecuteScriptAsync("volume===0.01") == "true", "SoundCloud gets 0.01% after unmute");
        w.Volume.Percent = 250;
        await web.ExecuteScriptAsync("unavailable()");
        await Task.Delay(200);
        Check(w.Volume.Limit == 100 && w.Volume.Percent == 100 && w.widget.Playing && w.Message.Text.Contains("100%"),
            "If processing fails the original stream continues at up to 100%");
        w.Volume.Percent = 0;
        var silent = Path.GetFullPath("build/Тишина.wav");
        await w.PlayItem(new(){Link=silent,Name="Тишина",FilePath=silent},false);
        Check(w.Volume.Limit == 300 && w.Volume.Percent == 0, "Switching to files restores range and keeps mute");
        Check(!w.NowLike.IsEnabled, "Local files cannot receive a SoundCloud like");
        w.Close();
    }

    static async Task CheckLikeControl(MainWindow w)
    {
        // Isolated fixture. The script sees only this detached document, with
        // no access to the user's account or live SoundCloud controls.
        string fixture = """
        (() => {
          const doc = document.implementation.createHTMLDocument();
          doc.body.innerHTML='<header><div class="userNav"></div></header><aside><button class="sc-button-like"></button></aside><div class="listenEngagement__actions"><button class="sc-button-like"></button></div>';
          const action = CHECK_LIKE;
          let main=0, other=0;
          const point={origin:'https://soundcloud.com', pathname:'/example/song'};
          const call = (state) => action(doc,point,point.pathname,state);
          doc.querySelector('aside button').onclick=()=>other++;
          const target=doc.querySelector('.listenEngagement__actions button');
          target.onclick=()=>{main++;target.classList.toggle('sc-button-selected')};
          if (call(null)!=='clear'||call(true)!=='sent'||call(true)!=='liked'||call(false)!=='sent'||call(null)!=='clear')return false;
          if(action(doc,point,'/example/different',true)!=='wait')return false;
          doc.querySelector('header').innerHTML='<button class="loginButton"></button>';
          return call(true)==='login' && main===2 && other===0;
        })()
        """;
        Check(await w.widget.Player!.ExecuteScriptAsync(fixture.Replace("CHECK_LIKE", Library.LikeControl)) == "true",
            "Like, unlike, no duplicate clicks, exact track and signed-out checks in isolated document");
    }

    static async Task CheckSavedFiles()
    {
        string profile = Path.Combine(Path.GetFullPath("build/studioQA"), "files-" + Guid.NewGuid());
        Directory.CreateDirectory(profile);
        string first = Path.Combine(profile, "Тест один.wav");
        string second = Path.Combine(profile, "Тест два.mp3");
        File.Copy("build/Проба 1.wav", first);
        File.Copy("build/Проба 2.mp3", second);
        var original = new MainWindow(true, profile);
        original.Show();
        await original.AddFiles([first, second, first]);
        Check(original.rows.Count == 2, "Adding the same track twice creates one entry");
        original.Close();
        File.Move(second, second + ".moved");

        var reopened = new MainWindow(true, profile);
        reopened.Show();
        await reopened.ShowTab("Files");
        Check(reopened.rows.Select(track => track.FilePath).SequenceEqual(new[] { first, second }),
            "File list survives reopening, including a temporarily missing file");
        Check(reopened.current == null, "Reopening the list does not start playback");
        await reopened.PlayItem(reopened.rows[1], true);
        Check(reopened.Message.Text.Contains("ファイル"), "Missing file shows a clear message");
        reopened.Rows.UpdateLayout();
        var item = (ListBoxItem)reopened.Rows.ItemContainerGenerator.ContainerFromIndex(1);
        var button = FindRowButton(item) ?? throw new Exception("Track context menu missing");
        button.ContextMenu.PlacementTarget = button;
        ((MenuItem)button.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(reopened.rows.Count == 1, "Removing a file through its context menu updates the list");
        reopened.Close();

        var again = new MainWindow(true, profile);
        again.Show();
        await again.ShowTab("Files");
        Check(again.rows.Count == 1 && again.rows[0].FilePath == first, "Removal survives reopening");
        again.Close();
        Check(File.Exists(first) && File.Exists(second + ".moved"), "Both source files are intact");
    }

    static Button? FindRowButton(DependencyObject node)
    {
        if (node is Button { ContextMenu: not null } button) return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            if (FindRowButton(VisualTreeHelper.GetChild(node, i)) is Button result) return result;
        }
        return null;
    }

    static T? Descendant<T>(DependencyObject node, Func<T,bool> match) where T:DependencyObject
    {
        if (node is T t && match(t)) return t;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(node); i++)
            if (Descendant(VisualTreeHelper.GetChild(node,i), match) is T result) return result;
        return null;
    }
}
