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
        var root=w.WindowFrame;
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
        if (args.Contains("--resources")) { await CheckResources(); return; }
        if (args.Contains("--media")) { await CheckMedia(); return; }
        if (args.Contains("--preload")) { await CheckPreload(); return; }
        if (args.Contains("--signal")) { await CheckSignal(); return; }
        if (args.Contains("--likessearch")) { await TestLikesSearch();return; }
        if (args.Contains("--karaoke")) { await CheckKaraoke(); return; }
        if (args.Contains("--autolyrics")) { await CheckCloudAutoLyrics(); return; }
        if (args.Contains("--genius")) { await TestGenius(); return; }
        if (args.Contains("--lyriccloud")) { await TestLyricNetwork(); return; }
        if (args.Contains("--eq")) { await CheckEqualizer(); return; }
        if (args.Contains("--eqcloud")) { await CheckCloudEqualizer(); return; }
        if (args.Contains("--themes")) { await CheckThemes(); return; }
        if (args.Contains("--tempo")) { await CheckTempo(); return; }
        if (args.Contains("--weather")) { await CheckWeather(); return; }
        if (args.Contains("--look")) { await CheckAppearance(); return; }
        if (args.Contains("--motion")) { await CheckWaveMotion(); return; }
        if (args.Contains("--preview")) { await Preview(); return; }
        if (args.Contains("--paging")) { await CheckPaging(); return; }
        if (args.Contains("--catalog")) { await CheckSearchAndCloudVolume(); return; }
        if (args.Contains("--wave")) { await CheckWave(); return; }
        if (args.Contains("--rust"))
        {
            await CheckWave(localOnly:true);
            await CheckQuietVolume();
            await CheckSavedFiles();
            CheckNativeCore();
            return;
        }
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

    static async Task CheckResources()
    {
        var cache=new RecentCache<string>(3) { ["a"]="a", ["b"]="b", ["c"]="c" };
        cache.TryGetValue("a",out _);
        cache.Trim(1);
        Check(cache.Values.Single()=="a","Trim keeps the most recently viewed cover");
        var track=new SongItem {Name="Первая песня", Artist="Тест"};
        Check(MainWindow.FindLikedTracks([track],"первая").Length==1,"Build likes index");
        track.Name="Вторая песня";
        Check(MainWindow.FindLikedTracks([track],"вторая").Length==1 &&
              MainWindow.FindLikedTracks([track],"первая").Length==0,"Search index follows changed metadata");

        string folder=Path.GetFullPath("build/studioQA/resources-"+Guid.NewGuid());
        Directory.CreateDirectory(folder);
        const int frames=48000*48;
        var file=Path.Combine(folder,"stream.wav");
        var samples=new float[4096];
        for (int i=0;i<samples.Length;i++) samples[i]=(i%128-64)/128f;
        using (var wav=new WaveFileWriter(file,WaveFormat.CreateIeeeFloatWaveFormat(48000,2)))
            for(int i=0;i<frames*2;i+=samples.Length) wav.WriteSamples(samples,0,Math.Min(samples.Length,frames*2-i));
        using (var warm=new LoopSource("build/Проба 1.wav")) warm.Read(new float[1024]);
        var buffer=new float[1010];
        long start=GC.GetAllocatedBytesForCurrentThread();
        using (var stream=new LoopSource(file) { Gain=.5f, Repeat=true })
        {
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            Console.WriteLine($"48 s stereo WAV: {frames*8/1048576d:F2} MiB PCM, open allocated {bytes/1024d:F1} KiB");
            Check(bytes<1024*1024,"No whole-track PCM allocation");
            stream.Seek(.5);
            Check(stream.Read(buffer)==buffer.Length && buffer.Select((v,i)=>v==samples[i]*.5f).All(v=>v),
                "Streaming seek and gain including partial vector");
            stream.Seek(1);
            Check(stream.Read(buffer)==buffer.Length && buffer[2]==samples[0]*.5f,"Gapless wrap within the output buffer");
            stream.Repeat=false;
            stream.Seek(1);
            Check(stream.Read(buffer)==2 && stream.Read(buffer)==0,"Non-repeating stream ends on a channel boundary");
        }
        File.Delete(file);
        File.WriteAllLines(Path.Combine(folder,"appearance.txt"),["Mono","#F00012"]);
        var w=new MainWindow(true,folder);
        try
        {
            w.Show();
            Check(w.EqBands.Children.Count==0 && w.SpeedChoices.Children.Count==0,"Editors load only when opened");
            await w.AddFiles(["build/Проба 1.wav","build/Проба 1.wav"]);
            Check(w.rows.Count==1,"Batch import keeps unique paths");
            await w.ShowTab("Home");
            await Task.Delay(650);
            Check(w.Sampling && w.Spectrum.Energy>0,"Live local spectrum");
            w.SetCovered(true);
            await Task.Delay(400);
            Check(!w.Sampling && w.IsRunning && !w.GrainOffset.HasAnimatedProperties &&
                  !w.PulseTop.RenderTransform.HasAnimatedProperties,"Covered window suspends analysis and FX only");
            w.SetCovered(false);
            await Task.Delay(550);
            Check(w.Sampling && w.Spectrum.Energy>0 && w.GrainOffset.HasAnimatedProperties,"Effects and spectrum resume on reveal");
            var pending=w.PlayItem(w.current!,false);
            Click(w.PlayButton);
            await pending;
            Check(!w.IsRunning,"A cancelled decode cannot restart playback");
        }
        finally { w.Close(); }
    }

    static void CheckNativeCore()
    {
        var card=new GeniusLyrics.Card("умрувмае (umruvmae)","кара (punishment)","https://genius.com/Umruvmae-punishment-lyrics");
        Check(GeniusLyrics.Match("умрувмае","кара",[card,card])==card.Url &&
              GeniusLyrics.Match("другой","кара",[card])==null &&
              GeniusLyrics.Match("умрувмае","кара",[card,card with {Url="https://genius.com/Other-lyrics"}])==null &&
              !GeniusLyrics.SongUrl("https://genius.com.fakesite.invalid/test-lyrics") &&
              !GeniusLyrics.SongUrl("https://genius.com@untrusted.invalid/test-lyrics") &&
              !GeniusLyrics.SongUrl("http://genius.com/track-lyrics") &&
              !GeniusLyrics.SongUrl("https://genius.com/artists/name-lyrics"),
              "Genius accepts only a unique artist and track on the genuine site");
        foreach (var file in new[]{"build/Проба 1.wav","build/Проба 2.mp3","build/Тишина.wav"})
        {
            using var decoder = new PcmReader(file);
            var pcm = new float[2048];
            Check(decoder.Native && decoder.Read(pcm)==pcm.Length, "Rust decoder opened "+file);
            decoder.Seek(0);
            var repeat = new float[pcm.Length];
            Check(decoder.Read(repeat)==repeat.Length && decoder.Native && repeat.SequenceEqual(pcm),
                "Sample-accurate rewind "+file);
        }
        float[] bands=new float[16];
        Check(RustCore.WidgetEvent("""["position", 0.125]""",bands,out var pos)=="position" && pos==.125 &&
              RustCore.WidgetEvent("""["spectrum", [0]]""",bands,out _)=="invalidSpectrum",
              "Native widget clock and rejected malformed spectrum");
        var page=new RustCore.CollectionPage();
        page.Read("""
            [{"Name":"Привет 🎧","Artist":"тест","Link":"https://soundcloud.com/t/1","Artwork":"https://i.sndcdn.com/x","IsLiked":true},
             {"Name":"duplicate","Link":"https://soundcloud.com/t/1"},
             {"Name":"Playlist","Link":"https://soundcloud.com/t/sets/2","IsPlaylist":true,"Artwork":"http://outside.test/x"}]
            """);
        var listed=page.Tracks();
        Check(page.Count==2 && page.HasArtwork && listed[0].Name=="Привет 🎧" && listed[0].IsLiked &&
              listed[1].IsPlaylist && listed[1].Artwork=="","Page projection keeps order, Unicode, flags and trusted art");
        page.Read("[]");
        Check(!page.HasArtwork && page.Tracks().Count==0,"Shorter replacement drops stale rows");
        var scan=new RustCore.PageScan("search",false,0);
        Check(scan.Observe(0,5,true)==RustCore.PageAction.Wait && scan.Observe(1,5,true)==RustCore.PageAction.Wait &&
              scan.Observe(2,5,true)==RustCore.PageAction.Done,"Search waits for two stable samples");
        List<SongItem> queue = [new(){Link="a"}, new(){Link="b"}, new(){Link="c"}];
        Check(RustCore.Next(queue,queue[2],0,false,null)==RustCore.Stop &&
              RustCore.Next(queue,queue[2],1,false,null)==0 &&
              RustCore.Next(queue,queue[2],0,true,null)==RustCore.Replay &&
              RustCore.Next(queue,queue[0],1,false,["b"])==2 &&
              RustCore.Next(queue,queue[2],1,false,[])==RustCore.Refill,
              "Queue actions, station exclusions, end and repeat through native ABI");
        var song = new SongItem { Name="Далёкий свет", Artist="Тест" };
        var list = new List<SongItem> { song };
        Check(MainWindow.FindLikedTracks(list,"далекий").Single()==song, "Normalized UTF-8 search");
        song.Name="Новое имя";
        Check(MainWindow.FindLikedTracks(list,"далекий").Length==0 &&
            MainWindow.FindLikedTracks(list,"имя тест").Single()==song, "Invalidate existing likes index on rename");
        var text=SongLyrics.Parse("[offset:-10]\n[0:01][0:03]<0:01>🎧 <0:02>Мир","LRC")!;
        Check(text.Offset==-10 && text.Lines[1].Words[1]==new LyricWord(4000,3,3),"Native LRC uses UTF-16 indices and shifted word times");
        var path = Path.GetFullPath("build/Проба 1.wav");
        using var sample=new LoopSource(path) { Gain=1, Repeat=true };
        var frames=new float[checked((int)sample.Samples*2+10)];
        Check(sample.Read(frames)==frames.Length && frames.AsSpan(0,10).SequenceEqual(frames.AsSpan(frames.Length-10)),
            "Two consecutive native wraps in one read");
        var peaks=sample.Analyze(path,default);
        Check(peaks.Length==96 && peaks.Max()==1 && peaks.Min()>0, "PCM peak and energy analysis");
        float[] stereo=[.2f,-.1f,.95f,-.475f];
        float limiter=RustCore.Gain(stereo,2,3,1,.001f);
        Check(limiter<1 && stereo[0]==.6f && stereo[2] is >.9f and <.98f && stereo[3]==-stereo[2]/2,
            "Linked stereo limiter through native ABI");
    }

    static async Task CheckWave(bool localOnly=false)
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

        if (localOnly) return;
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
            Click(w.RandomSource);
            await Task.Delay(400);
            Capture(w,"wave-finding");
            for(int i=0;i<425 && (w.current==null || w.tab!="Home");i++) await Task.Delay(200);
            Check(w.current!=null && w.tab=="Home","MY WAVE starts a recommendation and returns to the dashboard");
            await w.ShowTab("Wave");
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

    static void ChooseSpeed(MainWindow w,double speed)
    {
        Click(w.SpeedButton);
        Click(w.SpeedChoices.Children.Cast<Button>().Single(b=>(double)b.Tag==speed));
        Check(w.Speed==speed && !w.SpeedPicker.IsVisible,$"Selected {speed}x");
    }

    static void CheckHeader(MainWindow w)
    {
        w.UpdateLayout();
        var hwnd=new WindowInteropHelper(w).Handle;
        nint Hit(FrameworkElement element)
        {
            var screen=element.PointToScreen(new Point(element.ActualWidth/2,element.ActualHeight/2));
            int location=((int)screen.X & 0xffff) | ((int)screen.Y << 16);
            return SendMessage(hwnd,0x0084,0,location); // WM_NCHITTEST
        }
        Check(w.Caption.ActualWidth>=60 && Hit(w.Caption)==2,"Free space in the header remains draggable");
        Check(w.HeaderTabs.TranslatePoint(new Point(),w.TitleBar).X<120 &&
              w.HeaderTabs.Children.Cast<Button>().All(button=>button.Content is string { Length:>0 }),
              "Left aligned text tabs at "+w.Width);
        Check(w.AddFileButton.Content is "追加" && w.ThemeButton.Content is "外観" &&
              w.AddFileButton.Foreground==w.ThemeButton.Foreground &&
              w.AddFileButton.Template==w.ThemeButton.Template,"Matching plain text actions on the right");
        Button[] tools=[w.LyricsButton,w.EqButton,w.AddFileButton,w.ThemeButton];
        var centers=tools.Select(b=>b.TranslatePoint(new Point(b.ActualWidth/2,0),w.TitleBar).X).ToArray();
        var steps=centers.Zip(centers.Skip(1),(a,b)=>b-a).ToArray();
        Check(steps.Min()>=40 && steps.Max()-steps.Min()<=1,"Even header spacing at "+w.Width+": "+string.Join(" / ",steps));
        Button[] controls=[w.HomeTab,w.SearchTab,w.WaveTab,w.LibraryTab,w.QueueTab,..tools,w.MaxButton];
        double end=0;
        foreach (var button in controls)
        {
            var point=button.TranslatePoint(new Point(),w.TitleBar);
            Check(button.IsVisible && point.X>=end && point.X+button.ActualWidth<=w.TitleBar.ActualWidth &&
                point.Y>=0 && point.Y+button.ActualHeight<=w.TitleBar.ActualHeight && Hit(button)==1,
                $"{button.Name} fits and accepts clicks in the title bar at {w.Width}");
            end=point.X+button.ActualWidth;
        }
        Check(w.HomePanel.TranslatePoint(new Point(),w.Root).X==w.HomePanel.Margin.Left,"No sidebar gap");
        var speedRight=w.SpeedButton.TranslatePoint(new Point(w.SpeedButton.ActualWidth,0),w.Root).X;
        Check(Math.Abs(w.Root.ActualWidth-speedRight-10)<2 && w.ProgressValue.FontSize==17,
            "Speed stays at the right edge and progress uses compact digits");
        double Left(FrameworkElement element)=>element.TranslatePoint(new Point(),w.Root).X;
        var queueIcon=((StackPanel)w.DockQueue.Content).Children[0];
        Check(Math.Abs(Left((FrameworkElement)queueIcon)-Left(w.Elapsed))<=1 &&
            w.DockQueue.BorderThickness==new Thickness(0),"Borderless queue aligns with elapsed time");
        var repeat=(FrameworkElement)w.RepeatButton.Content;
        double before=Left(w.SpeakerIcon)-Left(repeat)-repeat.ActualWidth;
        double after=Left(w.EvaSpeed)-Left(w.Percent)-w.Percent.ActualWidth;
        Check(Math.Abs(before-after)<=3 && before>0,$"Volume gaps at {w.Width}: {before} / {after}");
    }

    static Button Preset(MainWindow w,string name)=>w.EqPresets.Children.Cast<Button>().Single(b=>(string)b.Content==name);
    static Slider Band(MainWindow w,int index)=>((Grid)w.EqBands.Children[index]).Children.OfType<Slider>().Single();

    static async Task TestLikesSearch()
    {
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/liked-"+Guid.NewGuid()));
        try
        {
            w.Show();
            await Task.Delay(250);
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var songs=new List<SongItem>
            {
                new(){Name="Далёкий свет",Artist="Группа",Link="https://soundcloud.com/demo/test-one"},
                new(){Name="Тёплый вечер",Artist="Исполнитель",Link="https://soundcloud.com/demo/test-two"},
                new(){Name="𝘄𝗮𝗿𝗺 evening",Artist="Группа",Link="https://soundcloud.com/demo/test-three"}
            };
            w.Query.Text="Старый запрос";
            w.tab="Likes";
            typeof(MainWindow).GetMethod("SetNav",flags)!.Invoke(w,null);
            w.TitleText.Text="愛聴曲";
            void Populate(List<SongItem> items,bool more)
            {
                typeof(MainWindow).GetMethod("SetRows",flags)!.Invoke(w,[items,more,false]);
                w.More.Visibility=Visibility.Collapsed;
            }
            Populate(songs,false);
            w.LikesQuery.Text="групп свет";
            Check(w.LikesSearchBar.IsVisible && w.VisibleTracks.Single()==songs[0] && w.rows.Count==3,"Filter likes by title and artist without losing the source");
            w.LikesQuery.Text="ТЕПЛЫЙ";
            Check(w.VisibleTracks.Single()==songs[1],"Cyrillic case and ё");
            w.LikesQuery.Text="warm";
            Check(w.VisibleTracks.Single()==songs[2],"Decorative letters");
            w.LikesQuery.Text="север";
            Check(!w.VisibleTracks.Any() && w.Blank.IsVisible,"No matches state");
            var older=new SongItem{Name="Северный ветер",Artist="Тест",Link="https://soundcloud.com/demo/test-four"};
            Populate([..songs,older],true);
            Check(w.VisibleTracks.Single()==older && w.rows.Count==4,"Older page respects the filter");
            w.LikesQuery.Text="Группа";
            await Task.Delay(280);
            Capture(w,"likes-filter");
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            await Task.Delay(250);
            Check(w.LikesSearchBar.ActualWidth>=200 && w.TitleText.ActualWidth>=50,"Likes search fits narrow window");
            Capture(w,"likes-filter-small");
            w.ConfirmLike(songs[0],false);
            Check(w.VisibleTracks.Single()==songs[2] && w.rows.Count==3,"Unlike preserves filter");
            Click(w.ClearLikesQuery);
            Check(w.VisibleTracks.Count()==3 && w.Query.Text=="Старый запрос","Clear restores only likes and preserves global search");
            await w.ShowTab("Files");
            Check(!w.LikesSearchBar.IsVisible,"Likes field hidden outside likes");
        }
        finally {w.Close();}
    }

    static async Task CheckCloudAutoLyrics()
    {
        string folder=Path.GetFullPath("build/studioQA/autolyrics-"+Guid.NewGuid());
        var w=new MainWindow(true,folder);
        try
        {
            w.Show();
            w.Volume.Percent=.01;
            Click(w.SearchTab);
            w.Query.Text="умрувмае кара";
            Click(w.SearchButton);
            for(int i=0;i<190 && w.rows.Count==0;i++) await Task.Delay(250);
            var matches=w.rows.Where(t=>!t.IsPlaylist && t.Name.Contains("кара",StringComparison.OrdinalIgnoreCase)).ToList();
            Check(matches.Count>0,"Public Russian SoundCloud search returned a matching track");
            var song=matches.FirstOrDefault(t=>(t.Name+" "+t.Artist).Contains("умрувмае",StringComparison.OrdinalIgnoreCase))??matches[0];
            Console.WriteLine($"Public test track: {song.Artist} / {song.Name}");
            await w.PlayItem(song,true);
            Click(w.LyricsButton);
            for (int i=0;i<200 && (!w.widget.Playing || w.LyricRows.Children.Count==0);i++) await Task.Delay(250);

            Check(w.widget.Playing && w.widget.Player!.IsMuted && song.FilePath==null,"SoundCloud playback without a local recording");
            Check(w.LyricRows.Children.OfType<TextBlock>().Any(x=>x.Text.Any(c=>c is >= 'а' and <= 'я')),"Automatic Russian lyrics without choosing a file or typing a query");
            var first=(LyricLine)((TextBlock)w.LyricRows.Children[0]).Tag;
            double target=first.At/1000d+.1;
            w.widget.Seek(target);
            // Seek updates Position optimistically. Wait for playback to advance past it.
            for (int i=0;i<130 && (w.widget.Position<target+.25 || w.ActiveLyricLine<0);i++) await Task.Delay(100);
            Check(w.widget.Position>=target+.25 && w.ActiveLyricLine>=0,"Cloud line highlight follows playback");
            Click(w.LyricsButton);
            Click(w.LyricsButton);
            Check(w.LyricRows.Children.OfType<TextBlock>().First().Tag is LyricLine reopened && reopened==first,"Cloud lyrics reused immediately from memory");
            Check(!Directory.Exists(Path.Combine(folder,"Lyrics")),"No lyrics written to disk");
        }
        finally { w.Close(); }
    }

    static async Task TestGenius()
    {
        string folder=Path.GetFullPath("build/studioQA/genius-"+Guid.NewGuid());
        var w=new MainWindow(true,folder);
        try
        {
            w.Show();
            using var lib=new Library(w.Root,folder);
            using var stopped=new CancellationTokenSource();
            stopped.Cancel();
            try
            {
                await GeniusLyrics.Find(w,lib,"умрувмае","кара",stopped.Token);
                throw new Exception("Cancelled lyrics request was accepted");
            }
            catch(OperationCanceledException) { Check(true,"Cancelled Genius request"); }
            // The short synthetic WAV rules out synchronized LRCLIB hits by duration.
            var file=Path.GetFullPath("build/Проба 1.wav");
            var song=new SongItem { Name="умрувмае - кара", Link=file, FilePath=file };
            await w.PlayItem(song,true);
            Click(w.PlayButton);
            Click(w.LyricsButton);
            for (int i=0;i<180 && w.LyricSource!="GENIUS";i++) await Task.Delay(250);
            var lines=w.LyricRows.Children.OfType<TextBlock>().Select(row=>row.Text).ToArray();
            Check(w.LyricSource=="GENIUS" && lines.Length>15 && w.ActiveLyricLine<0 &&
                  lines.Any(line=>line.Any(c=>c is >= 'а' and <= 'я')) &&
                  !lines.Any(line=>line.Contains("Contributors",StringComparison.OrdinalIgnoreCase) ||
                                   line.Contains("Lyrics",StringComparison.OrdinalIgnoreCase)),
                  "Automatic Genius fallback in the player without headers or fake synchronization");
            Console.WriteLine($"Genius returned {lines.Length} lines");
            var first=((TextBlock)w.LyricRows.Children[0]).Tag;
            Click(w.LyricsButton);
            Click(w.LyricsButton);
            Check(w.LyricSource=="GENIUS" && ReferenceEquals(first,((TextBlock)w.LyricRows.Children[0]).Tag),
                  "Reopen Genius lyrics from session memory");
            Check(!Directory.Exists(Path.Combine(folder,"Lyrics")),"No lyrics file written");
            Check(!Directory.Exists(Path.Combine(folder,"Site")),"Local Genius lookup leaves SoundCloud account discovery off");
        }
        finally { w.Close(); }
    }

    static async Task TestLyricNetwork()
    {
        var hits=await LyricsCatalog.Search("умрувмае","кара",121,default);
        Check(hits.Count>0 && hits[0].Lyrics.Timed && hits[0].Lyrics.Plain.Any(c=>c>='а' && c<='я'),"Russian synced lyrics retrieved from LRCLIB");
        var words=await LyricsCatalog.Search("Billie Eilish","Birds of a Feather",212,default);
        Check(words.Any(x=>x.Lyrics.WordTimed),"Real word timestamps parsed from Lyricsfile");
    }

    static async Task CheckKaraoke()
    {
        const string example="[00:00.00]По стеклу бегут огни\n[00:00.35]Тихий город дышит в такт\n[00:00.60]<00:00.60>Я <00:00.70>слышу <00:00.90>музыку <00:01.20>внутри\n[00:01.30]Мы сквозь ночь летим домой\n[00:01.45]За окном уже рассвет";
        var parsed=SongLyrics.Parse(example,"TEST");
        Check(parsed is {WordTimed:true} && parsed.Index(700)==2 && parsed.Lines[2].Words[1].At==700,"Cyrillic enhanced LRC");
        Check(SongLyrics.Parse("[00:05.00][00:13.33]Снова","TEST")?.Lines[1].At==13330,"Repeated LRC line");
        var estimate=SongLyrics.Parse("[00:05]Бегут огни\n[00:07]Город спит","TEST")!;
        var upload=new SongItem {Artist="@умрувмае",Name="кара (prod. Test) [НА ВСЕХ ПЛОЩАДКАХ]"};
        Check(LyricsCatalog.Query(upload)==("умрувмае","кара"),"Clean Russian announcement and credit");
        Check(LyricsCatalog.Query(upload,"𝘄𝗮𝗿𝗺 evening (slowed)","Музыкант")==("Музыкант","warm evening (slowed)"),"Use widget metadata and preserve version");
        var match=new LyricsCatalog.Candidate("умрувмае","кара",121,estimate);
        Check(LyricsCatalog.Pick([match],"умрувмае","кара",121.28)==match &&
              LyricsCatalog.Pick([match],"умрувмае","кара",138)==null &&
              LyricsCatalog.Pick([match],"канал","кара",121)==null,"Guard title, artist and duration");
        var repost=match with {Title="Огни города"};
        Check(LyricsCatalog.Pick([repost],"канал",repost.Title,121)==repost &&
              LyricsCatalog.Pick([repost,repost with {Artist="Другой"}],"канал",repost.Title,121)==null,"Avoid ambiguous reuploads");
        var folder=Path.GetFullPath("build/studioQA/karaoke-"+Guid.NewGuid());
        var w=new MainWindow(true,folder);
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"Сквозь ночь.wav");
        File.Copy("build/Проба 1.wav",file);
        string lrc=Path.ChangeExtension(file,".lrc");
        await File.WriteAllTextAsync(lrc,example);
        var song=new SongItem{Name="Сквозь ночь",Artist="音楽",Link=file,FilePath=file};
        try
        {
            w.Show();
            await Task.Delay(350);
            CheckHeader(w);
            Check(w.Volume.ActualWidth<210 && w.EqButton.Content is "音質","Short volume slider and Japanese sound button");
            Click(w.ThemeButton);Click(w.MonoTheme);
            w.MonoHex.Text="#F00012";
            w.GlowSlider.Value=0;
            Check(w.PlayButton.Effect==null && !w.BigClock.HasBloom && w.Film.IsVisible,"No glow at 0, grain is independent");
            w.GlowSlider.Value=76;
            w.GrainSlider.Value=65;
            await Task.Delay(250);
            Capture(w,"karaoke-fx");
            Click(w.MonoApply);
            await w.PlayItem(song,true);
            Click(w.PlayButton);
            await Task.Delay(200);
            Click(w.LyricsButton);
            for(int i=0;i<80 && w.LyricRows.Children.Count==0;i++) await Task.Delay(50);
            Check(w.LyricRows.Children.Count==5,"Local LRC loaded automatically");
            File.Delete(lrc);
            w.CommitSeek(w.SeekBar.ActualWidth*.64);
            await Task.Delay(430);
            Console.WriteLine($"Active: {w.ActiveLyricLine}");
            var active=(TextBlock)w.LyricRows.Children[2];
            Check(w.ActiveLyricLine==2 && active.Opacity==1 && active.Inlines.Count==1 && active.TextDecorations.Count==0 &&
                w.FindName("LyricStatus")==null && w.FindName("AiLyrics")==null,"Only full line highlighted even with word timestamps");
            Capture(w,"karaoke-mono");
            Click(w.LyricsButton);
            Click(w.LyricsButton);
            await Task.Delay(350);
            Check(w.ActiveLyricLine==2 && w.LyricRows.Children.Count==5,"Reopen lyrics from memory after deleting the LRC");
            Check(!Directory.Exists(Path.Combine(folder,"Lyrics")),"No persistent lyric cache");
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            await Task.Delay(240);
            CheckHeader(w);
            Capture(w,"karaoke-small");
            Click(w.ThemeButton);
            await Task.Delay(260);
            Check(w.GlowSlider.TranslatePoint(new Point(0,w.GlowSlider.ActualHeight),w.Root).Y<w.Root.ActualHeight,"Glow fits in compact window");
            Capture(w,"karaoke-fx-small");
            Click(w.ThemeButton);
            Click(w.EqButton);
            Check(!w.LyricPage.IsVisible && w.EqOverlay.IsVisible,"Lyrics and EQ do not overlap");
        }
        finally {w.Close();}
        await File.WriteAllTextAsync(lrc,example);
        w=new MainWindow(true,folder);
        try
        {
            w.Show();
            Check(w.GlowSlider.Value==76 && w.GrainSlider.Value==65 && w.BigClock.HasBloom,"Glow and grain survive restart");
            Click(w.ThemeButton);Click(w.ModernTheme);
            Check(w.GlowSlider.Value==50 && w.GrainSlider.Value==50,"Independent default settings");
            await w.PlayItem(song,true); Click(w.PlayButton); Click(w.LyricsButton);
            w.CommitSeek(w.SeekBar.ActualWidth*.64);
            await Task.Delay(360);
            Capture(w,"karaoke-modern");
            Check(w.ActiveLyricLine==2,"Line highlighting in EVA Modern");
            Click(w.LyricsButton);
            Click(w.ThemeButton);
            w.GlowSlider.Value=0;
            Click(w.ThemeButton);
            Click(w.RepeatButton);
            Check(w.RepeatButton.Effect==null && w.PlayButton.Effect==null,"Glow stays off after interactions");
            Click(w.ThemeButton);Click(w.MonoTheme);Click(w.MonoApply);
            await Task.Delay(260);
            Capture(w,"new-home");
        }
        finally {w.Close();}
    }

    static void CheckSurround(string folder)
    {
        Directory.CreateDirectory(folder);
        string mono=Path.Combine(folder,"mono.wav");
        using (var file=new WaveFileWriter(mono,WaveFormat.CreateIeeeFloatWaveFormat(48000,1)))
        {
            float[] tone=Enumerable.Range(0,48000).Select(i=>.2f*MathF.Sin(i*.13f)).ToArray();
            file.WriteSamples(tone,0,tone.Length);
        }
        foreach (var path in new[]{mono,"build/Проба 1.wav","build/Проба 2.mp3"})
        {
            using var clip=new LoopSource(path) { Gain=1,Repeat=true };
            var dry=new float[8192];
            var wet=new float[dry.Length];
            Check(clip.WaveFormat.Channels==2 && clip.Read(dry)==dry.Length,"Stereo device buffer for "+Path.GetFileName(path));
            if (path==mono)
                Check(clip.Seconds==1 && clip.Samples==96000 && Math.Abs(clip.Fraction-4096d/48000)<1e-8 &&
                      dry.Chunk(2).All(f=>f[0]==f[1]),"Mono duration, position and dry center");
            clip.Seek(0);
            clip.SetSpace(60);
            Check(clip.Read(wet)==wet.Length && !wet.SequenceEqual(dry) && wet.All(float.IsFinite),"Surround modifies PCM "+Path.GetExtension(path));
            clip.Seek(0);
            var replay=new float[wet.Length];
            Check(clip.Read(replay)==wet.Length && replay.SequenceEqual(wet),"Seek clears reflection history");
            clip.SetSpace(0);
            clip.Read(replay);
            clip.Seek(0);
            Check(clip.Read(replay)==dry.Length && replay.SequenceEqual(dry),"Space zero restores original samples");
        }
        string loud=Path.Combine(folder,"peaks.wav");
        using (var file=new WaveFileWriter(loud,WaveFormat.CreateIeeeFloatWaveFormat(44100,2)))
        {
            float[] pcm=Enumerable.Range(0,8192).Select(i=>i%4 is 0 or 3 ? 0.95f : -0.95f).ToArray();
            file.WriteSamples(pcm,0,pcm.Length);
        }
        using var hot=new LoopSource(loud);
        hot.SetSpace(100);
        // Compute the pre-limiter signal, including different reflection paths.
        using var room=new RustCore.Surround(44100);
        var reference=Enumerable.Range(0,4096).Select(i=>i%4 is 0 or 3 ? 0.95f : -0.95f).ToArray();
        room.Process(reference,1);
        foreach (var gain in new[]{1f,3f})
        {
            hot.Seek(0);
            hot.Gain=gain;
            float[] frames=new float[reference.Length];
            Check(hot.Read(frames)==frames.Length,"Read loud stereo test signal");
            // A linked limiter applies the same factor on both channels,
            // even after the reflections change the left/right amplitude ratio.
            float peak=frames.Max(x=>Math.Abs(x));
            float imbalance=0;
            for (int i=0;i<frames.Length;i+=2)
                imbalance=Math.Max(imbalance,Math.Abs(frames[i]*reference[i+1]-frames[i+1]*reference[i]));
            Console.WriteLine($"Surround {gain}x peak: {peak:F5}, balance error: {imbalance:E2}");
            Check(frames.All(x=>Math.Abs(x)<=.98001f) && peak>.90f && imbalance<2e-6f &&
                  frames[^1]*frames[^2]<0 && reference.Any(x=>Math.Abs(x*gain)>1),
                  "Peak limiter protects both room channels at "+gain+"x");
        }
    }

    static async Task CheckEqualizer()
    {
        string folder=Path.GetFullPath("build/studioQA/eq-"+Guid.NewGuid());
        CheckSurround(folder);
        var w=new MainWindow(true,folder);
        try
        {
            w.Show();
            await Task.Delay(260);
            Click(w.ThemeButton);Click(w.EvaTheme);
            Click(w.EqButton);
            Click(Preset(w,"ROCK"));
            await Task.Delay(280);
            Check(w.EqOverlay.IsVisible && w.EqBands.Children.Count==10 && Band(w,1).Value==4,"10 SoundCloud bands and factory curve");
            Check(Band(w,1).ActualHeight>100 && Band(w,1).Template.FindName("PART_Track",Band(w,1)) is System.Windows.Controls.Primitives.Track {Orientation:Orientation.Vertical,Thumb.ActualHeight:14},"Vertical fader track and thumb");
            Check(w.EqPresets.Children.Cast<Button>().Select(b=>(string)b.Content)
                .SequenceEqual(["FLAT","SURROUND","BASS BOOST","VOCAL","ROCK","NIGHT","CUSTOM"]),"Exact preset order");
            Check(!w.EqSpace.IsVisible && w.EqHint.IsVisible,"No SPACE control on ordinary presets");
            Capture(w,"eq-eva");
            Click(Preset(w,"SURROUND"));
            await Task.Delay(150);
            Check(w.EqSpace.IsVisible && w.SpaceSlider.Value==60 && w.SpaceSlider.ActualWidth>300 &&
                  !w.EqHint.IsVisible && w.SpaceValue.Text=="60%","Surround slider fits in footer at default 60%");
            Capture(w,"eq-eva-space");
            w.SpaceSlider.Value=0;
            Check(w.EqStatus.Text=="FLAT","Space zero uses bypass");
            w.SpaceSlider.Value=100;
            Click(w.EqReset);
            Check(w.SpaceSlider.Value==60,"Reset SPACE to default");
            Click(w.ThemeButton);Click(w.ModernTheme);
            Click(w.EqButton);Click(Preset(w,"SURROUND"));
            await Task.Delay(260);
            Capture(w,"eq-modern");
            Click(w.ThemeButton);Click(w.MonoTheme);
            w.MonoHex.Text="#ED0022"; Click(w.MonoApply);
            Click(w.EqButton);
            Click(Preset(w,"BASS BOOST"));
            Band(w,3).Value=-2.5;
            Click(Preset(w,"FLAT"));
            Check(Band(w,3).Value==0,"Flat preset");
            Click(Preset(w,"CUSTOM"));
            Check(Band(w,3).Value==-2.5 && Band(w,1).Value==5.5,"Custom curve survives preset changes");
            await Task.Delay(260);
            Capture(w,"eq-mono");
            w.Width=w.MinWidth; w.Height=w.MinHeight;
            await Task.Delay(250);
            CheckHeader(w);
            Check(Band(w,1).ActualHeight>100 && w.EqPanel.ActualWidth<=w.Root.ActualWidth,"Compact EQ layout");
            Capture(w,"eq-small");
            Click(Preset(w,"SURROUND"));
            await Task.Delay(180);
            Check(w.SpaceSlider.ActualWidth>300 && w.SpaceSlider.IsVisible,"Compact SPACE slider");
            Capture(w,"eq-small-space");
            w.SpaceSlider.Value=76;
            Click(Preset(w,"CUSTOM"));
            Check(Band(w,3).Value==-2.5,"Surround intensity leaves CUSTOM unchanged");
            Click(w.EqPower);
            Check(w.EqStatus.Text=="BYPASS","Bypass toggle");
            Click(w.EqClose);
            Check(!w.EqOverlay.IsVisible,"Panel closes");
        }
        finally { w.Close(); }
        w=new MainWindow(true,folder);
        try
        {
            w.Show();Click(w.EqButton);
            Check(w.EqStatus.Text=="BYPASS" && Band(w,3).Value==-2.5,"Saved bypass and custom gain");
            Click(Preset(w,"SURROUND"));
            Check(w.SpaceSlider.Value==76 && w.SpaceValue.Text=="76%","SPACE saved separately from preset");
            Click(Preset(w,"CUSTOM"));
            Click(w.EqPower);Click(w.EqReset);
            Check(w.EqStatus.Text=="FLAT" && Band(w,3).Value==0,"Gain reset");
            Click(Preset(w,"BASS BOOST"));
            Check(Band(w,3).Value==2,"Factory preset unmodified");
            Click(Preset(w,"SURROUND"));
            Click(w.SearchTab);
            Check(!w.EqOverlay.IsVisible,"Tabs dismiss EQ");
        }
        finally { w.Close(); }
        w=new MainWindow(true,folder);
        try
        {
            w.Show();
            var path=Path.Combine(folder,"mono.wav");
            await w.PlayItem(new SongItem {Name="mono",FilePath=path,Link=path},true);
            Click(w.EqButton);
            await Task.Delay(300);
            Check(w.EqSpace.IsVisible && w.SpaceSlider.Value==76 && w.EqStatus.Text=="LIVE" && w.IsRunning,
                  "Active surround and custom intensity survive restart on a mono file");
            Click(Preset(w,"FLAT"));
            Check(w.EqStatus.Text=="BYPASS" && !w.EqSpace.IsVisible && w.IsRunning,
                  "Local FLAT disables surround without stopping playback");
        }
        finally { w.Close(); }
    }

    static async Task CheckCloudEqualizer()
    {
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/cloud-eq-"+Guid.NewGuid()));
        try
        {
            w.Show();
            w.Volume.Percent=.01;
            var track=new SongItem{Link="https://soundcloud.com/forss/flickermood",Name="Flickermood",Artist="Forss"};
            Click(w.ThemeButton);Click(w.ModernTheme);
            Click(w.EqButton);Click(Preset(w,"ROCK"));
            await w.PlayItem(track,true);
            for (int i=0;i<150 && w.widget.Position<2;i++) await Task.Delay(250);
            Check(w.widget.Playing && w.widget.Player!.IsMuted,"Muted public SoundCloud playback");
            Check(w.widget.EqActive && w.EqStatus.Text=="LIVE" && w.Spectrum.Energy>0,"EQ applied on startup at 0.01%");
            Capture(w,"eq-live");
            w.Volume.Percent=75;
            Click(w.EqPower);
            Check(!w.widget.EqActive && w.EqStatus.Text=="BYPASS","Live bypass");
            async Task<double[]> Sample()
            {
                w.widget.Seek(12);
                for (int i=0;i<50 && (w.widget.Position<12.5 || w.widget.Position>13.5);i++) await Task.Delay(100);
                var frames=new List<float[]>();
                void Record(float[] frame)=>frames.Add((float[])frame.Clone());
                w.widget.MeterFrame+=Record;
                await Task.Delay(2300);
                w.widget.MeterFrame-=Record;
                Check(frames.Count>=10 && w.widget.Position>=14 && w.widget.Position<17,"Spectrum sampled at the same track position");
                return Enumerable.Range(0,MusicSpectrum.Count).Select(i=>frames.Average(f=>(double)f[i])).ToArray();
            }
            var clean=await Sample();
            Click(Preset(w,"FLAT"));
            Band(w,5).Value=-12;
            w.EqPreamp.Children.OfType<Grid>().SelectMany(g=>g.Children.OfType<Slider>()).Single().Value=-6;
            Click(w.EqPower);
            await Task.Delay(400);
            var filtered=await Sample();
            double mid=filtered[9]-clean[9],low=filtered[2]-clean[2];
            Console.WriteLine($"1 kHz band difference {mid:F2} dB, low band difference {low:F2} dB");
            Check(w.widget.EqActive && mid<low-4 && low is <-2 and >-10,"Real frequency cut and preamp");
            await w.widget.Player!.ExecuteScriptAsync("""
                window.measuredDelta = -1;
                window.addEventListener('message', e => {
                    if (e.origin===cloud && e.source===frame.contentWindow && Number.isFinite(e.data?.npSpaceDelta))
                        window.measuredDelta=e.data.npSpaceDelta;
                });
                """);
            Click(Preset(w,"SURROUND"));
            for(int i=0;i<60 && !w.widget.EqActive;i++) await Task.Delay(100);
            Check(w.widget.EqActive && w.EqStatus.Text=="LIVE","AudioWorklet confirmed surround during playback");
            double delta=System.Text.Json.JsonSerializer.Deserialize<double>(
                await w.widget.Player.ExecuteScriptAsync("window.measuredDelta"));
            Console.WriteLine($"SoundCloud wet-dry difference / dry RMS at 60%: {delta:F3}");
            Check(delta>0.04 && double.IsFinite(delta),"Room changes audio samples at matched gain");
            w.SpaceSlider.Value=0;
            Check(!w.widget.EqActive && w.EqStatus.Text=="FLAT","Cloud SPACE at zero bypasses processing");
            w.SpaceSlider.Value=90;
            w.Volume.Percent=300;ChooseSpeed(w,1.75);
            await Task.Delay(1100);
            Check(w.widget.Playing && w.widget.EqActive && w.widget.ActualSpeed==1.75 && w.Volume.Percent==300,"300% and 1.75x with EQ");
            Click(w.PlayButton);await Task.Delay(600);
            Check(!w.widget.Playing && !w.Sampling,"Pause with EQ");
            Click(w.PlayButton);await Task.Delay(1200);
            Check(w.widget.Playing && w.widget.EqActive,"Resume with EQ");
            w.WindowState=WindowState.Minimized;
            await Task.Delay(500);
            Check(!w.Sampling && w.widget.Playing && w.widget.EqActive,"Minimized EQ remains active without analysis");
            w.WindowState=WindowState.Normal;
            Click(w.EqClose);
            await Task.Delay(500);
            Check(w.widget.Playing && w.widget.EqActive,"Closing panel leaves playback processed");
            w.Volume.Percent=0;
            ChooseSpeed(w,1);
            foreach (string sample in new[]{"Проба 1.wav","Проба 2.mp3"})
            {
                string path=Path.GetFullPath("build/"+sample);
                await w.PlayItem(new SongItem {Name=sample, FilePath=path, Link=path},true);
                Click(w.EqButton);
                await Task.Delay(250);
                Check(w.EqSource.Text=="LOCAL  /  FX" && w.EqStatus.Text=="LIVE" && !w.widget.EqActive && !w.widget.Loaded &&
                    w.current?.FilePath==path && w.SpaceSlider.Value==90,"Local surround "+Path.GetExtension(sample));
                Click(w.EqPower);
                Check(w.EqStatus.Text=="BYPASS","Local bypass");
                Click(w.EqPower);
                Click(Preset(w,"ROCK"));
                Check(w.EqStatus.Text=="BYPASS","Cloud filter presets leave local audio alone");
                Click(Preset(w,"SURROUND"));
                Click(w.EqClose);
            }
            w.Volume.Percent=55;
            await w.PlayItem(track,true);
            for (int i=0;i<150 && w.widget.Position<1;i++) await Task.Delay(250);
            Check(w.widget.EqActive && w.widget.Playing,"EQ restored after changing sources with panel closed");
            Click(w.EqButton);
            await w.widget.Player!.ExecuteScriptAsync("notify('noEq',eqRevision)");
            await Task.Delay(250);
            Check(w.widget.Playing && w.EqStatus.Text=="EQ UNAVAILABLE","Unconfirmed processing indicated while audio continues");
            Click(Preset(w,"FLAT"));
            await Task.Delay(150);
            Check(w.widget.Playing && w.EqStatus.Text=="FLAT" && !w.widget.EqActive,"Return to flat during playback");
        }
        finally { w.Close(); }
    }

    static async Task CheckThemes()
    {
        string folder=Path.GetFullPath("build/studioQA/themes-"+Guid.NewGuid());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"appearance.txt"),"Classic");
        var w=new MainWindow(true,folder);
        Color Accent()=>((SolidColorBrush)w.FindResource("Accent")).Color;
        // Compare an actual corner of the translucent layer, isolated from the
        // moving clock and scopes. A shifted texture must still cover this area.
        int[] FilmPixels()
        {
            const int size=64;
            var target=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
            target.Render(w.FilmLayer);
            var pixels=new int[size*size];
            target.CopyPixels(pixels,size*4,0);
            return pixels;
        }
        async Task MovingGrain(string state)
        {
            var sample=FilmPixels();
            await Task.Delay(180);
            var next=FilmPixels();
            int changed=sample.Zip(next,(a,b)=>a!=b).Count(x=>x);
            Check(w.GrainOffset.HasAnimatedProperties && changed>sample.Length/3,
                $"Visible grain changes {state} ({changed}/{sample.Length} pixels)");
        }
        async Task Heart()
        {
            var item=new SongItem{Link="https://soundcloud.com/forss/flickermood"};
            w.NowLike.DataContext=item;
            await Dispatcher.Yield(DispatcherPriority.Background);
            var icon=(System.Windows.Shapes.Path)w.NowLike.Template.FindName("heart",w.NowLike);
            Check(icon.Fill==null && icon.Stroke!=null,"Unliked heart is outlined");
            item.IsLiked=true;
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(icon.Stroke==null && icon.Fill==w.FindResource("Liked"),"Confirmed heart is solid");
            item.IsLiked=false;
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        try
        {
            w.Show();
            await Task.Delay(420);
            Check(w.ModernCheck.Visibility==Visibility.Visible && Accent()==Color.FromRgb(213,180,101) && w.ScopeTitle.Text=="同調波形","Legacy selection opens EVA Modern");
            w.Volume.Percent=26;
            await Heart();
            Check(w.Film.IsVisible && !w.Film.IsHitTestVisible && w.Film.Background is ImageBrush { IsFrozen:true } &&
                w.BigClock.HasBloom && w.Digital.HasBloom && w.PulseTop.Effect!=null,"Modern film, clock and source bloom");
            var grain=w.Film.Background;
            Check(w.GrainSlider.Value==50 && w.Film.Opacity==.5 && w.GrainValue.Text=="50%","Legacy profiles keep the old grain strength");
            await MovingGrain("on idle Modern");
            CheckHeader(w);
            Capture(w,"eva-modern");
            Click(w.ThemeButton);
            w.GrainSlider.Value=0;
            await Task.Delay(180);
            Check(!w.Film.IsVisible && !w.GrainOffset.HasAnimatedProperties && w.Vignette.IsVisible &&
                w.BigClock.HasBloom && w.GrainValue.Text=="0%","Zero disables only the grain and its animation");
            w.GrainSlider.Value=100;
            Check(w.Film.Opacity==1 && w.Film.Background==grain && w.GrainValue.Text=="100%","Full intensity reuses the texture");
            await MovingGrain("at full intensity");
            w.GrainSlider.Value=72;
            Capture(w,"grain-modern");
            Click(w.MonoTheme);
            Check(w.GrainSlider.Value==50,"Mono has an independent default");
            w.MonoHex.Text="#abc";
            Check(Accent()==Color.FromRgb(170,187,204),"Short HEX preview");
            Check(w.PlayButton.Effect is System.Windows.Media.Effects.DropShadowEffect glow &&
                glow.Color==Accent() && glow.ShadowDepth==0,"Play button glow matches Mono accent");
            w.MonoHex.Text="#gh";
            Check(!w.MonoApply.IsEnabled && Accent()==Color.FromRgb(170,187,204),"Invalid HEX rejected");
            w.MonoHex.Text="fafafa";
            Click(w.MonoApply);
            await Task.Delay(260);
            await Heart();
            Check(w.Film.IsVisible && w.Film.Background==grain && w.BigClock.HasBloom,"Mono reuses the grain texture and uses bloom");
            await MovingGrain("on idle Mono");
            Capture(w,"eva-mono");
            Click(w.ThemeButton);
            w.MonoHex.Text="#51E5C6";
            w.GrainSlider.Value=32;
            await Task.Delay(260);
            Capture(w,"eva-hex");
            Click(w.MonoApply);
            await Task.Delay(210);
            Capture(w,"eva-color");
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            ChooseSpeed(w,1.75);
            w.Volume.Percent=.01;
            await Task.Delay(320);
            Capture(w,"eva-narrow");
            CheckHeader(w);
            Click(w.ThemeButton);
            await Task.Delay(180);
            Check(w.MonoHex.IsVisible && w.MonoHex.TranslatePoint(new Point(),w.Root).Y<w.Root.ActualHeight/2,
                "Color editor opens under the compact header");
            Check(w.GrainSlider.IsVisible && w.GrainSlider.ActualWidth>200 &&
                w.GrainSlider.TranslatePoint(new Point(0,w.GrainSlider.ActualHeight),w.Root).Y<w.Root.ActualHeight,
                "Grain slider fits below the HEX editor in the smallest window");
            Capture(w,"grain-mono-small");
            Click(w.SearchTab);
            Check(!w.ThemePicker.IsVisible && w.tab=="Search","Top navigation dismisses the appearance menu");
            Check(w.Percent.ActualWidth>=w.Percent.DesiredSize.Width-w.Percent.Margin.Left-1 && w.Volume.ActualWidth>50,"Narrow volume control");
        }
        finally { w.Close(); }
        w=new MainWindow(true,folder);
        try
        {
            w.Show();await Task.Delay(250);
            Check(w.MonoCheck.Visibility==Visibility.Visible && Accent()==Color.FromRgb(81,229,198),"Mono HEX restored");
            Click(w.ThemeButton);
            w.MonoHex.Text="#123";Click(w.MonoApply);
            await Task.Delay(200);
            Capture(w,"eva-ink");
            await w.AddFiles(["build/Проба 1.wav"]);
            await w.ShowTab("Home");
            await Task.Delay(250);
            Click(w.PlayButton);
            await Task.Delay(160);
            Check(!w.IsRunning,"Playback paused during FX test");
            Click(w.ThemeButton);w.MonoHex.Text="#F00012";Click(w.MonoApply);
            Check(w.LikesSource.Effect==null && w.LikesLabel.Effect==null,"Center likes button and label stay free of glow");
            Check(w.Percent.Effect==null,"Volume percentage stays free of glow");
            w.CommitSeek(.42*w.SeekBar.ActualWidth);
            await Task.Delay(150);
            var seekTrack=(System.Windows.Controls.Primitives.Track)w.SeekBar.Template.FindName("PART_Track",w.SeekBar);
            Check(seekTrack.Thumb.Effect is System.Windows.Media.Effects.DropShadowEffect thumbGlow &&
                thumbGlow.Color==Accent(),"Seek thumb uses the current accent");
            Capture(w,"paused-glow");
            await MovingGrain("with playback paused");
            await w.ShowTab("Search");
            await Task.Delay(220);
            await MovingGrain("in search");
            w.WindowState=WindowState.Minimized;
            await Task.Delay(160);
            Check(!w.GrainOffset.HasAnimatedProperties,"Grain stops while minimized");
            w.WindowState=WindowState.Normal;
            await w.ShowTab("Home");
            await Task.Delay(250);
            await MovingGrain("after restoring the window");
            Check(w.GrainSlider.Value==32 && w.Film.Opacity==.32,"Mono strength survives restart and minimize");
            Click(w.ThemeButton);Click(w.ModernTheme);
            Check(w.GrainSlider.Value==72,"Modern strength survives theme changes and restart");
            Click(w.ThemeButton);Click(w.EvaTheme);
            await Task.Delay(200);
            Check(w.FullScope.IsVisible && Accent()==Color.FromRgb(240,135,36),"EVA Original restored");
            await Heart();
            Check(!w.Film.IsVisible && !w.GrainOffset.HasAnimatedProperties && !w.BigClock.HasBloom && !w.Digital.HasBloom && w.PulseTop.Effect==null,"Original excludes film and clock bloom");
            Capture(w,"eva-original");
            Click(w.ThemeButton);
            w.GrainSlider.Value=20;
            await Task.Delay(260);
            Check(w.Film.IsVisible && !w.Vignette.IsVisible && !w.BigClock.HasBloom,"Original can opt into grain alone");
            Capture(w,"grain-original");
        }
        finally { w.Close(); }
        w=new MainWindow(true,folder);
        try
        {
            w.Show();
            Check(w.GrainSlider.Value==20,"Closing the app with the picker open preserves grain");
            Click(w.ThemeButton);
            w.GrainSlider.Value=0;
            Click(w.ThemeButton);
            Check(!w.FilmLayer.IsVisible && !w.GrainOffset.HasAnimatedProperties,"Original at zero skips the entire overlay");
        }
        finally { w.Close(); }
    }

    static async Task CheckTempo()
    {
        foreach (var file in new[]{"build/Проба 1.wav","build/Проба 2.mp3"})
        foreach (var speed in new[]{.5,1.25,2})
        {
            using var clip=new LoopSource(file) { Gain=1, Repeat=false };
            clip.SetSpeed(speed);
            var data=new float[1024*clip.WaveFormat.Channels];
            long total=0;
            int n;
            while ((n=clip.Read(data))>0 && total<clip.Samples*4) total+=n;
            double playbackSpeed=(double)clip.Samples/total;
            Console.WriteLine($"{Path.GetExtension(file)} speed {speed:F2} -> {playbackSpeed:F3}");
            Check(Math.Abs(playbackSpeed-speed)<.07, "Stretched duration");
            clip.Seek(.3);
            Check(Math.Abs(clip.Fraction-.3)<.001 && clip.Read(data)>0,"Seek flushes previous audio");
            clip.SetSpeed(1);
            Check(clip.Read(data)>0,"Can return to 1x");
        }
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/tempo-"+Guid.NewGuid()));
        w.Show();
        try
        {
            await w.AddFiles(["build/Проба 1.wav","build/Проба 2.mp3","build/Тишина.wav"]);
            await w.ShowTab("Home");
            w.Volume.Percent=.01;
            await Task.Delay(750);
            Check(w.Spectrum.Energy>.4 && w.Spectrum.Levels[2]==w.Spectrum.Energy,"440 Hz WAV detected at 0.01%");
            Click(w.PlayButton);
            await Task.Delay(110);
            Check(w.Spectrum.Energy>0 && w.Spectrum.Energy<.85 && !w.Sampling, "Pause fades the meter");
            await Task.Delay(700);
            Console.WriteLine($"Local pause {w.IsRunning} {w.Sampling} {w.Spectrum.Energy:F4}");
            Check(w.Spectrum.Energy==0,"Pause fades completely");
            w.CommitSeek(.7*w.SeekBar.ActualWidth);
            Check(!w.IsRunning && Math.Abs(w.SeekBar.Value-.7)<.015,"Paused WAV seeks on a single click");
            Check(w.BigClock.Digits is >102 and <124 && w.ClockLabel.Text=="経過時間","Elapsed timer follows paused seek");
            Click(w.LocalTime);
            Click(w.TrackTime);
            Check(w.BigClock.Digits is >102 and <124,"Clock returns to elapsed time");
            w.Volume.Percent=0;
            ChooseSpeed(w,1.5);
            Click(w.PlayButton);
            await Task.Delay(450);
            Check(w.Spectrum.Energy>.3 && w.IsRunning, "Stretched WAV remains live before gain");
            w.WindowState=WindowState.Minimized;
            await Task.Delay(250);
            Check(!w.Sampling && w.Spectrum.Frames==0 && w.IsRunning,"Local analysis stops when minimized");
            w.WindowState=WindowState.Normal;
            await w.PlayItem(w.Upcoming.Items.Cast<SongItem>().First(),false);
            await Task.Delay(720);
            Console.WriteLine($"MP3 after restore: running={w.IsRunning}, suspended={w.VisualsSuspended}, sampling={w.Sampling}, frames={w.Spectrum.Frames}, energy={w.Spectrum.Energy:F2}, speed={w.Speed:F2}");
            Check(w.Spectrum.Energy>.3 && w.Speed==1.5,"MP3 spectrum and speed persist across tracks");
            await w.PlayItem(w.Upcoming.Items.Cast<SongItem>().First(),false);
            await Task.Delay(850);
            Console.WriteLine($"Silence: running={w.IsRunning}, suspended={w.VisualsSuspended}, sampling={w.Sampling}, frames={w.Spectrum.Frames}, energy={w.Spectrum.Energy:F2}");
            Check(w.Spectrum.Energy==0 && w.Spectrum.Beat==0 && w.Spectrum.Frames>0,"Silent file does not create fake animation");
            w.Volume.Percent=200;
            Check(w.Percent.Foreground==w.FindResource("Accent"),"200 percent normal accent");
            w.Volume.Percent=220;
            Check(w.Percent.Foreground==w.FindResource("VolumeWarning"),"220 percent red");
            w.Width=w.MinWidth; w.Height=w.MinHeight;
            Click(w.SpeedButton);
            await Task.Delay(440);
            Capture(w,"tempo-small");
            Click(w.SpeedChoices.Children.Cast<Button>().Single(b=>(double)b.Tag==1));
            Click(w.ThemeButton); Click(w.ModernTheme);
            Check(w.Percent.Foreground==w.FindResource("VolumeWarning"),"Modern warning color");
            await Task.Delay(200);
            Capture(w,"tempo-modern-small");
            w.Volume.Percent=0;
        }
        finally { w.Close(); }
    }


    static async Task CheckPreload()
    {
        string folder=Path.GetFullPath("build/studioQA/preload-"+Guid.NewGuid());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"collection.txt"),"forss");
        var w=new MainWindow(true,folder);
        w.Show();
        try
        {
            w.StartPreload();
            for(int i=0;i<130 && !w.cache.TryGetValue("/forss/likes",out _);i++) await Task.Delay(250);
            Check(w.tab=="Home" && w.cache.TryGetValue("/forss/likes",out var liked) && liked.Count>0,
                "Public likes preloaded without leaving Home");
            Click(w.LikesSource);
            for(int i=0;i<20 && w.rows.Count==0;i++) await Task.Delay(100);
            Check(w.rows.Count>0 && w.tab=="Likes", "Cached likes open without a second network request");
        }
        finally { w.Close(); }
    }

    static async Task CheckMedia()
    {
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/media-"+Guid.NewGuid())) { TestMedia = true };
        w.Show();
        try
        {
            string path=Path.GetFullPath("build/Проба 1.wav");
            var file=new SongItem { Name="Test tone", FilePath=path, Link=path };
            await w.PlayItem(file,true);
            await Task.Delay(1500);
            Check(w.Transport?.IsEnabled==true && w.Transport.PlaybackStatus==Windows.Media.MediaPlaybackStatus.Playing &&
                w.Transport.DisplayUpdater.MusicProperties.Title=="Test tone", "Windows media controls for WAV");
            Check(w.MixerLinked, "WASAPI session linked to the Windows mixer");
            Click(w.PlayButton);
            Check(w.Transport!.PlaybackStatus==Windows.Media.MediaPlaybackStatus.Paused, "Windows shows pause");
            var a=new SongItem{Link="https://soundcloud.com/forss/flickermood",Name="Flickermood",Artist="Forss"};
            w.rows=[a,file];
            await w.PlayItem(a,true);
            for(int i=0;i<140 && w.widget.Position<1;i++) await Task.Delay(250);
            await Task.Delay(2800);
            Check(w.widget.Playing && w.Transport.DisplayUpdater.MusicProperties.Title==a.Name &&
                w.Transport.DisplayUpdater.MusicProperties.Artist==a.Artist, "SoundCloud metadata in Windows");
            // A muted WebView may not open a Windows audio session. The test
            // widget is at zero gain. Verify that before enabling its audio path.
            if (!w.MixerLinked && await w.widget.Player!.ExecuteScriptAsync("volume===0")== "true")
            {
                w.widget.Player.IsMuted=false;
                Click(w.PlayButton);
                await Task.Delay(500);
                Click(w.PlayButton);
                await Task.Delay(3200);
                w.widget.Player.IsMuted=true;
            }
            Check(w.MixerLinked, "WebView2 session linked to the Windows mixer");
            w.WindowState=WindowState.Minimized;
            await Task.Delay(2500);
            double position=w.widget.Position;
            await Task.Delay(3100);
            Check(w.widget.Position-position>1.3, "Playback keeps advancing when hidden");
            w.widget.Seek(w.widget.Duration-3);
            for (int i=0;i<55 && w.current==a;i++) await Task.Delay(250);
            Check(w.current==file,"Queue advances while minimized");
        }
        finally { w.Close(); }
    }

    static async Task CheckSignal()
    {
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/meter-"+Guid.NewGuid()));
        w.Show();
        try
        {
            w.Volume.Percent=.01;
            Click(w.SearchTab);
            w.Query.Text="Flickermood";
            Click(w.SearchButton);
            for(int i=0;i<180 && w.rows.Count==0;i++) await Task.Delay(250);
            var track=w.rows.First(t=>t.Link=="https://soundcloud.com/forss/flickermood");
            await w.PlayItem(track,true);
            await w.ShowTab("Home");
            for(int i=0;i<150 && w.widget.Position<2;i++) await Task.Delay(250);
            Check(w.widget.Playing && w.widget.Player!.IsMuted, "Live widget plays in isolation");
            Console.WriteLine($"Quiet SC: {w.Spectrum.Frames} frames, {w.Spectrum.Energy:F2} energy");
            Capture(w,"reactive-quiet");
            var quiet=w.Spectrum.Frames>1 && w.Spectrum.Energy>0;
            ChooseSpeed(w,1.75);
            await Task.Delay(900);
            var position=w.widget.Position;
            int elapsed=w.BigClock.Digits;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(4000);
            double rate=(w.widget.Position-position)/watch.Elapsed.TotalSeconds;
            Console.WriteLine($"Cloud rate: {w.widget.ActualSpeed:F2} actual time ratio {rate:F2}");
            Check(w.BigClock.Digits>elapsed,"Cloud timer counts forward at selected speed");
            w.Volume.Percent=220;
            await Task.Delay(6000);
            Capture(w,"reactive-cloud");
            Click(w.SpeedButton);
            await Task.Delay(340);
            Capture(w,"speed-picker");
            Click(w.SpeedChoices.Children.Cast<Button>().Single(b=>(double)b.Tag==1.75));
            Check(w.Spectrum.Energy>0,"Live spectrum at 220%");
            Check(quiet,"Live spectrum at 0.01%");
            Check(w.widget.ActualSpeed==1.75 && rate>1.3 && rate<2.2,"Cloud speed changes the real playback position");
            ChooseSpeed(w,1);
            w.CommitSeek(.42*w.SeekBar.ActualWidth);
            await Task.Delay(1300);
            Check(w.widget.Playing && Math.Abs(w.widget.Position/w.widget.Duration-.42)<.04,"Click seeks on SoundCloud");
            w.WindowState=WindowState.Minimized;
            await Task.Delay(1200);
            Check(!w.Sampling && w.Spectrum.Frames==0 && w.widget.Playing,"Minimized cloud stops analysis, keeps music");
            w.WindowState=WindowState.Normal;
            await Task.Delay(1000);
            Check(w.Spectrum.Energy>0,"Restored cloud spectrum");
            Click(w.PlayButton);
            await Task.Delay(950);
            Console.WriteLine($"Cloud pause {w.widget.Playing} {w.Sampling} {w.Spectrum.Energy:F4}");
            Check(!w.widget.Playing && !w.Sampling && w.Spectrum.Energy==0,"Paused cloud fades to zero");
            w.CommitSeek(.60*w.SeekBar.ActualWidth);
            await Task.Delay(900);
            Check(!w.widget.Playing && Math.Abs(w.widget.Position/w.widget.Duration-.6)<.04,"Seek maintains paused state");
        }
        finally { w.Close(); }
    }

    static async Task CheckWeather()
    {
        var fixture=new Dictionary<string,decimal?[]> { ["time"]=[3600,7200,10800] };
        for (int n=0;n<40;n++)
        {
            string key=n==0 ? "" : "_member"+n.ToString("00");
            fixture["rain"+key]=[2,n<10 ? .1m : 0,0];
            fixture["snowfall"+key]=[0,n<30 ? .07m : 0,0];
        }
        var sample=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {hourly=fixture});
        var forecast=MoscowWeather.ParseChances(sample,DateTimeOffset.FromUnixTimeSeconds(4900));
        Check(forecast is {Snow:75,Rain:25} && forecast.Until.ToUnixTimeSeconds()==7200,
            "Separate snow and rain probabilities use the hour ending at the next boundary");
        Check(MoscowWeather.ParseChances(sample,DateTimeOffset.FromUnixTimeSeconds(12500))==null,
            "Expired forecast is not shown as zero");
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/weather-"+Guid.NewGuid()));
        w.Show();
        try
        {
            w.InitializeWeather();
            for(int i=0;i<120 && w.RainCell.ToolTip==null;i++) await Task.Delay(100);
            Check(w.MoscowTemperature.Text!="—°C" && w.SnowChance.Text!="—%" && w.RainChance.Text!="—%",
                "Automatic live Moscow conditions and precipitation from Open-Meteo");
            await Task.Delay(480);
            Capture(w,"weather-home");
            Check(w.EvaSpeed.IsVisible,"EVA speed indicator");
            w.Width=w.MinWidth;
            await Task.Delay(280);
            Capture(w,"weather-narrow");
            Check(w.WeatherCell.IsVisible && w.RainCell.IsVisible && w.SnowCell.IsVisible &&
                w.RainCell.TranslatePoint(new Point(),w).X < w.SnowCell.TranslatePoint(new Point(),w).X,
                "Weather stays visible with rain before snow at minimum width");
            w.ShowWeather(null,null);
            Check(w.MoscowTemperature.Text=="—°C" && w.RainChance.Text=="—%" && w.SnowChance.Text=="—%","Weather offline state");
            Click(w.ThemeButton);Click(w.ModernTheme);
            Check(w.EvaSpeed.IsVisible && w.WeatherCell.IsVisible,"Modern keeps EVA weather and speed control");
        }
        finally { w.Close(); }
    }

    static async Task CheckWaveMotion()
    {
        var w=new MainWindow(true,Path.GetFullPath("build/studioQA/motion-"+Guid.NewGuid()));
        w.Show();
        try
        {
            await Task.Delay(500);
            var scope=w.FullScope;
            var viewport=(ContainerVisual)VisualTreeHelper.GetChild(scope,0);
            var layer=(DrawingVisual)viewport.Children[0];
            var shift=(TranslateTransform)layer.Transform;
            double x=shift.X;
            await Task.Delay(350);
            Check(shift.X>x,"Wave moves right in dashboard view");
            Click(w.PhaseMode);
            await Task.Delay(400);
            x=shift.X;
            double period=layer.ContentBounds.Width-scope.ActualWidth;
            double distance=0;
            int wraps=0;
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            while(elapsed.Elapsed.TotalSeconds<18)
            {
                await Task.Delay(120);
                double next=shift.X,step=next-x;
                if (step < -period/2) { wraps++; step+=period; }
                if (step<-.01 || layer.Transform.Value.M22!=1 ||
                    next>0 || layer.ContentBounds.Right+next<scope.ActualWidth)
                    throw new Exception("Wave reversed, deformed or left the display uncovered");
                distance+=step;
                x=next;
            }
            Check(wraps>=1 && distance>period,"Expanded wave travels right across a complete loop");
            scope.Animate(false);
            double paused=shift.X;
            await Task.Delay(250);
            Check(Math.Abs(shift.X-paused)<.01,"Pause freezes the current phase");
            scope.Animate(true);
            await Task.Delay(300);
            double advance=shift.X-paused;
            if (advance < -period/2) advance+=period;
            Check(advance>0 && advance<period*.15,"Resume continues from the same phase");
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
        Check(w.CollectionTabs.Children.Cast<Button>().SequenceEqual(new[]{w.LikesTab,w.DailyTab,w.WeeklyTab,w.SetsTab,w.FilesTab}),
            "Library tabs follow Likes, Daily, Weekly, Playlists, Files");
        Check(w.LikesLabel.Text=="愛聴曲" && w.FindName("BeatHatch")==null && w.SourcePaths.IsVisible &&
              w.PulseTop.RenderTransform.HasAnimatedProperties, "Japanese likes button, active source routing, no redundant header");
        Click(w.DailySource);
        Check(w.tab=="Daily","Daily Drops opens from the left node");
        Click(w.HomeTab);
        Click(w.WeeklySource);
        Check(w.tab=="Weekly","Weekly Wave opens from the right node");
        Click(w.HomeTab);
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
        Click(w.ModernTheme);
        Check(w.AccentLine.IsVisible && w.ModernCheck.Visibility==Visibility.Visible,"Modern keeps EVA graphics");
        await Task.Delay(150);
        Capture(w,"modern");
        w.Close();
        w = new MainWindow(true, profile);
        w.Show();
        await Task.Delay(230);
        Check(w.ModernCheck.Visibility==Visibility.Visible, "Theme survives restart");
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
        Check(w.SourcePaths.IsVisible && w.ToggleUpcoming.IsVisible,"Sources stay accessible during playback");
        Check(w.SourceTitle.Text=="音源選択" && w.ToggleUpcoming.Content as string=="次曲","Japanese source header");
        Click(w.ToggleUpcoming);
        Check(w.Upcoming.IsVisible && !w.SourcePaths.IsVisible,"Upcoming list is still available");
        Check(w.SourceTitle.Text=="次曲" && w.ToggleUpcoming.Content as string=="音源選択","Japanese upcoming header");
        Capture(w,"eva-upcoming");
        Click(w.ToggleUpcoming);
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
        Click(w.ModernTheme);
        await Task.Delay(240);
        Capture(w,"modern-playing");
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
        track!.LikePending=true;
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(new[]{heart,w.NowLike}.All(b=>!b.IsEnabled &&
            b.Template.FindName("heart",b) is System.Windows.Shapes.Path { IsVisible:true, Stroke:not null, Fill:null }),
            "Row and transport hearts stay visible while another click is disabled");
        track.LikePending=false;
        await Dispatcher.Yield(DispatcherPriority.Background);
        Click(heart);
        for(int i=0;i<145 && track!.LikePending;i++) await Task.Delay(250);
        Check(w.LikeLogin.IsVisible && w.LikeLogin.Tag==track && w.widget.Playing && !track!.IsLiked && !track.LikePending,
            "Real signed-out page asks to log in and row heart does not trigger pause");
        w.OfferRetry(track!,true,"Test retry");
        Check(w.RetryLike.IsVisible && w.RetryLike.Content.ToString()=="再試行" && !w.LikeLogin.IsVisible,"Retry is inside the player");
        int windows=Application.Current.Windows.Count;
        Click(w.RetryLike);
        for(int i=0;i<155 && track!.LikePending;i++) await Task.Delay(250);
        Check(w.LikeLogin.IsVisible && w.LikeLogin.Tag==track && w.widget.Playing && !track!.IsLiked &&
              Application.Current.Windows.Count==windows, "Retry never opens a track window or marks an unconfirmed heart");
        w.Banner.Visibility = Visibility.Collapsed;
        await CheckLikeControl(w);
        w.cache.Remove("/you/likes");
        w.ConfirmLike(track!,true);
        Check(w.cache.TryGetValue("/you/likes",out var added) && added.Single().Link==track!.Link,"First confirmed like appears even before loading the library");
        var stale=new List<SongItem>();
        w.MergeRecentLikes(stale,true);
        Check(stale.Count==1 && stale[0].Link==track!.Link,"Confirmed like survives a stale collection response");
        await Task.Delay(100);
        Check(w.NowLike.ToolTip.ToString()!.Contains("削除") && track!.IsLiked, "Heart updates after confirmation");
        var activeHeart=(System.Windows.Shapes.Path)w.NowLike.Template.FindName("heart",w.NowLike);
        Check(activeHeart.Stroke==null && activeHeart.Fill is SolidColorBrush brush && brush.Color==Color.FromRgb(255,85,0),
            "Active heart has the solid SoundCloud orange fill");
        Check(w.Volume.Limit == 300 && w.Volume.Percent == 300 &&
            await web.ExecuteScriptAsync("boostReady && !disabled && volume===300") == "true",
            "SoundCloud output processor active at 300%");
        w.ConfirmLike(track!,false);
        Check(w.cache.TryGetValue("/you/likes",out var removed) && removed.Count==0,"Unlike clears preloaded likes");
        w.MergeRecentLikes(stale,true);
        Check(stale.Count==0,"Confirmed unlike survives a stale collection response");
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
        Click(w.ThemeButton); Click(w.ModernTheme);
        await Task.Delay(250);
        Capture(w,"cloud-modern");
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
            doc.querySelector('header').innerHTML='<div class="userNav"></div><button hidden class="loginButton"></button>';
            target.setAttribute('aria-pressed','true');
            if (call(true)!=='liked' || call(null)!=='liked')return false;
            target.className='';
            target.setAttribute('aria-label','Unlike');
            target.removeAttribute('aria-pressed');
            if(call(null)!=='liked')return false;
            target.setAttribute('aria-label','Like');
            if(call(null)!=='clear')return false;
            target.disabled=true;
            if(call(true)!=='disabled')return false;
            target.disabled=false;
            doc.querySelector('header').innerHTML='<button class="header__moreButton"></button>';
            if(call(true)!=='wait'||action(doc,point,point.pathname,null,true)!=='clear')return false;
            const search={origin:point.origin,pathname:'/search/sounds'};
            const card=path=>'<div class="sound"><a class="soundTitle__title" href="https://soundcloud.com'+path+'">Same title</a><div class="soundActions"><button class="sc-button-like"></button></div></div>';
            doc.body.insertAdjacentHTML('beforeend',card('/other/song')+card(point.pathname));
            const cards=doc.querySelectorAll('.sound button');
            cards[0].onclick=()=>other++;
            let matched=0;
            cards[1].onclick=()=>{matched++;cards[1].setAttribute('aria-pressed','true')};
            const fromSearch=()=>action(doc,search,point.pathname,true,true,true);
            if(fromSearch()!=='sent'||fromSearch()!=='liked'||matched!==1)return false;
            doc.body.insertAdjacentHTML('beforeend',card(point.pathname));
            if(fromSearch()!=='wait')return false;
            doc.querySelector('header').innerHTML='<button class="loginButton"></button>';
            return call(true)==='login' && fromSearch()==='login' && main===2 && other===0;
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
