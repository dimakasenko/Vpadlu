using System.IO;
using Microsoft.Win32;
using NAudio.Wave;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NaPovtore;

public partial class MainWindow
{
    internal SongItem? current;
    List<SongItem> queue=[];
    LoopSource? source;
    IWavePlayer? output;
    bool running,repeat,localLoop=true,streamLoop,loading,drag,ended;
    double previousVolume=VolumeSlider.Initial;
    const int MaxVolume = LoopSource.MaxGain * 100;
    int turn;
    double Seconds=>source?.Seconds??widget.Duration;
    double Clock=>source!=null?source.Fraction*source.Seconds:widget.Position;
    static bool Supported(string s)=>Path.GetExtension(s).ToLowerInvariant() is ".wav" or ".mp3";
    void Choose(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog{Multiselect=true,Title=eva?"音楽を選択":"Выбери музыку",Filter=Local("MP3 и WAV")+"|*.mp3;*.wav"};
        if(picker.ShowDialog(this)==true) _ = AddFiles(picker.FileNames);
    }
    void Dragging(object sender,DragEventArgs e){e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;}
    void Dropped(object sender,DragEventArgs e){if(e.Data.GetData(DataFormats.FileDrop) is string[] paths)_ = AddFiles(paths);e.Handled=true;}
    internal async Task AddFiles(IEnumerable<string> paths)
    {
        SongItem? first=null;
        var selectedPaths = new List<string>();
        foreach(var input in paths.Where(p=>Supported(p)&&File.Exists(p)))
        {
            string path = Path.GetFullPath(input);
            selectedPaths.Add(path);
            var item=files.FirstOrDefault(x=>FilePathComparer.Equals(x.FilePath,path));
            if(item==null)
            {
                item=LocalTrack(path);
                files.Add(item);
            }
            first??=item;
        }
        if(first==null){Notify("Выбери файл MP3 или WAV.");return;}
        bool saved = true;
        try { UpdateSavedFiles(selectedPaths); }
        catch (Exception ex) when (StorageError(ex)) { saved = false; }
        await ShowTab("Files");
        await PlayItem(first,true);
        if (!saved && !closed) Notify("Не удалось сохранить список файлов для следующего запуска.");
    }
    void Release()
    {
        if(output!=null){output.PlaybackStopped-=Stopped;output.Dispose();output=null;}
        source?.Dispose();source=null;
    }
    void ResetNow()
    {
        ++turn;Release();queue.Clear();current=null;NowLike.DataContext=null;running=loading=ended=false;NowArt.Source=null;
        ConfigureVolume();
        Title=Brand;
        NowTitle.Text="Выбери трек";NowBy.Text="Файлы или SoundCloud";timer.Stop();
        UpdateButtons();
    }
    internal async Task PlayItem(SongItem item,bool fresh)
    {
        if(closed)return;
        if (item.FilePath != null && !File.Exists(item.FilePath))
        {
            Notify("Файл недоступен. Проверь его папку или подключи диск.");
            return;
        }
        if (fresh)
        {
            if (tab == "Wave" && wave != null && wave.Mix.Tracks.Contains(item))
                queue = wave.Mix.Tracks;
            else
            {
                StopWave();
                queue = rows.Where(x=>!x.IsPlaylist).ToList();
            }
        }
        if(!queue.Contains(item))queue=[item];
        EndListening(skipped: current != item);
        var id=++turn;
        Release();
        lib.ReleaseIdle();
        if (item.FilePath != null) widget.Stop();
        current=item;running=ended=false;loading=true;
        NowLike.DataContext=item;
        ConfigureVolume();
        repeat=InWave ? wave!.Repeating : item.FilePath!=null?localLoop:streamLoop;
        Banner.Visibility=Visibility.Collapsed;
        NowTitle.Text=item.Name;NowTitle.ToolTip=item.Name;
        Picture(NowArt,item);Rows.SelectedItem=rows.FirstOrDefault(x=>x.Link==item.Link);
        UpdateButtons();
        WaveTrackChanged();
        try
        {
            if(item.FilePath!=null)
            {
                var clip=await Task.Run(()=>new LoopSource(item.FilePath));
                if(id!=turn||closed){clip.Dispose();return;}
                source=clip;clip.Repeat=repeat;clip.Gain=(float)(Volume.Percent*.01);
                var dev=new WasapiPlayerBuilder().WithSharedMode().WithLatency(55).Build();
                output=dev;dev.Init(clip);dev.PlaybackStopped+=Stopped;dev.Play();
                loading=false;running=true;UpdateButtons();
            }
            else await widget.LoadAsync(item.Link,Volume.Percent,true);
        }
        catch(Exception)
        {
            if(id!=turn||closed)return;
            Release();widget.Stop();running=loading=false;UpdateButtons();
            if (InWave) { WaveUnavailable(); return; }
            Notify(item.FilePath!=null?"Не удалось открыть файл или устройство вывода.":"Не удалось запустить SoundCloud. Проверь подключение.");
        }
    }
    void Stopped(object? sender,StoppedEventArgs e)
    {
        Dispatcher.InvokeAsync(()=>{
            if(output==null||sender!=output||output.PlaybackState!=NAudio.Wave.PlaybackState.Stopped)return;
            if(e.Exception!=null){running=false;UpdateButtons();Notify("Звук прерван. Проверь устройство вывода.");}
            else Finished();
        });
    }
    void PlayerEvent(string kind,double value)
    {
        if(closed||current?.FilePath!=null||current==null)return;
        switch(kind)
        {
            case "play":
                running=true;loading=ended=false;
                if (InWave && listening != current) _ = ExtendExclusions(wave!);
                StartListening();
                break;
            case "pause":running=loading=false;listened.Stop();break;
            case "noBoost":
                ConfigureVolume(false);
                Notify("Усиление недоступно для этого трека SoundCloud. Максимум — 100%.");
                return;
            case "blocked":
                running=loading=false;
                if (InWave) WaveUnavailable();
                else Notify("SoundCloud не разрешил воспроизведение или трек недоступен.");
                break;
            case "ready":loading=false;break;
            case "end":
                int version = turn;
                Dispatcher.InvokeAsync(()=>{if(!closed&&version==turn&&widget.Loaded&&!widget.Playing&&current?.FilePath==null)Finished();});
                return;
            case "position":
                if (InWave && value > 0) wave!.Failures = 0;
                Tick();return;
        }
        UpdateButtons();
    }
    void Finished()
    {
        running=false;ended=true;UpdateButtons();
        if(current==null)return;
        EndListening(finished:true);
        if(repeat){Seek(0);Resume();}
        else if(InWave || queue.IndexOf(current)+1<queue.Count)Move(1);
    }
    void Move(int by)
    {
        if(current==null||queue.Count==0)return;
        if (InWave) { _ = MoveWave(by); return; }
        int n=(queue.IndexOf(current)+by+queue.Count)%queue.Count;
        _=PlayItem(queue[n],false);
    }
    void Previous(object sender,RoutedEventArgs e)=>Move(-1);
    void Forward(object sender,RoutedEventArgs e)=>Move(1);
    void TogglePlay(object? sender,RoutedEventArgs e)
    {
        if(current==null){if(rows.Any(x=>!x.IsPlaylist))StartList(this,e);else if(tab=="Files")Choose(this,e);return;}
        if(loading){++turn;widget.Stop();loading=false;UpdateButtons();return;}
        if(!running){Resume();return;}
        if(output!=null)output.Pause();else widget.Pause();
        running=false;UpdateButtons();
    }
    void Resume()
    {
        if(ended)Seek(0);
        if(output!=null){output.Play();running=true;UpdateButtons();}
        else if(widget.Loaded)widget.Play();
        else if(current!=null)_=PlayItem(current,false);
    }
    void ToggleRepeat(object sender,RoutedEventArgs e)
    {
        repeat=!repeat;
        if (InWave) wave!.Repeating = repeat;
        else if(current?.FilePath!=null||current==null&&tab=="Files")localLoop=repeat;else streamLoop=repeat;
        if(source!=null)source.Repeat=repeat;
        UpdateButtons();
    }
    void UpdateButtons()
    {
        foreach (var item in rows)
            item.IsPlaying = (running || loading) && current?.Link == item.Link && !item.IsPlaylist;
        if(current==null)repeat=tab=="Files"?localLoop:streamLoop;
        PlayIcon.Data=(Geometry)FindResource(running||loading?"Pause":"Start");
        PlayIcon.Margin=new Thickness(running||loading?0:4,0,0,0);
        PlayButton.ToolTip=Local(loading?"Отменить загрузку":running?"Пауза (пробел)":"Воспроизвести (пробел)");
        Prev.IsEnabled=Next.IsEnabled=queue.Count>0;
        RepeatButton.Foreground=Paint(repeat?"Accent":"Neutral");
        RepeatButton.Background=repeat?Paint("OnRepeat"):Brushes.Transparent;
        RepeatButton.ToolTip=Local(repeat?"Повтор трека включён (R)":"Повторять трек (R)");
        UpdateDashboard();
        UpdateMotion();
        UpdateClock();
    }
    void UpdateClock()
    {
        // The SoundCloud widget already pushes position events.
        timer.IsEnabled = !closed && running && source != null && WindowState != WindowState.Minimized;
        Tick();
    }
    static string Time(double s)
    {
        var t=TimeSpan.FromSeconds(Math.Clamp(s,0,1e8));
        return t.TotalHours>=1?$"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}":$"{t.Minutes}:{t.Seconds:00}";
    }
    void Tick()
    {
        if(drag||closed||WindowState==WindowState.Minimized)return;
        double total=Seconds;
        SeekBar.IsEnabled=total>0;
        SeekBar.Value=ended?1:total>0?Math.Clamp(Clock/total,0,1):0;
        Elapsed.Text=loading?"…":Time(total*SeekBar.Value);Duration.Text=Time(total);
        UpdateClockFace();
        if (SongMeter != null)
        {
            SongMeter.ScaleX=SeekBar.Value;
            ProgressValue.Text=(SeekBar.Value*100).ToString("0.#")+"%";
            ReadPercent.Text=ProgressValue.Text;
            ReadElapsed.Text=Elapsed.Text;
            ReadDuration.Text=Duration.Text;
        }
    }
    void Seek(double position)
    {
        if(Seconds<=0)return;
        ended=false;
        double f=Math.Clamp(position/Seconds,0,1);
        if(source!=null)source.Seek(f);else widget.Seek(Seconds*f);
        Tick();
    }
    void StartSeek(object sender,MouseButtonEventArgs e)=>drag=true;
    void EndSeek(object sender,MouseButtonEventArgs e){drag=false;Seek(SeekBar.Value*Seconds);}
    void LostSeek(object sender,MouseEventArgs e){if(drag){drag=false;Seek(SeekBar.Value*Seconds);}}
    void SeekChange(object sender,RoutedPropertyChangedEventArgs<double> e){if(drag)Elapsed.Text=Time(e.NewValue*Seconds);}
    void VolumeChanged(object sender,RoutedPropertyChangedEventArgs<double> e){if(Percent!=null&&widget!=null)ApplyVolume();}
    void ConfigureVolume(bool boostAvailable = true)
    {
        Volume.Limit = boostAvailable ? MaxVolume : 100;
        Volume.ToolTip = eva ? (boostAvailable ? "音量  0.01% – 300%" : "音量  0.01% – 100%") : boostAvailable
            ? $"Громкость от 0,01% до {MaxVolume}%. Колесо мыши регулирует тихий звук точнее. Выше 100% работает ограничитель пиков."
            : "Для этого трека SoundCloud доступно до 100%";
    }
    void ApplyVolume()
    {
        double percent = Volume.Percent;
        if (VolumeMeter != null) VolumeMeter.ScaleX=Math.Min(1,percent/100);
        ReadGain.Text=(percent/100).ToString("0.####")+"×";
        ReadGain.Foreground=Paint(percent>100?"Alert":"Positive");
        bool silent=percent==0;
        if(!silent)previousVolume=percent;
        if(source!=null)source.Gain=(float)(percent/100);
        widget.Volume(percent);
        Percent.Text=$"{percent:0.##}%";
        Percent.Foreground = Paint(percent > 100 ? "Accent" : "ButtonText");
        SpeakerIcon.Data=(Geometry)FindResource(silent?"Muted":"Speaker");
        MuteButton.ToolTip=Local(silent?"Включить звук":"Выключить звук");
    }
    void VolumeWheel(object sender,MouseWheelEventArgs e){Volume.Step(Math.Sign(e.Delta));e.Handled=true;}
    void Mute(object sender,RoutedEventArgs e)=>Volume.Percent=Volume.Percent==0?previousVolume:0;
    void KeyPressed(object sender,KeyEventArgs e)
    {
        if (ThemePicker.IsVisible)
        {
            if (e.Key == Key.Escape) { HideThemes(); e.Handled=true; }
            return;
        }
        if (e.Key == Key.Escape && tab=="Home" && expanded.HasValue) { SetInstrument(null); e.Handled=true; return; }
        if (e.Key == Key.Escape && tab!="Home") { _=ShowTab("Home"); e.Handled=true; return; }
        if(Keyboard.Modifiers==ModifierKeys.Control)
        {
            if(e.Key==Key.O){e.Handled=true;Choose(this,e);}
            if(e.Key==Key.K){e.Handled=true;OpenCatalog();}
            if(e.Key==Key.V&&!Query.IsKeyboardFocusWithin&&!Profile.IsKeyboardFocusWithin)
            {
                try{if(Clipboard.ContainsFileDropList()){e.Handled=true;_ = AddFiles(Clipboard.GetFileDropList().Cast<string>());}}catch{}
            }
            return;
        }
        if(Keyboard.Modifiers!=ModifierKeys.None||Query.IsKeyboardFocusWithin||Profile.IsKeyboardFocusWithin)return;
        switch(e.Key)
        {
            case Key.Space:if(!e.IsRepeat)TogglePlay(this,e);break;
            case Key.M:if(!e.IsRepeat)Mute(this,e);break;
            case Key.R:if(!e.IsRepeat)ToggleRepeat(this,e);break;
            case Key.Home:Seek(0);break;
            case Key.Left:Seek(Clock-5);break;
            case Key.Right:Seek(Clock+5);break;
            case Key.Up:Volume.Step(1);break;
            case Key.Down:Volume.Step(-1);break;
            default:return;
        }
        e.Handled=true;
    }
}
