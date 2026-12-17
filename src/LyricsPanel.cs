using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NaPovtore;

public partial class MainWindow
{
    sealed record LyricsResult(SongLyrics? Text,bool Pending=false);
    readonly RecentCache<LyricsResult> sessionLyrics=new(50);
    readonly DispatcherTimer lyricFrame=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(33)};
    CancellationTokenSource? lyricRequest;
    SongItem? lyricSong;
    LyricsResult? lyricsResult;
    SongLyrics? songText;
    bool lyricLookupFailed;
    int lineIndex=-1;
    long clockTick,clockSample,scrollUntil;
    bool centerPending;
    internal int ActiveLyricLine=>lineIndex;
    internal string? LyricSource=>songText?.Source;

    void InitializeLyrics()
    {
        lyricFrame.Tick+=(_,_)=>RenderLyrics();
        StateChanged+=(_,_)=>UpdateLyrics();
    }

    void ToggleLyrics(object sender,RoutedEventArgs e)
    {
        if (LyricPage.IsVisible) { HideLyrics(); return; }
        CloseHeaderPopups();
        if (lyricLookupFailed) lyricLookupFailed=false;
        LyricPage.Visibility=Visibility.Visible;
        timer.Stop();
        LyricPage.Focus();
        LyricsButton.SetResourceReference(ForegroundProperty,"Accent");
        UpdateMotion();
        ShowCurrentLyrics();
        UpdateLyrics();
        Reveal(LyricPage);
    }

    void EndLyrics()
    {
        lyricRequest?.Cancel();
        lyricRequest=null;
        lyricFrame.Stop();
    }

    void HideLyrics()
    {
        if (lyricsResult?.Pending==true) EndLyrics();
        lyricFrame.Stop();
        LyricPage.Visibility=Visibility.Collapsed;
        LyricRows.Children.Clear();
        lineIndex=-1;
        songText=null;
        LyricsButton.SetResourceReference(ForegroundProperty,"Quiet");
        UpdateMotion();
        UpdateClock();
        LyricsButton.Focus();
    }

    bool HandleLyricKey(KeyEventArgs e)
    {
        if (e.Key!=Key.Escape) return false;
        HideLyrics();
        return e.Handled=true;
    }

    void UpdateLyrics()
    {
        if (closed) return;
        if (current!=lyricSong)
        {
            EndLyrics();
            lyricSong=current;
            lyricsResult=null;
            lyricLookupFailed=false;
            if (current!=null && sessionLyrics.TryGetValue(current.FilePath??current.Link,out var saved))
                lyricsResult=saved;
            if (LyricPage.IsVisible) ShowCurrentLyrics();
        }

        // Wait for this track's actual duration and SoundCloud metadata.
        if (current!=null && !loading && Seconds>0 && lyricRequest==null && !lyricLookupFailed &&
            (lyricsResult==null || (lyricsResult.Pending && LyricPage.IsVisible)))
            _=LoadSongLyrics(current,Seconds);
        SyncLyricClock();
        RunLyricFrames();
    }

    void ShowCurrentLyrics()
    {
        LyricTitle.Text=lyricSong==null ? "楽曲選択" : lyricSong.Name+"   /   "+lyricSong.Artist;
        string message=lyricSong==null ? "Выбери трек." :
            lyricsResult is {Pending:false} ? "Текст не найден." :
            lyricLookupFailed ? "Не удалось загрузить текст." : "Ищу текст…";
        DisplayLyrics(lyricsResult?.Text,message);
    }

    async Task LoadSongLyrics(SongItem track,double duration)
    {
        using var request=new CancellationTokenSource();
        lyricRequest=request;
        var cancel=request.Token;
        try
        {
            var (artist,title)=LyricsCatalog.Query(track,widget.TrackTitle,widget.TrackArtist);
            string key=track.FilePath??track.Link;
            if (lyricsResult==null)
            {
                SongLyrics? initial=null;
                if (track.FilePath is {} file)
                {
                    var lrc=new FileInfo(Path.ChangeExtension(file,".lrc"));
                    if (lrc.Exists && lrc.Length<=500000)
                        initial=SongLyrics.Parse(await File.ReadAllTextAsync(lrc.FullName,cancel),"LRC");
                }
                bool canSearch=artist.Length>0 && title.Length>0 && artist.Length+title.Length<=299;
                if (initial==null)
                {
                    try
                    {
                        initial=await Task.Run(async ()=>
                        {
                            var candidates=await LyricsCatalog.Search(artist,title,duration,cancel,automatic:true);
                            return LyricsCatalog.Pick(candidates,artist,title,duration)?.Lyrics;
                        },cancel);
                    }
                    catch (HttpRequestException) when (canSearch && !cancel.IsCancellationRequested) { }
                }
                if (cancel.IsCancellationRequested || closed) return;
                // Local files and synchronized lyrics always win. Delay the more
                // expensive fallback until the user actually opens the lyrics pane.
                bool pending=canSearch && initial is not {Source:"LRC"} and not {Timed:true};
                sessionLyrics[key]=lyricsResult=new(initial,pending);
            }

            if (!lyricsResult.Pending || !LyricPage.IsVisible) return;
            var plain=lyricsResult.Text;
            if (plain!=null) ShowCurrentLyrics();
            var found=await GeniusLyrics.Find(this,lib,artist,title,cancel) ?? plain;
            cancel.ThrowIfCancellationRequested();
            found??=await LyricsCatalog.Ovh(artist,title,cancel);
            if (cancel.IsCancellationRequested || closed) return;
            sessionLyrics[key]=lyricsResult=new(found);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (StorageError(ex) || ex is HttpRequestException or JsonException or OperationCanceledException
            or InvalidOperationException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            if (!cancel.IsCancellationRequested && !closed) lyricLookupFailed=true;
        }
        finally
        {
            if (ReferenceEquals(lyricRequest,request))
            {
                lyricRequest=null;
                if (!closed && LyricPage.IsVisible) ShowCurrentLyrics();
            }
        }
    }

    void DisplayLyrics(SongLyrics? data,string message)
    {
        songText=data;
        lineIndex=-1;
        LyricRows.Children.Clear();
        LyricHint.Text=message;
        LyricHint.Visibility=data==null ? Visibility.Visible : Visibility.Collapsed;
        LyricScroll.ScrollToTop();
        if (data==null) { RunLyricFrames(); return; }
        var face=new FontFamily("Segoe UI");
        foreach (var line in data.Lines)
        {
            var row=new TextBlock {
                Text=line.Text, FontWeight=FontWeights.Bold, TextWrapping=TextWrapping.Wrap, FontFamily=face,
                FontSize=LyricSize(), Padding=new Thickness(10,9,10,9), Background=Brushes.Transparent,
                Cursor=data.Timed ? Cursors.Hand : Cursors.Arrow, Tag=line, Opacity=data.Timed ? .44 : 1
            };
            row.SetResourceReference(TextBlock.ForegroundProperty,"Text");
            if (data.Timed) row.MouseLeftButtonDown+=SeekLyric;
            LyricRows.Children.Add(row);
        }
        ResizeLyricRows();
        scrollUntil=0;
        centerPending=true;
        SyncLyricClock();
        RunLyricFrames();
        RenderLyrics();
    }

    void SeekLyric(object sender,MouseButtonEventArgs e)
    {
        if (sender is not TextBlock {Tag:LyricLine line} || songText==null) return;
        e.Handled=true;
        Seek((line.At+songText.Offset)/1000d);
        scrollUntil=0;
        centerPending=true;
        RunLyricFrames();
        RenderLyrics();
    }
    void ScrollLyrics(object sender,MouseWheelEventArgs e)
    {
        if (songText?.Timed==true) scrollUntil=Environment.TickCount64+4500;
        LyricScroll.ScrollToVerticalOffset(LyricScroll.VerticalOffset-e.Delta*.82);
        e.Handled=true;
    }
    double LyricSize()=>Math.Clamp(LyricPage.ActualWidth*.034,26,48);
    void ResizeLyrics(object sender,SizeChangedEventArgs e)
    {
        if (songText==null) return;
        ResizeLyricRows();
        centerPending=true;
        RunLyricFrames();
    }
    void ResizeLyricRows()
    {
        foreach (TextBlock row in LyricRows.Children) row.FontSize=LyricSize();
        double edge=songText?.Timed==true ? Math.Max(20,LyricScroll.ActualHeight*.44-32) : 18;
        LyricRows.Margin=new Thickness(46,edge,46,edge+32);
    }

    void SyncLyricClock()
    {
        if (!LyricPage.IsVisible) return;
        long ms=(long)(Clock*1000);
        if (ms!=clockSample || !running)
        {
            clockSample=ms;
            clockTick=Environment.TickCount64;
        }
        if (!running) RenderLyrics();
    }
    long LyricClock()
    {
        if (source!=null || !running) return (long)(Clock*1000);
        // Interpolate only between recent widget callbacks. Never drift through buffering.
        return clockSample+(long)(Math.Clamp(Environment.TickCount64-clockTick,0,320)*widget.ActualSpeed);
    }
    void RunLyricFrames()
    {
        lyricFrame.IsEnabled=!closed && !VisualsSuspended && LyricPage.IsVisible &&
            songText?.Timed==true && (running || centerPending);
    }
    void ActivateRow(int next)
    {
        if (lineIndex>=0)
        {
            var previous=(TextBlock)LyricRows.Children[lineIndex];
            previous.Opacity=.44;
            previous.Effect=null;
        }
        lineIndex=next;
        if (next<0) return;
        var active=(TextBlock)LyricRows.Children[next];
        active.Opacity=1;
        active.SetResourceReference(EffectProperty,"LyricGlow");
    }
    void RenderLyrics()
    {
        if (songText?.Timed!=true || VisualsSuspended || !LyricPage.IsVisible) return;
        long now=LyricClock()-songText.Offset;
        int line=songText.Index(now);
        if (line!=lineIndex) { ActivateRow(line); centerPending=true; }
        if (scrollUntil>0)
        {
            if (Environment.TickCount64<scrollUntil || !running) { if (!running) lyricFrame.Stop(); return; }
            scrollUntil=0; centerPending=true;
        }
        if (!centerPending) return;
        var target=(TextBlock)LyricRows.Children[Math.Max(0,line)];
        if (!target.IsArrangeValid || target.ActualHeight<=0) return;
        double position=target.TranslatePoint(new Point(0,target.ActualHeight*.5),LyricRows).Y+LyricRows.Margin.Top;
        double desired=Math.Clamp(position-LyricScroll.ViewportHeight*.44,0,LyricScroll.ScrollableHeight);
        double distance=desired-LyricScroll.VerticalOffset;
        bool snap=!Motion || !running || Math.Abs(distance)<3 || Math.Abs(distance)>LyricScroll.ViewportHeight;
        LyricScroll.ScrollToVerticalOffset(snap ? desired : LyricScroll.VerticalOffset+distance*.27);
        if (snap) { centerPending=false; RunLyricFrames(); }
    }
}
