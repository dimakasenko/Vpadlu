using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NaPovtore;

public partial class MainWindow
{
    // Sample alongside WPF composition. Background-priority work can be
    // starved while several windows are rendering or after a restore.
    readonly DispatcherTimer frame = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly DispatcherTimer wallClock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    bool showLocalTime;
    bool Motion => eva && SystemParameters.ClientAreaAnimation && !VisualsSuspended && !closed;
    Brush Paint(string key) => (Brush)FindResource(key);

    void InitializeAppearance()
    {
        ReadAppearance();
        widget.MeterFrame = bands => Spectrum.Accept(bands);
        frame.Tick += (_, _) => RenderScopes();
        wallClock.Tick += (_, _) => UpdateClockFace();
        Closed += (_, _) => { frame.Stop(); wallClock.Stop(); UpdateMotion(); };
        IsVisibleChanged += (_, _) => UpdateMotion();
        LargeScope.IsVisibleChanged += (_, _) => UpdateMotion();
        Digital.IsVisibleChanged += (_, _) => UpdateMotion();
        FullScope.IsVisibleChanged += (_, _) => UpdateMotion();
        Meters.IsVisibleChanged += (_, _) => UpdateMotion();
        Traces.IsVisibleChanged += (_, _) => UpdateMotion();
        AddHandler(Button.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(PressEffect), true);
        Root.SizeChanged += (_,_) => AdaptMonitor();
        Loaded += (_,_) =>
        {
            if (!Motion) return;
            foreach (var (panel,delay) in new (UIElement,int)[]{(TrackModule,0),(PhasePanel,65),(LevelPanel,125),(HistoryPanel,180),(SourcePanel,220)})
            {
                var fade = new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
                fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,TimeSpan.Zero));
                fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,TimeSpan.FromMilliseconds(delay)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,TimeSpan.FromMilliseconds(delay+170)));
                panel.BeginAnimation(OpacityProperty,fade);
            }
        };
        LoadPalette();
    }

    void RefreshTheme()
    {
        SetNav();
        if (tab != "Home") TitleText.Text=detailTitle ?? Label(tab);
        EmptyTitle.Text=Local(EmptyTitle.Text);
        EmptyText.Text=Local(EmptyText.Text);
        EmptyAction.Content=Local(EmptyAction.Content?.ToString() ?? "");
        More.Content=Local(More.Content?.ToString() ?? "");
        Message.Text=Local(Message.Text);
        MuteButton.ToolTip=Local(Volume.Percent==0?"Включить звук":"Выключить звук");
        PlayAllText.Text=Local(PlayAllText.Text);
        if (tab=="Files") Sub.Text=files.Count==0?Local("MP3 и WAV"):Local("На компьютере")+"   ·   "+files.Count;
        if (tab=="Wave" && InWave) WaveRows();
        UpdateButtons();
        ConfigureVolume(Volume.Limit > 100);
        RefreshVolumeColor();
    }

    void AdaptMonitor()
    {
        if (MonitorSpace == null) return;
        MonitorSpace.Visibility = eva && tab!="Home" && Root.ActualWidth>=867 ? Visibility.Visible : Visibility.Collapsed;
        UpdateMotion();
    }

    void ResizeInstruments(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height<370;
        Gauges.Visibility = Telemetry.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateUpcoming();
    }

    void UpdateUpcoming()
    {
        int position = current == null ? -1 : queue.IndexOf(current);
        int count = Instruments.ActualHeight < 285 ? 2 : 3;
        Upcoming.Tag = Instruments.ActualHeight >= 399 ? "Detailed" : null;
        var following = queue.Skip(position+1).Where(t=>wave==null || !wave.Mix.Unavailable.Contains(t.Link)).Take(count).ToArray();
        if (Upcoming.ItemsSource is SongItem[] existing && existing.SequenceEqual(following)) return;
        Upcoming.ItemsSource = following;
        ToggleUpcoming.Visibility=following.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        if (following.Length==0) ShowUpcoming(false);
    }

    void ToggleSource(object sender,RoutedEventArgs e) => ShowUpcoming(Upcoming.Visibility!=Visibility.Visible);

    void ResizeSourcePanel(object sender,SizeChangedEventArgs e)
    {
        var (w,h)=(e.NewSize.Width,e.NewSize.Height);
        bool compact=h<163 || w<330;
        SourceHeader.Height=new GridLength(compact ? 26 : 32);
        SourceTitle.FontSize=w<280 ? 12 : 14;
        RandomNote.Visibility=DailyNote.Visibility=WeeklyNote.Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
        LikesLabel.FontSize=compact ? 23 : 19;
        DailySource.FontSize=WeeklySource.FontSize=compact ? 24 : 22;
        bool wide=compact && w>2.25*(h-35);
        SourcePaths.Stretch=wide ? Stretch.Fill : Stretch.Uniform;
        SourcePaths.MaxWidth=wide ? Math.Max(1,3.05*(h-35)) : double.PositiveInfinity;
    }

    void ShowUpcoming(bool show)
    {
        Upcoming.Visibility=show ? Visibility.Visible : Visibility.Collapsed;
        SourcePaths.Visibility=show ? Visibility.Collapsed : Visibility.Visible;
        SourceTitle.SetResourceReference(TextBlock.TextProperty,show ? "Next" : "Add");
        ToggleUpcoming.SetResourceReference(Button.ContentProperty,show ? "Add" : "Next");
    }

    async void RandomTrack(object sender,RoutedEventArgs e)
    {
        if (InWave) { await MoveWave(1); return; }
        await ShowTab("Wave",true);
        if (!closed && tab=="Wave" && InWave) await ShowTab("Home");
    }

    bool routing;
    void SourceVisibility(object sender,DependencyPropertyChangedEventArgs e) => UpdateRoutes();
    void UpdateRoutes()
    {
        if (SourcePaths==null || PulseRight==null) return;
        bool run=Motion && SourcePaths.IsVisible && !LyricPage.IsVisible;
        if (run==routing && PulseTop.RenderTransform is TranslateTransform) return;
        routing=run;
        void Flow(FrameworkElement square,double x,double y,double dx,double dy,double seconds)
        {
            var move=new TranslateTransform(x-4.5,y-4.5);
            square.RenderTransform=move;
            if (!run) return;
            var duration=TimeSpan.FromSeconds(seconds);
            void Travel(DependencyProperty property,double start,double end)
            {
                var cycle=new DoubleAnimation(start-4.5,end-4.5,duration) { RepeatBehavior=RepeatBehavior.Forever };
                Timeline.SetDesiredFrameRate(cycle,24);
                move.BeginAnimation(property,cycle);
            }
            if(x!=dx) Travel(TranslateTransform.XProperty,x,dx);
            Travel(TranslateTransform.YProperty,y,dy);
        }
        Flow(PulseTop,228,72,228,111,1.08);
        Flow(PulseLeft,133,156,212,125,1.58);
        Flow(PulseRight,323,156,244,125,1.58);
    }

    void ChooseClock(object sender,RoutedEventArgs e)
    {
        showLocalTime = sender==LocalTime;
        UpdateMotion();
    }

    void SwitchClock(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Seconds > 0) showLocalTime = !showLocalTime;
        UpdateMotion();
    }

    bool WallTime => showLocalTime || Seconds <= 0;
    void UpdateClockFace()
    {
        if (!eva || (!ShowSmall && !BigClock.IsVisible) || VisualsSuspended || LyricPage.IsVisible) return;
        int a,b,c;
        if (WallTime)
        {
            var now = DateTime.Now;
            (a,b,c) = (now.Hour,now.Minute,now.Second);
        }
        else
        {
            double elapsed = ended ? Seconds : Math.Clamp(Clock,0,Seconds);
            int seconds = (int)elapsed;
            (a,b,c) = seconds>=3600 ? (seconds/3600,seconds/60%60,seconds%60) : (seconds/60,seconds%60,(int)(elapsed*100)%100);
        }
        if (ShowSmall) Digital.SetDigits(a,b,c);
        if (BigClock.IsVisible) BigClock.SetDigits(a,b,c);
    }

    int? expanded;
    void ChooseScope(object sender, RoutedEventArgs e)
    {
        SetInstrument(expanded.HasValue ? null : int.Parse((string)((Button)sender).Tag));
    }

    void ExpandMeter(object sender,MouseButtonEventArgs e)
    {
        SetInstrument(expanded.HasValue ? null : ((SignalScope)sender).Mode);
    }

    void SetInstrument(int? mode)
    {
        expanded = mode;
        Grid.SetRowSpan(PhasePanel, mode.HasValue ? 3 : 1);
        Grid.SetColumnSpan(PhasePanel, mode.HasValue ? 3 : 1);
        LevelPanel.Visibility = HistoryPanel.Visibility = SourcePanel.Visibility =
            mode.HasValue ? Visibility.Collapsed : Visibility.Visible;
        FullScope.Mode = mode ?? 0;
        ScopeTitle.Text = mode switch { 1 => "出力強度", 2 => "周波数履歴", _ => "同調波形" };
        PhaseMode.ToolTip = mode.HasValue ? "一覧に戻る" : "拡大";
        UpdateMotion();
        Reveal(PhasePanel);
    }

    internal async void JumpToTrack(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SongItem item } && queue.Contains(item))
            await PlayItem(item, false);
    }

    string Brand => eva ? "面倒" : "Впадлу";
    void UpdateQueueConsole() => QueueConsole.Visibility =
        eva && tab == "Queue" && current != null ? Visibility.Visible : Visibility.Collapsed;
    internal bool IsRunning => running;
    void UpdateDashboard()
    {
        Title=current == null ? Brand : current.Name+" — "+Brand;
        CurrentOrigin.Text = current?.Origin ?? (eva ? "音源未選択" : "Нет источника");
        UpdateUpcoming();
        if (Motion && current != null && !string.Equals(current.Name,DashboardTitle.Text,StringComparison.Ordinal))
        {
            Reveal(TrackModule);
            Reveal(Upcoming);
        }
        DashboardTitle.Text = current?.Name ?? Local("Выбери трек");
        DashboardTitle.FontFamily = current==null ? (FontFamily)FindResource("DisplayFace") : new FontFamily("Segoe UI");
        DashboardTitle.ToolTip = current?.Name;
        DashboardArtist.Text = current?.Artist ?? "";
        DashboardArtist.Visibility = current==null ? Visibility.Collapsed : Visibility.Visible;
        StartSearch.Visibility = current==null ? Visibility.Visible : Visibility.Collapsed;
        NowTitle.Text = DashboardTitle.Text;
        NowBy.Text = current==null ? Local("Файлы или SoundCloud") :
            current.Artist+"  ·  "+(InWave ? Label("Wave") : current.Origin);
        NowBy.ToolTip=NowBy.Text;
        QueueSummary.Text = Label("Queue")+"  /  "+queue.Count.ToString("D2");
        UpdateQueueConsole();
        if (tab=="Queue" && current!=null) Sub.Text=$"{queue.IndexOf(current)+1:D2}  /  {queue.Count:D2}";
    }

    bool ShowSmall => Digital.IsVisible;
    void UpdateMotion()
    {
        UpdateGrainMotion();
        UpdateRoutes();
        UpdateAnalysis();
        if (!eva || closed) { wallClock.Stop(); return; }
        wallClock.IsEnabled = WallTime && (ShowSmall || BigClock.IsVisible) && !VisualsSuspended && !LyricPage.IsVisible;
        ClockLabel.Text = WallTime ? "現在時刻" : "経過時間";
        TrackTime.IsEnabled = Seconds>0;
        foreach (var b in new[]{ LocalTime,TrackTime })
        {
            bool activeMode = (b==LocalTime) == WallTime;
            b.BorderBrush = Paint(modern && !activeMode ? "Line" : "Alert");
            b.Foreground = Paint(modern ? (activeMode ? "ClockText" : "Quiet") : (activeMode ? "PlayInk" : "Alert"));
            b.Background = activeMode && !modern ? Paint("Alert") : Brushes.Transparent;
        }
        UpdateClockFace();
    }

    internal MusicSpectrum Spectrum { get; } = new();
    int spectrumTrack=-1;
    int fadeVersion;
    internal bool Sampling => source?.Tap!=null || widget.MeterEnabled;

    bool CanDisplay => !closed && IsVisible && !VisualsSuspended &&
        SystemParameters.ClientAreaAnimation && (EqOverlay.IsVisible ? current?.FilePath==null : !LyricPage.IsVisible && (FullScope.IsVisible || LargeScope.IsVisible));

    void UpdateAnalysis()
    {
        if (spectrumTrack!=turn)
        {
            Spectrum.Reset();
            spectrumTrack=turn;
        }
        bool visible = CanDisplay;
        bool wasSampling = Sampling;
        bool listen = visible && running && !loading && current!=null;
        if (source!=null)
        {
            if (listen) source.Tap ??= new LocalSpectrum(source.WaveFormat.SampleRate,source.WaveFormat.Channels);
            else source.Tap = null;
        }
        widget.Meter(listen && current?.FilePath==null);
        if (!visible)
        {
            frame.Stop();
            Spectrum.Reset();
        }
        else
        {
            bool fading = !running && Spectrum.Energy>0;
            if (listen) fadeVersion++;
            else if (fading && wasSampling) _=FinishFade(++fadeVersion);
            frame.IsEnabled = listen || fading;
        }
        int fps=running ? 60 : 24;
        FullScope.Animate(visible && !EqOverlay.IsVisible && FullScope.IsVisible && (listen || current==null),fps);
        LargeScope.Animate(visible && !EqOverlay.IsVisible && LargeScope.IsVisible && (listen || current==null),fps);
        if (visible) DrawSpectrum();
    }

    async Task FinishFade(int version)
    {
        // A busy dispatcher can defer the low-priority meter timer. Settle the
        // last frame at normal priority, leaving the history intact.
        await Task.Delay(540);
        if (closed || running || version!=fadeVersion || !CanDisplay || Spectrum.Energy==0) return;
        Spectrum.Silence();
        frame.Stop();
        DrawSpectrum();
    }

    void RenderScopes()
    {
        if (!CanDisplay) { UpdateMotion(); return; }
        widget.RequestSpectrum();
        source?.Tap?.Poll(Spectrum);
        Spectrum.Advance(running);
        if (!WallTime && running) UpdateClockFace();
        DrawSpectrum();
        if (!running && Spectrum.Energy==0) frame.Stop();
    }

    void DrawSpectrum()
    {
        if (EqOverlay.IsVisible)
        {
            EqMeter.Show(current?.FilePath==null ? Spectrum : null);
            return;
        }
        MusicSpectrum? signal = current==null ? null : Spectrum;
        if (FullScope.IsVisible) FullScope.Advance(signal);
        if (LargeScope.IsVisible) LargeScope.Advance(signal);
        if (Meters.IsVisible) Meters.Advance(signal);
        if (Traces.IsVisible) Traces.Advance(signal);
        // Only small accents pulse. Keep track names and controls stationary.
        BeatAlarm.Opacity = signal==null ? 1 : .68+.32*Spectrum.Beat;
        AccentLine.Opacity = .65+.35*Spectrum.Beat;
    }

    void Reveal(UIElement element)
    {
        if (!Motion) return;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(170))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    void PressEffect(object sender, MouseButtonEventArgs e)
    {
        if (!Motion) return;
        var target = e.OriginalSource as DependencyObject;
        while (target is Visual && target is not Button) target = VisualTreeHelper.GetParent(target);
        if (target is not Button button || button.Template?.FindName("ButtonSurface",button) is not Grid grid ||
            grid.RenderTransform is not ScaleTransform scale) return;
        if (scale.IsFrozen) grid.RenderTransform = scale = new ScaleTransform();
        var press = new DoubleAnimation(1, .97, TimeSpan.FromMilliseconds(80))
        {
            AutoReverse = true, FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,press);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,press);
    }
}
