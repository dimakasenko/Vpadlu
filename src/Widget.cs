using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace NaPovtore;

internal sealed class Widget(Window owner,Library library,bool test) : IDisposable
{
    const string Local="https://player.napovtore.example/track/";
    CoreWebView2Controller? controller;
    CoreWebView2? core;
    int serial;
    double level;
    bool closed;
    byte[] page=[];
    internal Action<string,double>? Event;
    internal bool Loaded {get; private set;}
    internal bool Playing {get; private set;}
    internal double Duration {get;private set;}
    internal double Position {get;private set;}
    internal CoreWebView2? Player=>core;
    internal bool ActualAudio=>core?.IsDocumentPlayingAudio==true;
    bool playWhenReady;
    string Current=>Local+serial;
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
                var env=await CoreWebView2Environment.CreateAsync(userDataFolder:Path.Combine(library.BasePath,"Sound"),options:new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
                if(closed || request!=serial)return;
                var created=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).Handle);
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
        finally {guard.Release();}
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
            var value=msg[1].GetDouble();
            if(!double.IsFinite(value)||value<0)return;
            switch(kind)
            {
                case "ready":
                    if(Loaded) return;
                    Loaded=true; Duration=value; Volume(level);
                    if(playWhenReady) Play();
                    break;
                case "duration":Duration=value;break;
                case "play":Playing=true;break;
                case "pause":Playing=false;break;
                case "end":Playing=false;Position=Duration;break;
                case "position":Position=value;break;
                case "blocked":Playing=false;playWhenReady=false;break;
                case "noBoost":break;
                default:return;
            }
            Event?.Invoke(kind,value);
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
    internal void Play(){playWhenReady=true;Command("play");}
    internal void Pause(){playWhenReady=false;Command("pause");}
    internal void Seek(double seconds) {Position=Math.Clamp(seconds,0,Duration);Command("seek",Position);}
    internal void Stop(bool unload = true)
    {
        serial++; Loaded=false; Playing=false;playWhenReady=false;Duration=Position=0;
        page = [];
        if (unload)
        {
            if (core != null) core.WebMessageReceived -= Message;
            controller?.Close();
            controller = null;
            core = null;
        }
        else if(core!=null && !closed){core.IsMuted=true;core.Navigate("about:blank");}
    }
    public void Dispose()
    {
        closed=true; Stop();
    }
    const string Template="""
<!DOCTYPE html><html><head><meta charset="UTF-8"></head><body style="margin:0">
<script src="https://w.soundcloud.com/player/api.js"></script>
<iframe id="audio" width="100%" height="190" title="SoundCloud" allow="autoplay; encrypted-media" src="https://w.soundcloud.com/player/?url=TRACK_URL&amp;auto_play=false&amp;show_artwork=true&amp;show_comments=false&amp;visual=false"></iframe>
<script>
const host=window.chrome.webview;
const notify=(name,arg=0)=>host.postMessage([name,arg]);
const frame=document.getElementById('audio'), cloud='https://w.soundcloud.com';
const w=SC.Widget(frame), E=SC.Widget.Events;
let volume=40, boostReady=false, disabled=false, timeout=0, started=false;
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
  if(e.data?.npBoost===true){boostReady=true;checkGain()}
  if(e.data?.npBoost===false)unavailable();
});
let error=false;
w.bind(E.ERROR,()=>{error=true;notify('blocked')});
w.bind(E.READY,()=>w.getCurrentSound(s=>{
  if(error||!s||!s.duration){notify('blocked');return}
  notify('ready',s.duration/1000);
}));
w.bind(E.PLAY,()=>{notify('play');w.getDuration(d=>notify('duration',d/1000))});
w.bind(E.PAUSE,()=>{started=false;checkGain();notify('pause')});
w.bind(E.PLAY_PROGRESS,e=>{
  if(!started && e.currentPosition>0){started=true;checkGain()}
  notify('position',e.currentPosition/1000);
});
w.bind(E.FINISH,()=>{started=false;checkGain();notify('end')});
host.addEventListener('message',e=>{
 const m=e.data;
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
