using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NaPovtore;

// Build-time adapter for the existing XAML. Only vectors, font properties and
// control bounds ship in the Rust binary. No screen captures are used as UI.
static class Layout
{
    static MainWindow w = null!;
    static string output = "";
    static readonly List<object> commands = new();
    static readonly Dictionary<string,object> screens = new();
    static int chrome;
    static double N(double n) => Math.Round(n, 3);
    static double[] R(Rect rect) => [N(rect.X),N(rect.Y),N(rect.Width),N(rect.Height)];
    static uint ColorOf(Brush? b, double opacity = 1)
    {
        if (b == null) return 0;
        var c=b switch {
            SolidColorBrush solid => solid.Color,
            GradientBrush grad => grad.GradientStops.First().Color,
            DrawingBrush d when d.Drawing is GeometryDrawing g => Color.FromArgb(110,255,255,255),
            _ => Colors.Transparent
        };
        return ((uint)Math.Round(c.A*b.Opacity*opacity)<<24)|((uint)c.R<<16)|((uint)c.G<<8)|c.B;
    }

    static void Draw(Drawing drawing, Matrix transform, double opacity, string id)
    {
        if (drawing is DrawingGroup group) {
            if(group.Transform!=null) transform.Prepend(group.Transform.Value);
            foreach(var child in group.Children) Draw(child,transform,opacity*group.Opacity,id);
            return;
        }
        if (drawing is not GeometryDrawing shape || shape.Geometry == null) return;
        var fill=ColorOf(shape.Brush,opacity);
        var stroke=ColorOf(shape.Pen?.Brush,opacity);
        if((fill|stroke)<0x01000000) return;
        var width=N((shape.Pen?.Thickness??0)*Math.Abs(transform.M11));
        var geo=shape.Geometry;
        if(geo.Bounds.IsEmpty) return;
        var rect=R(new MatrixTransform(transform).TransformBounds(geo.Bounds));
        if(geo is RectangleGeometry box && box.RadiusX==0 && transform.M12==0 && transform.M21==0) {
            commands.Add(new {id,rect,fill,stroke,width});
            return;
        }
        var segments=new List<double[]>();
        var flat=geo.GetFlattenedPathGeometry(.18,ToleranceType.Absolute);
        foreach (var fig in flat.Figures) {
            List<double> path=new();
            void Put(Point p) {
                var a=transform.Transform(flat.Transform?.Transform(p)??p);
                path.Add(N(a.X));path.Add(N(a.Y));
            }
            Put(fig.StartPoint);
            foreach (var part in fig.Segments) {
                if(part is LineSegment l) Put(l.Point);
                if(part is PolyLineSegment poly) foreach(var p in poly.Points) Put(p);
            }
            if(fig.IsClosed) Put(fig.StartPoint);
            if(path.Count>=4) segments.Add(path.ToArray());
        }
        if(segments.Count>0) commands.Add(new {id,rect,fill,stroke,width,path=segments});
    }

