using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NaPovtore;

internal sealed class Widget(MainWindow owner,Library library,bool test) : IDisposable
{
    const string Local="https://player.napovtore.example/track/";
    CoreWebView2Controller? controller;
    CoreWebView2? core;
    int serial;
    double level;
    bool closed;
    bool background;
    DispatcherTimer? positionTimer;
    bool streamStarted, keepRendering;
    long lastProgress, pendingSample;
    byte[] page=[];
    internal Action<string,double>? Event;
    internal Action<float[]>? MeterFrame;
    readonly float[] bands = new float[MusicSpectrum.Count];
    internal bool MeterEnabled {get; private set;}
    internal string TrackTitle {get; private set;}="";
    internal string TrackArtist {get; private set;}="";
    internal double ActualSpeed {get; private set;}=1;
    double[]? equalizer;
    int eqRevision;
    internal bool EqActive {get; private set;}
    internal bool EqUnavailable {get; private set;}
    internal void SetEqualizer(double[]? values)
    {
        if (values==null && equalizer==null) return;
        equalizer=values;
        if (values==null) EqActive=EqUnavailable=false;
        SendEqualizer();
    }
    void SendEqualizer()
    {
        if (!Loaded || core==null || closed) return;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new {name="eq",values=equalizer,revision=++eqRevision}));
    }
    double speed=1;
    internal void SetSpeed(double value)
    {
        speed=value;
        Command("speed",value);
    }
    internal bool Loaded {get; private set;}
    internal bool Playing {get; private set;}
    internal double Duration {get;private set;}
    internal double Position {get;private set;}
    internal CoreWebView2? Player=>core;
    internal bool ActualAudio=>core?.IsDocumentPlayingAudio==true;
    bool playWhenReady;
    string Current=Local+"0";
    readonly SemaphoreSlim guard=new(1,1);
    internal async Task LoadAsync(string url,double volume,bool start)
    {
        if(!Links.Trusted(url)) throw new ArgumentException();
        Stop(unload: false);
        int request=serial;
        level=volume; playWhenReady=start;
        await guard.WaitAsync();
        try
        {
            if(request!=serial||closed) return;
            if(core==null)
            {
                // Share the browser and GPU with the catalogue, never its signed-in profile.
                var env=await library.BrowserEnvironment();
                if(closed || request!=serial)return;
                var options=env.CreateCoreWebView2ControllerOptions();
                options.ProfileName="Playback";
                var created=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).Handle,options);
                if(closed || request!=serial){created.Close();return;}
                controller=created;
                controller.Bounds=new System.Drawing.Rectangle(-600,-420,500,240);
                controller.IsVisible=true;
                core=controller.CoreWebView2;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.PermissionRequested+=(_,args)=>args.State=CoreWebView2PermissionState.Deny;
                core.NewWindowRequested+=(_,args)=>args.Handled=true;
                core.DownloadStarting+=(_,args)=>args.Cancel=true;
                core.LaunchingExternalUriScheme+=(_,args)=>args.Cancel=true;
                core.NavigationStarting+=(_,args)=>{if(args.Uri!="about:blank" && args.Uri!=Current)args.Cancel=true;};
                core.AddWebResourceRequestedFilter(Local+"*",CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested+=(_,args)=>{
                    if(args.Request.Uri==Current)args.Response=env.CreateWebResourceResponse(new MemoryStream(page),200,"OK",
                        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'self'; frame-src https://w.soundcloud.com; script-src 'unsafe-inline' https://w.soundcloud.com; style-src 'unsafe-inline'");
                };
                core.WebMessageReceived+=Message;
                try
                {
                    using var script = new StreamReader(typeof(Widget).Assembly.GetManifestResourceStream("SoundBoost.js")!);
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(script.ReadToEnd());
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
                {
                    // The widget can play normally even if this runtime cannot add the output stage.
                }
            }
            if(request!=serial || closed) return;
            core.IsMuted=true;
            page=Encoding.UTF8.GetBytes(Template.Replace("TRACK_URL",Uri.EscapeDataString(url)));
            core.Navigate(Current);
            _=TimeoutAsync(request);
        }
        finally {guard.Release();library.ReleaseIdle();}
    }
    async Task TimeoutAsync(int id)
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
        if(!closed&&id==serial&&!Loaded)Event?.Invoke("blocked",0);
    }
    void Message(object? sender,CoreWebView2WebMessageReceivedEventArgs args)
    {
        if(closed || args.Source!=Current || core==null)return;
        try
        {
            using var doc=JsonDocument.Parse(args.WebMessageAsJson);
            var msg=doc.RootElement;
            if(msg.ValueKind!=JsonValueKind.Array || msg.GetArrayLength()!=2)return;
            var kind=msg[0].GetString()??"";
            if (kind=="trackInfo")
            {
                var meta=msg[1];
                if (meta.ValueKind==JsonValueKind.Array && meta.GetArrayLength()==2 &&
                    meta[0].ValueKind==JsonValueKind.String && meta[1].ValueKind==JsonValueKind.String)
                {
                    TrackTitle=meta[0].GetString()??"";
                    TrackArtist=meta[1].GetString()??"";
                }
                return;
            }
            if (kind=="spectrum")
            {
                pendingSample=0;
                if (!MeterEnabled || !Playing || msg[1].ValueKind!=JsonValueKind.Array ||
                    msg[1].GetArrayLength()!=bands.Length) return;
                int i=0;
                foreach (var bin in msg[1].EnumerateArray())
                {
                    if (!bin.TryGetSingle(out float db) || !float.IsFinite(db)) return;
                    bands[i++]=Math.Clamp(db,-200,30);
                }
                MeterFrame?.Invoke(bands);
                return;
            }
            var value=msg[1].GetDouble();
            if(!double.IsFinite(value)||value<0)return;
            switch(kind)
            {
                case "ready":
                    if(Loaded) return;
                    Loaded=true; Duration=value; Volume(level); SetSpeed(speed);
                    if(equalizer!=null) SendEqualizer();
                    if(playWhenReady) Play();
                    break;
                case "duration":Duration=value;break;
                case "speed":ActualSpeed=value;return;
                case "noSpeed":speed=ActualSpeed=1;break;
                case "eqApplied":
                case "noEq":
                    if (!Loaded || equalizer==null || value!=eqRevision) return;
                    if (kind=="eqApplied" && EqActive) return;
                    EqActive=kind=="eqApplied";
                    EqUnavailable=!EqActive;
                    break;
                case "play":Playing=true;SetBackground(true);break;
                case "pause":Playing=false;break;
                case "end":Playing=false;Position=Duration;break;
                case "position":
                    if (value!=Position) lastProgress=Environment.TickCount64;
                    Position=value;
                    if (!streamStarted && Playing && value>=1)
                    {
                        streamStarted=true;
                        UpdateVisibility();
                    }
                    break;
                case "blocked":Playing=false;playWhenReady=false;break;
                case "noBoost":break;
                default:return;
            }
            Event?.Invoke(kind,value);
            if (kind is "play" or "pause" or "end" or "blocked") UpdateVisibility();
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException){}
    }
    void Command(string name,double arg=0)
    {
        if(Loaded && core!=null && !closed) core.PostWebMessageAsJson(JsonSerializer.Serialize(new{ name,arg }));
    }
    internal void Volume(double value)
    {
        level=Math.Clamp(value,0,LoopSource.MaxGain * 100);
        if(Loaded && core!=null) {Command("volume",level);core.IsMuted=test||level==0;}
    }
    internal void Meter(bool enabled)
    {
        enabled &= Loaded && Playing && !closed && core!=null;
        if (enabled==MeterEnabled) return;
        MeterEnabled=enabled;
        pendingSample=0;
        UpdateVisibility();
        core!.PostWebMessageAsJson(JsonSerializer.Serialize(new{ name="meter", edges=enabled ? MusicSpectrum.Edges : null }));
    }
    internal void RequestSpectrum()
    {
        if (!MeterEnabled || !Playing || core==null || closed) return;
        long now=Environment.TickCount64;
        // A slow frame or a missing audio graph must not build up an IPC queue.
        if (pendingSample!=0 && now-pendingSample<250) return;
        pendingSample=now;
        core.PostWebMessageAsJson("""{"name":"sample"}""");
    }
    void SetBackground(bool value)
    {
        if (core == null || controller == null || value == background) return;
        background = value;
        try
        {
            core.MemoryUsageTargetLevel = value ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch (Exception ex) when (ex is NotImplementedException or NotSupportedException or System.Runtime.InteropServices.COMException) { }
    }
    internal void UpdateVisibility()
    {
        if (controller==null || closed) return;
        bool minimized = owner.VisualsSuspended;
        // Keep the document visible only until the first audio buffer arrives.
        // The dashboard clock drives the FFT even with the renderer hidden.
        // The widget stops its animation-frame clock when hidden. Request its
        // real position instead, even when JS timers are throttled in the tray.
        // PLAY can precede the first audio buffer. Hiding the frame that
        // early can prevent the initial playback progress event entirely.
        bool visible = !streamStarted || keepRendering;
        if (controller.IsVisible!=visible)
        {
            controller.IsVisible=visible;
            lastProgress=Environment.TickCount64;
        }
        if (visible || !Playing) { positionTimer?.Stop(); return; }
        if (positionTimer==null)
        {
            positionTimer = new DispatcherTimer(DispatcherPriority.Background);
            positionTimer.Tick += (_,_)=>{
                if (Environment.TickCount64-lastProgress > 2800)
                {
                    // Some runtime versions throttle even explicit position requests.
                    keepRendering=true;
                    UpdateVisibility();
                    return;
                }
                core?.PostWebMessageAsJson("""{"name":"position"}""");
            };
        }
        positionTimer.Interval=TimeSpan.FromMilliseconds(minimized ? 1000 : MeterEnabled ? 110 : 240);
        if (!positionTimer.IsEnabled) { lastProgress=Environment.TickCount64; positionTimer.Start(); }
    }
    internal void Play(){playWhenReady=true;Command("play");}
    internal void Pause(){playWhenReady=false;Command("pause");}
    internal void Seek(double seconds) {Position=Math.Clamp(seconds,0,Duration);Command("seek",Position);}
    internal void Stop(bool unload = true)
    {
        positionTimer?.Stop();
        streamStarted=keepRendering=false;
        serial++; Loaded=false; Playing=false;MeterEnabled=false;playWhenReady=false;Duration=Position=0;
        Current=Local+serial;
        pendingSample=0;
        TrackTitle=TrackArtist="";
        EqActive=EqUnavailable=false;
        ActualSpeed=1;
        page = [];
        if (unload)
        {
            if (core != null) core.WebMessageReceived -= Message;
            controller?.Close();
            controller = null;
            core = null;
            background = false;
        }
        else if(core!=null && !closed){UpdateVisibility();SetBackground(false);core.IsMuted=true;core.Navigate("about:blank");}
    }
    public void Dispose()
    {
        closed=true; Stop();
    }
    const string Template="""
<!DOCTYPE html><html><head><meta charset="UTF-8"></head><body style="margin:0">
<script src="https://w.soundcloud.com/player/api.js"></script>
<iframe id="audio" width="100%" height="190" title="SoundCloud" allow="autoplay; encrypted-media" src="https://w.soundcloud.com/player/?url=TRACK_URL&amp;auto_play=false&amp;show_artwork=false&amp;show_comments=false&amp;show_user=false&amp;show_reposts=false&amp;visual=false"></iframe>
<script>
const host=window.chrome.webview;
const notify=(name,arg=0)=>host.postMessage([name,arg]);
const frame=document.getElementById('audio'), cloud='https://w.soundcloud.com';
const w=SC.Widget(frame), E=SC.Widget.Events;
let volume=40, boostReady=false, disabled=false, timeout=0, started=false;
let speed=1, speedTimeout=0;
let eqRevision=0, eqTimer=0, eqPending=false;
function checkEq(){
  if(!started || !eqPending){
    clearTimeout(eqTimer);
    eqTimer=0;
  }else if(!eqTimer){
    eqTimer=setTimeout(()=>{eqTimer=0;notify('noEq',eqRevision)},5000);
  }
}
function applySpeed() {
  clearTimeout(speedTimeout);
  frame.contentWindow.postMessage({npSpeed:speed},cloud);
  if (started && speed!==1) speedTimeout=setTimeout(()=>{
    speed=1;
    frame.contentWindow.postMessage({npSpeed:1},cloud);
    notify('noSpeed');
  },3000);
}
function setGain(){
  frame.contentWindow.postMessage({npGain:disabled?1:Math.max(1,volume/100)},cloud);
}
function unavailable(){
  if(disabled)return;
  disabled=true;
  setGain();
  notify('noBoost');
}
function checkGain(){
  if(started && volume>100 && !boostReady && !disabled){
    if(!timeout)timeout=setTimeout(unavailable,4000);
  }else{
    clearTimeout(timeout);
    timeout=0;
  }
}
window.addEventListener('message',e=>{
  if(e.origin!==cloud || e.source!==frame.contentWindow)return;
  if(e.data?.npActualSpeed===speed) {clearTimeout(speedTimeout);notify('speed',speed)}
  if(Array.isArray(e.data?.npBands) && e.data.npBands.length===16) notify('spectrum',e.data.npBands);
  if(e.data?.npBoost===true){boostReady=true;checkGain()}
  if(eqPending && e.data?.npEqApplied===eqRevision){
    eqPending=false;checkEq();notify('eqApplied',eqRevision);
  }
  if(e.data?.npBoost===false){
    unavailable();
    if(eqRevision){eqPending=false;checkEq();notify('noEq',eqRevision)}
  }
});
let error=false;
w.bind(E.ERROR,()=>{error=true;notify('blocked')});
w.bind(E.READY,()=>w.getCurrentSound(s=>{
  if(error||!s||!s.duration){notify('blocked');return}
  const field=v=>typeof v==='string' ? v.trim().slice(0,240) : '';
  notify('trackInfo',[field(s.title),field(s.publisher_metadata?.artist)||field(s.user?.username)]);
  notify('ready',s.duration/1000);
}));
w.bind(E.PLAY,()=>{notify('play');w.getDuration(d=>notify('duration',d/1000))});
w.bind(E.PAUSE,()=>{started=false;clearTimeout(speedTimeout);checkEq();checkGain();notify('pause')});
let lastPosition=-1;
function position(ms) {
  if(!started && ms>0){started=true;checkEq();checkGain();applySpeed()}
  if(Math.abs(ms-lastPosition)<75 && lastPosition>=0)return;
  lastPosition=ms;
  notify('position',ms/1000);
}
w.bind(E.PLAY_PROGRESS,e=>position(e.currentPosition));
w.bind(E.FINISH,()=>{started=false;checkEq();checkGain();notify('end')});
host.addEventListener('message',e=>{
 const m=e.data;
 if(m.name==='sample') {
   frame.contentWindow.postMessage({npSample:true},cloud);
   return;
 }
 if(m.name==='position') w.getPosition(position);
 if(m.name==='speed') {speed=m.arg;applySpeed()}
 if(m.name==='eq'){
   eqRevision=m.revision;
   eqPending=m.values!==null;
   frame.contentWindow.postMessage({npEq:m.values,npEqRevision:eqRevision},cloud);
   checkEq();
 }
 if(m.name==='meter') frame.contentWindow.postMessage({npMeter:m.edges},cloud);
 if(m.name==='play') w.play();
 if(m.name==='pause') w.pause();
 if(m.name==='volume'){
   volume=m.arg;
   w.setVolume(Math.min(100,volume));
   setGain();
   checkGain();
 }
 if(m.name==='seek') w.seekTo(Math.round(m.arg*1000));
});
</script></body></html>
""";
}
