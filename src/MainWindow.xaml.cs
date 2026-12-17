using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;

namespace NaPovtore;
public partial class MainWindow:Window
{
    readonly string folder;
    readonly Library lib;
    internal readonly Widget widget;
    readonly List<SongItem> files=[];
    internal List<SongItem> rows=[];
    internal readonly RecentCache<List<SongItem>> cache = new(24);
    readonly RecentCache<BitmapSource> images = new(64);
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(180)};
    readonly DispatcherTimer infoTimer=new(){Interval=TimeSpan.FromSeconds(6)};
    readonly DispatcherTimer collectionTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMinutes(30)
    };
    CancellationTokenSource? browsing;
    internal string tab="Files";
    string? handle,route;
    string mode="",target="Likes",lastSearch="";
    string? detail,detailTitle;
    int request;
    bool closed, signedIn, testing;
    Action? emptyAction;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int a,ref int v,int l);
    public MainWindow():this(false){}
    internal MainWindow(bool test, string? testFolder = null, bool testGlobalKeys = false)
    {
        testing=test;
        InitializeComponent();
        var area=SystemParameters.WorkArea;
        Width=Math.Min(Width,area.Width-16);
        Height=Math.Min(Height,area.Height-18);
        if(test){WindowStartupLocation=WindowStartupLocation.Manual;Left=-10000;Top=-10000;ShowInTaskbar=false;ShowActivated=false;}
        folder=test ? (testFolder ?? Path.Combine(AppContext.BaseDirectory,"TestSite")) : ProfileFolder();
        RestoreFiles();
        lib=new Library(Root,folder);
        widget=new Widget(this,lib,test);
        widget.Event=PlayerEvent;
        InitializeAppearance();
        InitializeEqualizer();
        InitializeLyrics();
        InitializeWindowControls();
        Gauges.IsVisibleChanged+=(_,_)=>{ if (Gauges.IsVisible) Tick(); };
        if (!testing) InitializeWeather();
        SourceInitialized+=(_,_)=>{int dark=1;DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref dark,4);};
        if (!test || testGlobalKeys) SourceInitialized += (_, _) => InitializeGlobalKeys();
        timer.Tick+=(_,_)=>Tick();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                InterruptPreload();
                lib.ReleaseIdle();
                images.Trim(16);
            }
            else if (!testing && handle!=null && browsing==null && !InWave) StartPreload();
            widget.UpdateVisibility();
            UpdateMotion();
            UpdateClock();
        };
        infoTimer.Tick+=(_,_)=>{Banner.Visibility=Visibility.Collapsed;infoTimer.Stop();};
        collectionTimer.Tick += async (_, _) =>
        {
            if (browsing == null && IsRecommendation(tab, detail) && Connection.Visibility != Visibility.Visible)
                await ShowTab(tab, automatic: true);
        };
        ConfigureVolume();
        Volume.Percent = test ? 0 : VolumeSlider.ReadLevel(Path.GetDirectoryName(folder)!);
        try {handle=Links.Handle(File.ReadAllText(Path.Combine(folder,"collection.txt")));}catch{}
        ApplyVolume();UpdateButtons();
    }
    static string ProfileFolder()
    {
#if VPADLU_PORTABLE
        return Path.Combine(AppContext.BaseDirectory,"Data","Cloud");
#else
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NaPovtore","Cloud");
#endif
    }

    bool started;
    async void Ready(object sender,RoutedEventArgs e)
    {
        if(started)return;started=true;
        var args=Environment.GetCommandLineArgs();
        if(!testing&&args.Length>1&&Supported(args[1])){await AddFiles(args[1..]);return;}
        await ShowTab("Home");
        if (!testing && (handle != null || Directory.Exists(Path.Combine(folder,"Site"))))
            StartPreload();
    }
    void Notify(string msg)
    {
        LikeLogin.Visibility = RetryLike.Visibility = Visibility.Collapsed;
        LikeLogin.Tag = RetryLike.Tag = null;
        Message.Text=Local(msg);Banner.Visibility=Visibility.Visible;infoTimer.Stop();infoTimer.Start();
    }
    void WindowClosed(object? o,EventArgs e)
    {
        EndLyrics();
        if (CommitFx()) SaveAppearance();
        closed=true;request++;browsing?.Cancel();changingLike?.Cancel();timer.Stop();infoTimer.Stop();
        SaveEq();
        CancelPreload();
        EndListening(); StopWave();
        ReleaseGlobalKeys();
        CloseTransport();
        collectionTimer.Stop();
        Release();widget.Dispose();lib.Dispose();
        if (!testing) Volume.SaveLevel(Path.GetDirectoryName(folder)!);
    }
    string librarySection = "Files";
    string Label(string key) => (string)FindResource((key=="Wave" ? "Radio" : key)+"Text");
    static bool IsCollection(string key) => key is "Files" or "Likes" or "Sets" or "Daily" or "Weekly";
    static bool IsRecommendation(string key, string? path) => path == null && key is ("Weekly" or "Daily");
    void SetNav()
    {
        bool home = tab == "Home", library = IsCollection(tab);
        HomePanel.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        BrowserArea.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        DockTrack.Visibility = BrowserArea.Visibility;
        DockQueue.Visibility = HomePanel.Visibility;
        SearchBar.Visibility = tab=="Search" ? Visibility.Visible : Visibility.Collapsed;
        LikesSearchBar.Visibility=InLikes ? Visibility.Visible : Visibility.Collapsed;
        if (!InLikes) { ++filterRevision; LikesQuery.Clear(); }
        CollectionTabs.Visibility = library ? Visibility.Visible : Visibility.Collapsed;
        UpdateQueueConsole();
        if (library) librarySection=tab;
        foreach (var b in new[]{HomeTab,SearchTab,WaveTab,LibraryTab,QueueTab,WeeklyTab,DailyTab,LikesTab,SetsTab,FilesTab})
        {
            bool yes = (string)b.Tag==tab || (b==LibraryTab && library);
            b.Background=yes?Paint("NavActive"):Brushes.Transparent;
            b.Foreground=Paint(yes?"NavText":"Quiet");
            if (yes) b.SetResourceReference(EffectProperty,"ActiveGlow"); else b.Effect=null;
        }
        AdaptMonitor();
    }
    async void GoHome(object sender, MouseButtonEventArgs e) => await ShowTab("Home");
    async void OpenTab(object sender,RoutedEventArgs e)
    {
        CloseHeaderPopups();
        string key = (string)((Button)sender).Tag;
        if (key == "Search") { OpenCatalog(); return; }
        await ShowTab(key=="Library" ? librarySection : key);
    }
    void SelectCatalog(object sender,RoutedEventArgs e) => OpenCatalog();
    void OpenCatalog()
    {
        if (LyricPage.IsVisible) HideLyrics();
        if (EqOverlay.IsVisible) HideEq();
        if (tab != "Search" || Connection.IsVisible)
        {
            if(Query.Text.Length==0) Query.Text = lastSearch;
            _ = ShowTab("Search");
        }
        Query.Focus();
        Query.SelectAll();
    }
    async void Refresh(object sender,RoutedEventArgs e)=>await ShowTab(tab,true,detail,detailTitle);
    async void MoreItems(object sender,RoutedEventArgs e)=>await ShowTab(tab,true,detail,detailTitle,true);
    async void GoUp(object sender,RoutedEventArgs e)=>await ShowTab(tab);
    async void Pick(object sender,RoutedEventArgs e)
    {
        if(e.OriginalSource != sender || ((Button)sender).DataContext is not SongItem item)return;
        if(item.IsPlaylist)await ShowTab(tab,false,new Uri(item.Link).AbsolutePath,item.Name);
        else if(item.Link==current?.Link)TogglePlay(sender,e);
        else await PlayItem(item,tab!="Queue");
    }
    async void StartList(object sender,RoutedEventArgs e)
    {
        if (tab == "Wave") { await ShowTab("Wave",true); return; }
        if(VisibleTracks.FirstOrDefault(x=>!x.IsPlaylist) is {} item)await PlayItem(item,tab!="Queue");
    }
    void BlankState(string title,string text,string button,Action? act)
    {
        Rows.Visibility=More.Visibility=PlayAll.Visibility=Connection.Visibility=Visibility.Collapsed;
        Blank.Visibility=Visibility.Visible;EmptyTitle.Text=Local(title);EmptyText.Text=Local(text);
        EmptyAction.Content=Local(button);emptyAction=act;
        Loading.Visibility=act==null?Visibility.Visible:Visibility.Collapsed;
        EmptyAction.Visibility=act==null?Visibility.Collapsed:Visibility.Visible;
    }
    void EmptyClick(object sender,RoutedEventArgs e)=>emptyAction?.Invoke();
    void SetRows(List<SongItem> data,bool more=false,bool keepPosition=false)
    {
        int previousCount=rows.Count;
        rows=data;
        RefreshHearts(data);
        if(data.Count==0)
        {
            Rows.ItemsSource=null;
            if(tab=="Queue")BlankState("Очередь пуста","Включи трек из поиска или библиотеки.","Найти трек",OpenCatalog);
            else if(tab=="Files")BlankState("Перетащи сюда MP3 или WAV","Можно добавить сразу несколько файлов.","Выбрать файлы",()=>Choose(this,new()));
            else if(tab=="Search")BlankState("Треков не найдено","Попробуй другое название трека или имя исполнителя.","Изменить запрос",()=>{Query.Focus();Query.SelectAll();});
            else BlankState("Здесь пока пусто","Проверь профиль и доступ к этой подборке.","Обновить",()=>Refresh(this,new()));
            return;
        }
        for(int i=0;i<rows.Count;i++)rows[i].Index=i+1;
        Connection.Visibility=Loading.Visibility=Blank.Visibility=Visibility.Collapsed;
        Rows.Visibility=Visibility.Visible;
        if (InLikes)
        {
            More.Visibility=!more || rows.Count>previousCount ? Visibility.Visible : Visibility.Collapsed;
            More.IsEnabled=true;
            More.Content=Local("Ещё");
            ShowLikedTracks(keepPosition || more);
            UpdateButtons();
            return;
        }
        var old=Rows.Items.Count;
        PlayAll.Visibility=rows.Any(x=>!x.IsPlaylist)?Visibility.Visible:Visibility.Collapsed;
        Rows.ItemsSource=rows.ToArray();
        Rows.SelectedItem=rows.FirstOrDefault(x=>x.Link==current?.Link);
        if(!keepPosition)Rows.ScrollIntoView(rows[more?Math.Min(rows.Count-1,old):0]);
        More.Visibility=tab!="Queue"&&tab!="Wave"&&tab!="Files"&&tab!="Weekly"&&tab!="Daily"&&(!more||rows.Count>old)?Visibility.Visible:Visibility.Collapsed;
        More.IsEnabled=true;More.Content=Local("Ещё");
        Sub.Text=(tab=="Files"?Local("На компьютере"):tab=="Search"?lastSearch:handle!=null?"SoundCloud  /  @"+handle:"SoundCloud")+"   ·   "+rows.Count;
        UpdateButtons();
    }
    void ShowQueue()
    {
        SetRows(queue);
        PlayAll.Visibility = Visibility.Collapsed;
        int n = current == null ? -1 : queue.IndexOf(current);
        Sub.Text = $"{n+1:D2}  /  {queue.Count:D2}";
        if (n>=0) Rows.ScrollIntoView(queue[n]);
    }

    internal async Task ShowTab(string key,bool reload=false,string? path=null,string? title=null,bool more=false,bool automatic=false)
    {
        if(closed)return;

        if (wave is { Started:false })
        {
            if (key == "Wave" && !reload) return;
            StopWave();
        }
        bool recommendation = IsRecommendation(key, path);
        bool keepVisible = recommendation && tab == key && detail == null && Rows.Visibility == Visibility.Visible;
        collectionTimer.Stop();
        if (recommendation) collectionTimer.Start();
        Connection.Visibility=Visibility.Collapsed;
        tab=key;detail=path;detailTitle=title;SetNav();
        if (!automatic && !more) Reveal(key=="Home" ? HomePanel : LibraryArea);
        int id=++request;browsing?.Cancel();
        browsing = null;
        Up.Visibility=path==null?Visibility.Collapsed:Visibility.Visible;
        Reload.Visibility=key is "Files" or "Wave" or "Queue" or "Home"?Visibility.Collapsed:Visibility.Visible;
        PlayAllText.Text = Local("Слушать");
        PlayAll.ToolTip = null;
        TitleText.Text=title??Label(tab);
        if (!keepVisible && !(more && InLikes)) Sub.Text=key=="Files"?Local("MP3 и WAV"):"SoundCloud";
        if(current==null)UpdateButtons();
        if(key=="Home")
        {
            lib.ReleaseIdle();
            rows = [];
            Rows.ItemsSource = null;
            UpdateButtons();
            return;
        }
        if(key=="Queue") { ShowQueue(); return; }
        if(key=="Wave"){InterruptPreload();await OpenWave(reload,id);return;}
        if(key=="Files"){lib.ReleaseIdle();SetRows(files);return;}
        if (key=="Search" && lastSearch.Length==0)
        {
            rows=[];
            Reload.Visibility=Visibility.Collapsed;
            Sub.Text="SoundCloud";
            BlankState("Поиск музыки", "Введи название трека или имя исполнителя и нажми Enter.",
                "Ввести запрос", () => Query.Focus());
            return;
        }
        if(!more && !keepVisible){rows=[];BlankState("Загружаю музыку…","SoundCloud","",null);}
        else if(more){More.IsEnabled=false;More.Content=Local("Загрузка…");}
        using var cts = new CancellationTokenSource();
        browsing = cts;
        var token = cts.Token;
        try
        {
            if (IsPreloadedTab(key,path) && !more) await PrioritizeCollection(key,token);
            else InterruptPreload();
            token.ThrowIfCancellationRequested();
            if(key!="Search"&&handle==null&&(!signedIn || key is "Weekly" or "Daily"))
            {
                var user=await lib.Discover(token);
                if(id!=request)return;
                if(user==null){ ShowConnection(key);return; }
                handle=user;signedIn=true;SetNav();
            }
            if(key is "Daily" or "Weekly" && handle==null) {ShowConnection(key);return;}
            string userPath=signedIn?"/you":"/"+handle;
            mode=path!=null||key is "Daily" or "Weekly"?"detail":key.ToLowerInvariant();
            route=path??(key switch{
                "Weekly" or "Daily" or "Likes"=>CollectionRoute(key),"Sets"=>userPath+"/sets",
                _=>"/search/sounds?q="+Uri.EscapeDataString(lastSearch)});
            string address=route;
            if (cache.TryGetValue(address, out var previous))
            {
                if (!reload && (!IsPreloadedTab(key,path) || IsFresh(address) && (!recommendation || prefetched.Remove(address))))
                {
                    SetRows(previous);
                    return;
                }
                if (!more && (recommendation || key is "Search" or "Likes") && !keepVisible)
                {
                    SetRows(previous);
                    keepVisible = true;
                }
            }
            var list=await lib.ReadAsync(address,mode,more,token,rows.Count);
            if(id!=request)return;
            if(list.Count==0&&signedIn&&handle!=null&&key is "Likes" or "Sets" &&path==null)
            {
                list=await lib.ReadAsync("/"+handle+"/"+mode,mode,more,token,rows.Count);
                if(id!=request)return;
                if(list.Count>0)Notify("Показываю открытые записи профиля.");
            }
            if (signedIn && key=="Likes" && path==null) ApplyLikes(list,!more);
            if (IsPreloadedTab(key,path) && !more && list.Count>0) { MarkFresh(address); prefetched.Remove(address); }
            if(more)list=rows.Concat(list).DistinctBy(x=>x.Link).ToList();
            if((key=="Likes" && path==null) || recommendation) ExcludeFromWave(list);
            if (keepVisible && list.Count == 0)
            {
                if (reload) Notify("SoundCloud пока не вернул треки. Показываю предыдущий список.");
                return;
            }
            if (keepVisible && rows.Select(TrackInfo).SequenceEqual(list.Select(TrackInfo))) return;
            if(list.Count!=0) cache[address]=list;
            SetRows(list,more,keepPosition:keepVisible);
        }
        catch(OperationCanceledException){}
        catch(UnauthorizedAccessException){if(id==request && !(automatic && keepVisible))ShowConnection(key);}
        catch(Exception ex)
        {
            if(id!=request)return;
            string reason=ex is InvalidDataException?ex.Message:key=="Search"?"Проверь подключение к SoundCloud и повтори поиск.":"Проверь подключение к SoundCloud или попробуй другой профиль.";
            if(more){More.Content=Local("Ещё");More.IsEnabled=true;Notify(reason);return;}
            if (keepVisible)
            {
                if (reload) Notify(reason);
                return;
            }
            BlankState("Список недоступен",reason,"Повторить",()=>Refresh(this,new()));
        }
        finally
        {
            if (ReferenceEquals(browsing, cts)) browsing = null;
            if (id==request && !testing && handle!=null && !InWave && !more && !automatic) StartPreload(key);
            if (tab is "Files" or "Home" or "Queue" or "Daily" or "Weekly" || WindowState == WindowState.Minimized) lib.ReleaseIdle();
        }
    }
    static (string Link, string Name, string Artist, string Artwork) TrackInfo(SongItem item) =>
        (item.Link, item.Name, item.Artist, item.Artwork);
    void Typing(object sender,TextChangedEventArgs e)
    {
        if(ClearQuery==null)return;
        bool blank=Query.Text.Length==0;
        if (!blank && tab=="Search" && !closed) _=lib.PrepareSearch();
        SearchHint.Visibility=blank?Visibility.Visible:Visibility.Collapsed;
        ClearQuery.Visibility=!blank?Visibility.Visible:Visibility.Collapsed;
    }
    void QueryKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;Search(sender,e);}}
    async void Search(object sender,RoutedEventArgs e)
    {
        if(string.IsNullOrWhiteSpace(Query.Text)){OpenCatalog();return;}
        lastSearch=Query.Text.Trim();SearchButton.Focus();await ShowTab("Search",true);
    }
    void ClearSearch(object sender,RoutedEventArgs e)
    {
        Query.Clear();
        if (tab=="Search")
        {
            lastSearch="";
            _=ShowTab("Search");
        }
        Query.Focus();
    }
    void ShowConnection(string key)
    {
        if (wave is { Started:false }) StopWave();
        collectionTimer.Stop();
        request++;browsing?.Cancel();
        target=key is "Likes" or "Weekly" or "Daily" or "Sets" ? key : "Likes";
        tab=target; detail=detailTitle=null;
        SetNav();
        Rows.Visibility=More.Visibility=Blank.Visibility=PlayAll.Visibility=Reload.Visibility=Up.Visibility=Visibility.Collapsed;
        Connection.Visibility=Visibility.Visible;
        LikesSearchBar.Visibility=Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        Profile.Text=handle??"";ProfileInfo.Text="";
        TitleText.Text=Label(target);Sub.Text="SoundCloud";
    }
    void AccountClick(object sender,RoutedEventArgs e)=>ShowConnection(tab);
    void HandleKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;UseProfile(sender,e);}}
    void ProfileChanged(object sender,TextChangedEventArgs e)=>ProfileHint.Visibility=Profile.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    async void UseProfile(object sender,RoutedEventArgs e)
    {
        if(Links.Handle(Profile.Text) is not string nick){ProfileInfo.Text=eva?"ユーザー名を入力してください。":"Нужен ник из адреса профиля, без почты и пароля.";return;}
        EndListening(); StopWave(); ResetLikes();
        handle=nick;signedIn=false;cache.Clear();
        try {RustCore.SaveText(Path.Combine(folder,"collection.txt"),nick);}catch{}
        await ShowTab(target,true);
    }
    async Task ShowSoundCloudSignIn()
    {
        var env=await lib.BrowserEnvironment();
        if(closed)return;
        var web=new WebView2();
        string title=eva?"ログイン · soundcloud.com":"Вход · soundcloud.com";
        var dialog=new Window {Owner=this,Title=title,Background=Paint("Ground"),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(SystemParameters.WorkArea.Width-14,1080),Height=Math.Min(SystemParameters.WorkArea.Height-20,800)};
        var panel=new DockPanel();
        var done=new Button{Content=eva?"プレーヤーに戻る":"Готово  ·  Вернуться в плеер",Margin=new Thickness(9),Height=36,Width=254,Background=Paint("NavActive"),Foreground=Paint("NavText"),Style=(Style)FindResource(typeof(Button))};
        done.Click+=(_,_)=>dialog.Close();
        DockPanel.SetDock(done,Dock.Bottom);panel.Children.Add(done);panel.Children.Add(web);dialog.Content=panel;
        dialog.Loaded+=async (_,_)=>{
            try{
                await web.EnsureCoreWebView2Async(env);
                if(!dialog.IsVisible)return;
                Library.Limit(web.CoreWebView2);
                web.CoreWebView2.IsMuted=true;
                web.ZoomFactor=.85;
                web.CoreWebView2.Navigate("https://soundcloud.com/signin");
            }catch{if(dialog.IsVisible)dialog.Close();}
        };
        dialog.ShowDialog();web.Dispose();
    }
    async void SignIn(object sender,RoutedEventArgs e)
    {
        bool fromHeart = sender == LikeLogin;
        var requested = fromHeart ? LikeLogin.Tag as SongItem : null;
        LikeLogin.Tag=null;
        InterruptPreload();
        string destination = fromHeart ? tab : target;
        Login.IsEnabled=false;
        try
        {
            await ShowSoundCloudSignIn();
            if(closed)return;
            var profile = await lib.Discover(CancellationToken.None);
            if (closed) return;
            if (profile == null)
            {
                Notify("Вход в SoundCloud не подтверждён. Профиль оставлен без изменений.");
                return;
            }
            bool keepWave = fromHeart && InWave && (handle == null || handle == profile);
            if (!keepWave) { EndListening(); StopWave(); }
            ResetLikes();
            handle=profile;signedIn=true;cache.Clear();SetNav();
            try{File.Delete(Path.Combine(folder,"collection.txt"));}catch{}
            if (fromHeart && destination == "Wave" && !keepWave)
                OpenCatalog();
            else if (!fromHeart || (destination != "Wave" && destination != "Files"))
                await ShowTab(destination, true, fromHeart ? detail : null, fromHeart ? detailTitle : null);
            if (requested!=null) await ChangeLike(requested,true);
            else if (fromHeart) Notify("Вход выполнен. Нажми на сердце нужного трека.");
            StartPreload();
        }
        catch{Notify("Не удалось открыть вход в SoundCloud. Проверь WebView2.");}
        finally{Login.IsEnabled=true;}
    }
    async void ClearAccount(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show(this,eva?"このプレーヤーのログイン情報を削除しますか？":"Забыть профиль и вход в SoundCloud только в этом плеере?",Brand,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try
        {
            EndListening(); StopWave(); ResetLikes(); Taste.Forget(); taste = null;
            if(current?.FilePath==null){widget.Stop();ResetNow();}
            await lib.ForgetAsync();
            File.Delete(Path.Combine(folder,"collection.txt"));
            handle=null;signedIn=false;cache.Clear();images.Clear();Profile.Clear();SetNav();ProfileInfo.Text=eva?"ログアウトしました。":"Профиль отключён.";
        }
        catch{Notify("Не удалось очистить сеанс. Повтори попытку.");}
    }
    void ArtReady(object s,RoutedEventArgs e){if(s is Image i)Picture(i,i.DataContext as SongItem);}
    void ArtChanged(object s,DependencyPropertyChangedEventArgs e){if(s is Image i)Picture(i,e.NewValue as SongItem);}
    void Picture(Image view,SongItem? item)
    {
        if(item==null||item.Artwork.Length==0) { view.Source=null; return; }
        try
        {
            if(!images.TryGetValue(item.Artwork,out var bmp))
            {
                var image=new BitmapImage();
                image.DownloadFailed+=(_,_)=>{};
                image.DecodeFailed+=(_,_)=>{};
                image.BeginInit();
                image.CacheOption=BitmapCacheOption.OnLoad;
                image.UriSource=new Uri(item.Artwork);
                image.DecodePixelWidth=96;
                image.EndInit();
                images[item.Artwork]=bmp=image;
            }
            if (view.Source!=bmp) view.Source=bmp;
        }catch{view.Source=null;}
    }
}