    static void Walk(Visual node, string id="", double opacity=1)
    {
        if (node is UIElement {Visibility: not Visibility.Visible}) return;
        if (node is FrameworkElement f) {
            if(f==w.FilmLayer || f==w.Banner || f==w.Upcoming) return;
            if (f is Button b) {
                if(b.Name.Length>0) id=b.Name;
                else if(w.EqPresets.Children.Contains(b)) id="Preset"+w.EqPresets.Children.IndexOf(b);
                else if(w.SpeedChoices.Children.Contains(b)) id="Speed"+w.SpeedChoices.Children.IndexOf(b);
                else if(b.Width==40 && b.Height==32) id=chrome++==0?"MinButton":"CloseButton";
                else if(id=="LyricPage") id="CloseLyrics";
                else if(id=="ThemePicker") id="CloseTheme";
                else if(id=="SourcePanel") id="OpenQueue";
            } else if (f.Name.Length>0 && f.Name is not ("fill" or "hot" or "ButtonSurface" or "PART_Track" or "heart" or "PlayIcon" or "MaxSymbol" or "SpeakerIcon" or "EvaSpeed" or "LikesLabel")) id=f.Name;
            if (f is Slider slider && slider.Name=="") id="Band"+Array.IndexOf(((Slider[])Field("eqSliders")!),slider);
            var rel=f.TransformToAncestor(w.WindowFrame);
            var bounds=rel.TransformBounds(new Rect(f.RenderSize));
            var rect=R(bounds);
            bool hit=f is Button or Slider or TextBox or SegmentClock or SignalScope || f==w.DockTrack || f==w.QueueConsole;
            if (hit || f.Name!="" && f.Name==id) commands.Add(new {id,rect,hit,box=true});
            if (f is Slider or TextBox or SegmentClock or SignalScope || f==w.EqGraph) return;
            if(f is TextBlock t) {
                var font=t.FontFamily.Source.Replace(",,,", "").Split(',').First().Split('#').Last().Trim();
                double scale=f.ActualHeight>0?bounds.Height/f.ActualHeight:1;
                commands.Add(new{id,rect,fill=ColorOf(t.Foreground,opacity),text=t.Text,font,size=N(t.FontSize*scale),weight=t.FontWeight.ToOpenTypeWeight(),align=(int)t.TextAlignment});
                return;
            }
        }
        var tr=node.TransformToAncestor(w.WindowFrame);
        var origin=tr.Transform(new Point());
        var dx=tr.Transform(new Point(1,0))-origin;
        var dy=tr.Transform(new Point(0,1))-origin;
        var m=new Matrix(dx.X,dx.Y,dy.X,dy.Y,origin.X,origin.Y);
        if(VisualTreeHelper.GetDrawing(node) is DrawingGroup g) Draw(g,m,opacity,id);
        foreach(var child in Enumerable.Range(0,VisualTreeHelper.GetChildrenCount(node)).Select(i=>VisualTreeHelper.GetChild(node,i)).OfType<Visual>().OrderBy(c=>c is UIElement e?Panel.GetZIndex(e):0))
            Walk(child,id,opacity);
    }
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static object? Field(string key)=>typeof(MainWindow).GetField(key,Flags)!.GetValue(w);
    static void Call(string key,params object?[] args)=>typeof(MainWindow).GetMethod(key,Flags)!.Invoke(w,args);
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    // Record independent horizontal and vertical constraints while WPF can
    // still measure grids, padding, fixed columns and right-aligned controls.
    // These are numeric deltas, no WPF objects are needed by the player.
    static async Task Scene(string name, FrameworkElement? root=null)
    {
        double x=w.Width,y=w.Height;
        async Task<JsonObject[]> Sample(double width,double height) {
            w.Width=width; w.Height=height;
            w.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            commands.Clear(); chrome=0;
            Walk(root??w.WindowFrame);
            return commands.Select(cmd=>JsonSerializer.SerializeToNode(cmd)!.AsObject()).ToArray();
        }
        var original=await Sample(x,y);
        const int dw=80,dh=80;
        var wider=await Sample(x+dw,y);
        var taller=await Sample(x,y+dh);
        w.Width=x;w.Height=y;w.UpdateLayout();
        static Dictionary<string,Queue<JsonObject>> Index(JsonObject[] ops) =>
            ops.GroupBy(a=>a["id"]!.ToString()).ToDictionary(g=>g.Key,g=>new Queue<JsonObject>(g));
        var columns=Index(wider); var rows=Index(taller);
        foreach(var cmd in original) {
            string key=cmd["id"]!.ToString();
            if(!columns.TryGetValue(key,out var col)||!rows.TryGetValue(key,out var row)
                ||!col.TryDequeue(out var across)||!row.TryDequeue(out var down))continue;
            double[] Delta(JsonObject other,int scale) {
                if(cmd["box"]?.ToString()!=other["box"]?.ToString()||cmd["text"]?.ToString()!=other["text"]?.ToString())return [0,0,0,0];
                return Enumerable.Range(0,4).Select(i=>{
                    var n=(other["rect"]![i]!.GetValue<double>()-cmd["rect"]![i]!.GetValue<double>())/scale;
                    return Math.Abs(n)>1.05?0:N(n);
                }).ToArray();
            }
            var delta=Delta(across,dw).Concat(Delta(down,dh)).ToArray();
            if(delta.Any(n=>n!=0))cmd["delta"]=JsonSerializer.SerializeToNode(delta);
        }
        screens[name]=original;
    }
    static void Reference(string file)
    {
        var root=w.WindowFrame;
        var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc=new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var stream=File.Create(Path.Combine(output,file+".png"));enc.Save(stream);
    }
    static async Task Export(string theme,int x,int y)
    {
        var name=$"{theme}-{x}-{y}";
        screens.Clear();
        var folder=Directory.CreateTempSubdirectory("VpadluLayout-");
        try {
            File.WriteAllText(Path.Combine(folder.FullName,"appearance.txt"),theme+"\n#F1F4F7\n0,0,0\n50,50,50");
            w=new MainWindow(true,folder.FullName){Width=x,Height=y};
            // Only the dashboard owns a clock in the native player. Remove the
            // compact host before measuring so the header reclaims its column.
            ((Panel)w.MonitorSpace.Parent).Children.Remove(w.MonitorSpace);
            // The native lists start with cover art, without a row number column.
            var dock=(DockPanel)w.Rows.Parent;
            var header=(Grid)dock.Children.OfType<Border>().First().Child;
            foreach (var label in header.Children.OfType<TextBlock>()) {
                if (label.Text=="番号") label.Visibility=Visibility.Collapsed;
                else label.Margin=new Thickness(69,0,0,0);
            }
            header.Children.OfType<System.Windows.Shapes.Rectangle>().First().Margin=new Thickness(11,0,0,0);
            w.Show();
            await w.ShowTab("Home");
            await Task.Delay(450);
            await Scene("Home");
            Reference(name);
            w.StartSearch.Visibility=Visibility.Collapsed;
            w.DashboardArtist.Text="Artist";
            w.DashboardArtist.Visibility=Visibility.Visible;
            w.DashboardTitle.Text="Track";
            w.DashboardTitle.FontFamily=new FontFamily("Segoe UI");
            w.ToggleUpcoming.Visibility=Visibility.Visible;
            await Scene("Track",w.TrackModule);
            w.ToggleUpcoming.Visibility=Visibility.Collapsed;
            w.StartSearch.Visibility=Visibility.Visible;w.DashboardArtist.Visibility=Visibility.Collapsed;
            w.DashboardTitle.Text="楽曲選択";w.DashboardTitle.FontFamily=(FontFamily)w.FindResource("DisplayFace");
            Call("SetInstrument",1);
            await Scene("Expanded");
            Call("SetInstrument",new object?[]{null});
            Click(w.ThemeButton);await Scene("Theme",w.ThemePicker);
            Click(w.EqButton);await Scene("Eq",w.EqOverlay);
            Click((Button)w.EqPresets.Children[1]);await Scene("Surround",w.EqOverlay);
            Click(w.EqClose);
            Click(w.SpeedButton);await Scene("Speed",w.SpeedPicker);
            Call("HideSpeed");
            Click(w.LyricsButton);await Scene("Lyrics",w.LyricPage);
            Click(w.LyricsButton);
            foreach(var tab in new[]{"Files","Queue","Search"}) {
                await w.ShowTab(tab);
                await Scene(tab);
                w.Blank.Visibility=Visibility.Collapsed;
                w.Rows.Visibility=Visibility.Visible;
                w.PlayAll.Visibility=Visibility.Visible;
                w.PlayAll.IsEnabled=true;
                await Scene(tab+"List");
                if(tab=="Queue"){
                    w.QueueConsole.Visibility=Visibility.Visible;
                    await Scene("QueuePlaying");
                    w.QueueConsole.Visibility=Visibility.Collapsed;
                }
                if(tab=="Search"){
                    w.ClearQuery.Visibility=Visibility.Visible;
                    await Scene("ClearQuery",w.ClearQuery);
                    w.ClearQuery.Visibility=Visibility.Collapsed;
                }
            }
            await w.ShowTab("Files");
            w.LikesSearchBar.Visibility=Visibility.Visible;
            w.Reload.Visibility=Visibility.Visible;
            w.Blank.Visibility=Visibility.Collapsed;
            w.LikesSearchBar.Visibility=Visibility.Collapsed;
            w.Connection.Visibility=Visibility.Visible;
            await Scene("Connection");
            w.Connection.Visibility=Visibility.Collapsed;
            w.PlayAll.Visibility=Visibility.Visible;
            w.More.Visibility=Visibility.Visible;
            await Scene("Collection");
            w.Up.Visibility=Visibility.Visible;
            await Scene("Detail");
            w.Up.Visibility=Visibility.Collapsed;
            w.LikesSearchBar.Visibility=Visibility.Visible;
            await Scene("Likes");
            w.ClearLikesQuery.Visibility=Visibility.Visible;
            await Scene("ClearLikesQuery",w.ClearLikesQuery);
            await Scene("LikesSearch",w.LikesSearchBar);

            var palette= new Dictionary<string,uint>();
            foreach(ResourceDictionary dict in w.Resources.MergedDictionaries)
                foreach(var k in dict.Keys.OfType<string>()) if(dict[k] is SolidColorBrush b) palette[k]=ColorOf(b);
            w.Close();
            using var stream=File.Create(Path.Combine(output,name+".gz"));
            using var zip=new GZipStream(stream,CompressionLevel.SmallestSize);
            JsonSerializer.Serialize(zip,new{screens,palette});
            Console.WriteLine(name);
        } finally {folder.Delete(true);}
    }

    [STAThread] static int Main(string[] args)
    {
        output=Directory.CreateDirectory(args[0]).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try {
                foreach(string theme in new[]{"EvaOriginal","Modern","Mono"})
                    foreach(var (x,y) in new[]{(1190,838),(794,575),(1480,930),(794,838),(1190,575)}) await Export(theme,x,y);
                app.Shutdown(0);
            } catch(Exception ex){Console.Error.WriteLine(ex); app.Shutdown(1);}
        };
        return app.Run();
    }
}
