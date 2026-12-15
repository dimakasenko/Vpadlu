using System.Diagnostics;
using System.Windows.Interop;
using NAudio.CoreAudioApi;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace NaPovtore;

public partial class MainWindow
{
    SystemMediaTransportControls? transport;
    SongItem? published;
    bool mediaUnavailable;
    int mixerVersion = -1;
    double publishedDuration, publishedRate;
    StorageItemThumbnail? localArt;
    internal bool TestMedia { get; set; }
    internal SystemMediaTransportControls? Transport => transport;
    internal bool MixerLinked { get; private set; }

    void PublishPlayback()
    {
        if (closed || testing && !TestMedia) return;
        if (current == null)
        {
            CloseTransport();
            return;
        }
        if (running && mixerVersion != turn)
        {
            mixerVersion = turn;
            MixerLinked = false;
            _ = LinkMixer(turn);
        }
        if (mediaUnavailable) return;
        try
        {
            if (transport == null)
            {
                transport = SystemMediaTransportControlsInterop.GetForWindow(new WindowInteropHelper(this).Handle);
                transport.ButtonPressed += TransportButton;
                transport.PlaybackPositionChangeRequested += TransportSeek;
            }
            var control = transport;
            bool changed = published != current;
            var status = loading ? MediaPlaybackStatus.Changing : running ? MediaPlaybackStatus.Playing
                : ended ? MediaPlaybackStatus.Stopped : MediaPlaybackStatus.Paused;
            control.IsEnabled = true;
            control.IsPlayEnabled = control.IsPauseEnabled = !loading;
            control.IsNextEnabled = control.IsPreviousEnabled = queue.Count > 1 || InWave;
            if (changed)
            {
                published = current;
                SetDisplay(control,current.Name,current.FilePath == null ? current.Artist : "",null);
                localArt?.Dispose();
                localArt=null;
                _ = LoadArtwork(control,current);
            }
            bool update = status != control.PlaybackStatus;
            control.PlaybackStatus = status;
            if (changed || update || publishedDuration != Seconds || publishedRate != Speed)
                PublishPosition();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex.Message);
            if (transport == null) mediaUnavailable = true;
        }
    }

    void PublishPosition()
    {
        if (transport == null || published != current || closed) return;
        try
        {
            publishedRate = Speed;
            publishedDuration = Seconds;
            var end = TimeSpan.FromSeconds(Math.Max(0, Seconds));
            transport.PlaybackRate = Speed;
            transport.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, MaxSeekTime = end, EndTime = end,
                Position = TimeSpan.FromSeconds(Math.Clamp(Clock, 0, Seconds))
            });
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
    }

    static void SetDisplay(SystemMediaTransportControls control, string title, string artist, RandomAccessStreamReference? art)
    {
        var info = control.DisplayUpdater;
        info.ClearAll();
        info.Type = MediaPlaybackType.Music;
        info.MusicProperties.Title = title;
        info.MusicProperties.Artist = artist;
        if (art != null) info.Thumbnail = art;
        info.Update();
    }

    async Task LoadArtwork(SystemMediaTransportControls control, SongItem item)
    {
        try
        {
            string title = item.Name, artist = item.Artist;
            RandomAccessStreamReference? art = null;
            if (item.FilePath != null)
            {
                var file = await StorageFile.GetFileFromPathAsync(item.FilePath);
                var tags = await file.Properties.GetMusicPropertiesAsync();
                if (!string.IsNullOrWhiteSpace(tags.Title)) title = tags.Title;
                artist = tags.Artist ?? "";
                if (control != transport || item != current || closed) return;
                SetDisplay(control,title,artist,null);
                var cover = await file.GetThumbnailAsync(ThumbnailMode.MusicView,320);
                if (cover==null) return;
                if (control!=transport || item!=current || closed || cover.Type!=ThumbnailType.Image)
                {
                    cover.Dispose();
                    return;
                }
                localArt?.Dispose();
                localArt=cover;
                art=RandomAccessStreamReference.CreateFromStream(cover);
            }
            else if (Uri.TryCreate(item.Artwork,UriKind.Absolute,out var uri) && uri.Scheme=="https" &&
                     uri.Host.EndsWith(".sndcdn.com",StringComparison.OrdinalIgnoreCase))
            {
                art = RandomAccessStreamReference.CreateFromUri(uri);
            }
            if (art!=null && control == transport && item == current && !closed)
                SetDisplay(control,title,artist,art);
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
    }

    void TransportButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var command = args.Button;
        Dispatcher.InvokeAsync(() =>
        {
            if (sender != transport || closed || current == null) return;
            switch(command)
            {
                case SystemMediaTransportControlsButton.Play when !running && !loading: Resume(); break;
                case SystemMediaTransportControlsButton.Pause when running: TogglePlay(this,new()); break;
                case SystemMediaTransportControlsButton.Next: Move(1); break;
                case SystemMediaTransportControlsButton.Previous: Move(-1); break;
            }
        });
    }

    void TransportSeek(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        double seconds = args.RequestedPlaybackPosition.TotalSeconds;
        Dispatcher.InvokeAsync(() => { if (sender == transport && !closed && !loading) Seek(seconds); });
    }

    void CloseTransport()
    {
        var control = transport;
        published = null;
        transport = null;
        localArt?.Dispose();
        localArt=null;
        if (control == null) return;
        try
        {
            control.ButtonPressed -= TransportButton;
            control.PlaybackPositionChangeRequested -= TransportSeek;
            control.PlaybackStatus = MediaPlaybackStatus.Closed;
            control.IsEnabled = false;
            control.DisplayUpdater.ClearAll();
            control.DisplayUpdater.Update();
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
    }

    // Only label our own WASAPI sessions. The Windows mixer stays independent
    // of the player's gain and never changes the device or another app's volume.
    const string MixerName = "Впадлу";
    static readonly Guid MixerGroup = new("91348AF1-3420-45B6-9E58-01635649A125");
    async Task LinkMixer(int version)
    {
        foreach (int delay in new[] { 180, 700, 1600 })
        {
            await Task.Delay(delay);
            if (closed || turn != version || current == null) return;
            try
            {
                HashSet<uint> ids = [(uint)Environment.ProcessId];
                if (current.FilePath == null && widget.Player is {} web)
                    foreach (var process in web.Environment.GetProcessInfos())
                        ids.Add((uint)process.ProcessId);
                ids.Remove(0);
                bool linked = await Task.Run(()=>GroupAudio(ids));
                if (closed || turn != version) return;
                if (linked) { MixerLinked = true; return; }
            }
            catch (Exception ex) { Debug.WriteLine(ex.Message); }
        }
        if (turn == version) mixerVersion = -1;
    }

    static bool GroupAudio(HashSet<uint> ids)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var sessions = device.AudioSessionManager.Sessions;
        bool linked = false;
        for (int i=0; i<sessions.Count; i++)
        {
            using var audio = sessions[i];
            if (!ids.Contains(audio.GetProcessID) || audio.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive)
                continue;
            if (audio.GetGroupingParam()!=MixerGroup) audio.SetGroupingParam(MixerGroup, Guid.Empty);
            if (audio.DisplayName!=MixerName) audio.DisplayName=MixerName;
            if (!string.IsNullOrEmpty(Environment.ProcessPath)) audio.IconPath=Environment.ProcessPath+",0";
            linked |= audio.GetGroupingParam()==MixerGroup && audio.DisplayName==MixerName;
        }
        return linked;
    }
}
