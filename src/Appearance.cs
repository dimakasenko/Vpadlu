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
    bool eva = true;
    readonly DispatcherTimer frame = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(65) };
    readonly DispatcherTimer wallClock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    bool showLocalTime;
    bool Motion => eva && SystemParameters.ClientAreaAnimation && WindowState != WindowState.Minimized && !closed;
    Brush Paint(string key) => (Brush)FindResource(key);
    string SettingsFile => Path.Combine(folder, "appearance.txt");

    void InitializeAppearance()
    {
        try
        {
            var settings = File.ReadAllLines(SettingsFile);
            eva = settings.FirstOrDefault() != "Classic";
        }
        catch (Exception ex) when (StorageError(ex)) { }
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

    void LoadPalette()
    {
        string name = eva ? "EvaOriginal" : "Classic";
        var palette = new ResourceDictionary
        {
            Source = new Uri($"/Vpadlu;component/Themes/{name}.xaml", UriKind.Relative)
        };
        var dictionaries = Resources.MergedDictionaries;
        if (dictionaries.Count == 0) dictionaries.Add(palette);
        else dictionaries[0] = palette;
        MenuWidth.Width = new GridLength(eva ? 88 : 206);
        EvaCheck.Visibility = eva ? Visibility.Visible : Visibility.Hidden;
        ClassicCheck.Visibility = eva ? Visibility.Hidden : Visibility.Visible;
        AccentLine.Visibility = eva ? Visibility.Visible : Visibility.Collapsed;
        SetInstrument(null);
        UpdateMotion();
    }

    void SaveAppearance()
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(SettingsFile, eva ? "EvaOriginal" : "Classic");
        }
        catch (Exception ex) when (StorageError(ex)) { Notify("Не удалось сохранить оформление."); }
    }

    void ToggleThemePicker(object sender, RoutedEventArgs e)
    {
        if (ThemePicker.IsVisible) { HideThemes(); return; }
        ThemePicker.Visibility = Visibility.Visible;
        (eva ? EvaTheme : ClassicTheme).Focus();
        Reveal(ThemePicker);
    }

    void HideThemes()
    {
        ThemePicker.Visibility = Visibility.Collapsed;
        ThemeButton.Focus();
    }

    void DismissThemePicker(object sender, MouseButtonEventArgs e) { e.Handled = true; HideThemes(); }

    void SelectTheme(object sender, RoutedEventArgs e)
    {
        eva = (string)((Button)sender).Tag == "EvaOriginal";
        HideThemes();
        LoadPalette();
        SaveAppearance();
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
        Percent.Foreground = Paint(Volume.Percent > 100 ? "Accent" : "ButtonText");
    }

    void AdaptMonitor()
    {
        if (MonitorSpace == null) return;
        SideScale.ScaleX=SideScale.ScaleY=eva ? Math.Clamp((Root.ActualHeight-174)/394, .75, 1) : 1;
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
        Upcoming.Visibility = following.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        SourcePaths.Visibility = following.Length>0 ? Visibility.Collapsed : Visibility.Visible;
        SourceTitle.Text = following.Length>0 ? "次曲" : "音源選択";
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
        if (!eva || (!ShowSmall && !BigClock.IsVisible) || WindowState == WindowState.Minimized) return;
        int a,b,c;
        if (WallTime)
        {
            var now = DateTime.Now;
            (a,b,c) = (now.Hour,now.Minute,now.Second);
        }
        else
        {
            double left = Math.Max(0, Seconds - Clock);
            int seconds = (int)left;
            (a,b,c) = seconds>=3600 ? (seconds/3600,seconds/60%60,seconds%60) : (seconds/60,seconds%60,(int)(left*100)%100);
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
        ScopeTitle.Text = mode switch { 1 => "出力強度", 2 => "位相偏差履歴", _ => "同調波形" };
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
        PlaybackState.Text = loading ? Local("Загрузка…") : running ? Local("Играет") :
            current == null ? Local("Ожидание") : ended ? Local("Завершено") : Local("Пауза");
        PlaybackState.Foreground = Paint(running ? "Positive" : "Accent");
        CurrentOrigin.Text = current?.Origin ?? (eva ? "音源未選択" : "Нет источника");
        SourceCode.Text = current == null ? "—" : current.FilePath == null ? "SC" : current.Origin;
        int position = current==null ? -1 : queue.IndexOf(current);
        QueuePosition.Text = $"{position+1:D2} / {queue.Count:D2}";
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
        foreach (var panel in new[]{ FullScope, LargeScope, Traces, Meters })
            panel.Animate(Motion && IsVisible && panel.IsVisible,running);
        if (!eva || closed) { frame.Stop(); wallClock.Stop(); return; }
        wallClock.IsEnabled = WallTime && (ShowSmall || BigClock.IsVisible) && WindowState != WindowState.Minimized;
        ClockLabel.Text = WallTime ? "現在時刻" : "残時間";
        TimeLeft.IsEnabled = Seconds>0;
        foreach (var b in new[]{ LocalTime,TimeLeft })
        {
            bool activeMode = (b==LocalTime) == WallTime;
            b.BorderBrush = Paint("Alert");
            b.Foreground = Paint(activeMode ? "PlayInk" : "Alert");
            b.Background = activeMode ? Paint("Alert") : Brushes.Transparent;
        }
        UpdateClockFace();
        bool active = Motion && IsVisible && FullScope.IsVisible && (running || expanded!=0);
        var interval = TimeSpan.FromMilliseconds(running ? 65 : 130);
        if (frame.Interval != interval) frame.Interval=interval;
        if (frame.IsEnabled != active) frame.IsEnabled = active;
        if (active) RenderScopes();
    }

    void RenderScopes()
    {
        if (!Motion) { UpdateMotion(); return; }
        // Slow meters when idle. A paused track settles at the baseline.
        double energy = current==null || loading ? .92 : !running || Volume.Percent==0 ? 0 :
            Math.Clamp(.55+.16*Math.Log10(Volume.Percent+1),.55,1);
        if (FullScope.IsVisible) FullScope.Advance(energy);
        if (!WallTime && running) UpdateClockFace();
        if (Meters.IsVisible) Meters.Advance(energy);
        if (Traces.IsVisible) Traces.Advance();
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
