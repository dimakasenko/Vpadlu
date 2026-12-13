using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NaPovtore;

// Procedural artwork. The traces are phase animations, not audio measurements.
// Reuse the same geometry for each sweep instead of rebuilding sample paths.
public sealed class SignalScope : FrameworkElement
{
    static SolidColorBrush Ink(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+hex));
        brush.Freeze();
        return brush;
    }
    static Pen Line(string color, double width = 1)
    {
        var pen = new Pen(Ink(color), width);
        pen.Freeze();
        return pen;
    }

    static readonly Pen[] Phases = new[] {
        "6F1C0C","82270C","9C350C","B5410F","D4520C","E55E08","F36D03","FF7F09","FF9827",
        "FF7543","FE5C67","FC548D","E24BAA","C35AC5","976AE0","646DEC","427EFC","358DFF"
    }.Select(c=>Line(c,1.15)).ToArray();
    static readonly Pen Axis = Line("B3EEDECB"), Hash = Line("786F6258"), Grid = Line("4E361F");
    static readonly Brush Base = Ink("060405"), Mint = Ink("5EE39B"), Red = Ink("EF221B"),
        Off = Ink("1B0E0D"), White = Ink("F4E8DC"), Amber = Ink("F08724");
    static readonly Typeface Typeface = new(new FontFamily("pack://application:,,,/Vpadlu;component/Fonts/#Share Tech Mono, pack://application:,,,/Vpadlu;component/Fonts/#Shippori Mincho B1, Consolas"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
    static readonly Pen[] Trails = [Line("FFDB83",1.6),Line("FF9827",1.6),Line("FF2D22",1.6)];
    static readonly Pen Pulse = Line("C1FB6FC0");
    readonly Dictionary<(string,Brush),FormattedText> labels = new();
    bool historyReady;
    readonly TranslateTransform sweep = new(), ripple = new();
    readonly ContainerVisual viewport = new();
    readonly DrawingVisual waveLayer = new(), pulseLayer = new();

    public SignalScope()
    {
        ClipToBounds = true;
        // Keep the expensive strokes in their own layers. WPF reuses their
        // textures while moving the layers, and rerasterizes on resize/DPI.
        waveLayer.Transform = sweep;
        pulseLayer.Transform = ripple;
        waveLayer.CacheMode = new BitmapCache();
        pulseLayer.CacheMode = new BitmapCache();
        viewport.Children.Add(waveLayer);
        viewport.Children.Add(pulseLayer);
        AddVisualChild(viewport);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) =>
        index==0 ? viewport : throw new ArgumentOutOfRangeException(nameof(index));
    bool animate;
    double rate=1;
    double level=1;
    double lastUpdate;
    internal void Animate(bool enabled, bool playing)
    {
        double nextRate=playing?1.0:.42;
        if (animate == enabled && nextRate == rate) return;
        animate=enabled;
        rate=nextRate;
        ResetClocks();
    }

    void ResetClocks()
    {
        // Retained transforms can be sampled by the WPF compositor; no UI
        // callback is needed for each point or each display refresh.
        void Start(TranslateTransform target,double from,double to,double period,bool bounce)
        {
            target.BeginAnimation(TranslateTransform.XProperty,null);
            target.X=from;
            if (from==to || !animate || !IsVisible || ActualWidth<=0) return;
            var move = new DoubleAnimation(from,to,TimeSpan.FromSeconds(period/rate))
            {
                AutoReverse=bounce,
                RepeatBehavior=RepeatBehavior.Forever,
                EasingFunction=bounce ? new SineEase { EasingMode=EasingMode.EaseInOut } : null
            };
            Timeline.SetDesiredFrameRate(move,rate==1 ? 60 : 24);
            target.BeginAnimation(TranslateTransform.XProperty,move);
        }
        if (mode==2) Start(sweep,0,-HistoryWidth(ActualWidth),12,false);
        else Start(sweep,0,mode==0 ? -ActualWidth*.22 : 0,4.6,true);
        Start(ripple,0,mode==0 ? -ActualWidth : 0,18,false);
        lastUpdate = Environment.TickCount64;
        phase = 0;
    }
    double phase;
    int mode;
    public bool Compact { get; set; }
    public int Mode
    {
        get => mode;
        set
        {
            if (mode==value) return;
            waveLayer.RenderOpen().Close();
            pulseLayer.RenderOpen().Close();
            viewport.Clip = null;
            historyReady = false;
            mode=value;
            ResetClocks();
            InvalidateVisual();
        }
    }

    internal void Advance(double amplitude=1)
    {
        if (mode==0) return;
        phase=(Environment.TickCount64-lastUpdate)*.001*rate;
        level=amplitude;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        ResetClocks();
        historyReady=false;
        UpdateResolution();
    }

    void UpdateResolution()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        // Supersample thin curves only at low DPI and on smaller surfaces.
        var cache = (BitmapCache)waveLayer.CacheMode;
        cache.RenderAtScale = dpi.DpiScaleX<=1 && ActualWidth*ActualHeight < 600000 ? 1.5 : 1;
    }

    protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi,newDpi);
        labels.Clear();
        UpdateResolution();
        InvalidateVisual();
    }

    static StreamGeometry Graph(double width, Func<double,double> y, int count)
    {
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            ctx.BeginFigure(new Point(0,y(0)),false,false);
            for (int i=1;i<=count;i++)
            {
                double x = (double)i/count;
                ctx.LineTo(new Point(x*width,y(x)),true,true);
            }
        }
        path.Freeze();
        return path;
    }

    void Label(DrawingContext dc,string text,double x,double y,Brush ink)
    {
        if (!labels.TryGetValue((text,ink),out var label))
        {
            label = new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                Typeface,11,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            labels.Add((text,ink),label);
        }
        dc.DrawText(label,new Point(x-label.Width*.5,y));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth,h = ActualHeight;
        if (w < 10 || h < 10) return;
        dc.DrawRectangle(Base,null,new Rect(0,0,w,h));
        dc.PushClip(new RectangleGeometry(new Rect(0,0,w,h)));
        if (mode == 1) Levels(dc,w,h);
        else if (mode == 2) History(dc,w,h);
        else Harmonics(dc,w,h);
        dc.Pop();
    }

    void Harmonics(DrawingContext dc,double w,double h)
    {
        bool axis = !Compact && h>95;
        double top = axis ? 14 : 0, bottom = axis ? h-22 : h;
        double center = (top+bottom)/2, amplitude=(bottom-top)*.39;
        if (axis)
        {
            dc.DrawLine(Axis,new Point(0,top),new Point(w,top));
            dc.DrawLine(Axis,new Point(0,bottom),new Point(w,bottom));
            for (int i=1;i<6;i++)
            {
                double x=w*i/6;
                foreach (double y in new[]{top+12,center,bottom-12})
                {
                    dc.DrawLine(Hash,new Point(x-4,y),new Point(x+4,y));
                    dc.DrawLine(Hash,new Point(x,y-4),new Point(x,y+4));
                }
            }
            for (int i=-5;i<=5;i++)
            {
                double x=w*(.5+i*.087);
                dc.DrawLine(Axis,new Point(x,bottom),new Point(x,bottom+(i==0?6:3)));
                Label(dc,i>0?"+"+i:i.ToString(),x,bottom+5,White);
            }
        }
        double period = w*.82;
        // Draw the vector paths once per size, never per frame. Labels and
        // rulers stay independent of the two translating layers.
        double drift = w*.115;
        double width = w+2*drift;
        using var strokes = waveLayer.RenderOpen();
        for (int i=0;i<Phases.Length;i++)
        {
            double channel = (i-9)/9d;
            double dx = (.54 + channel*.23 - .072*channel*channel)*w+drift;
            var curve = Graph(width, t => center-amplitude*Math.Cos((t*width-dx)*2*Math.PI/period),240);
            strokes.DrawGeometry(null, Phases[i], curve);
        }
        if (!Compact)
        {
            using var pulses = pulseLayer.RenderOpen();
            var carrier = Graph(w*2,x=>center+Math.Sin(x*38*Math.PI)*amplitude*.26,560);
            pulses.PushOpacity(.48);
            pulses.DrawGeometry(null,Pulse,carrier);
            pulses.Pop();
        }
    }

    void Levels(DrawingContext dc,double w,double h)
    {
        int columns = Compact ? 6 : 16, rows = Compact ? 8 : 20;
        double cell = (w-20)/columns, unit = Math.Max(1,(h-33)/rows);
        for (int i=0;i<columns;i++)
        {
            double x=12+cell*i;
            int value=(int)Math.Clamp(10+5*Math.Sin(phase*2.2+i*.74)+3*Math.Sin(phase*3.1-i*.43)
                                      +2*Math.Sin(phase*7+i*.15),1,20);
            value=(int)Math.Ceiling(value*rows/20.0*level);
            for (int j=0;j<rows;j++)
            {
                Brush fill = j>=value ? Off : Compact ? (value<4?Red:Mint) : j>=17 ? Red : j>=14 ? Amber : Mint;
                dc.DrawRectangle(fill,null,new Rect(x,h-23-unit*(j+1),Math.Max(1,cell-4),Math.Max(1,unit-2)));
            }
            Label(dc,(i+1).ToString("00"),x+cell*.5-2,h-19,White);
        }
        dc.DrawLine(Trails[2],new Point(12,h-23-(Compact?3.5:17)*unit),new Point(w-12,h-23-(Compact?3.5:17)*unit));
    }

    static double Offset(double t,int channel)
    {
        double x = t*Math.PI*2;
        return (channel%3)*22 + 10*Math.Sin(2*x+channel) + 4*Math.Sin(7*x-channel) + Math.Sin(43*x+channel);
    }

    double HistoryWidth(double w) => Math.Max(1,w-(!Compact && w>=535 ? 265 : 130));

    void History(DrawingContext dc,double w,double h)
    {
        bool detailed = !Compact && w>=535;
        int channels = Math.Clamp((int)(h/19), 2, 6);
        double width = HistoryWidth(w), pitch = (h-(detailed ? 36 : 6))/channels;
        if (!historyReady)
        {
            viewport.Clip = new RectangleGeometry(new Rect(64,0,width,h));
            using var strokes = waveLayer.RenderOpen();
            strokes.PushTransform(new TranslateTransform(64,0));
            for (int i=0;i<channels;i++)
            {
                double center = 3 + pitch*(i+.5);
                var trace = Graph(width*2,t=>center-pitch*Offset(t*2,i)/245,480);
                strokes.DrawGeometry(null,Trails[i%3],trace);
            }
            strokes.Pop();
            historyReady=true;
        }
        if (detailed)
        {
            for (int i=0;i<=4;i++)
            {
                double x=64+width*i/4;
                dc.DrawLine(Trails[1],new Point(x,h-30),new Point(x,h-25));
                Label(dc,i==4 ? "現在" : (i*3-12)+" s",x,h-20,i==4 ? White : Amber);
            }
        }
        for (int i=0;i<channels;i++)
        {
            int color = i%3;
            double y = 3 + pitch*(i+.5);
            Brush ink = color==0 ? Mint : color==1 ? Amber : Red;
            Label(dc,"CH "+(i+1).ToString("00"),35,y-6,ink);
            var box = new Rect(64,y-.37*pitch,width,.74*pitch);
            dc.DrawRectangle(Off,Grid,box);
            dc.DrawLine(Grid,new Point(box.Left,y),new Point(box.Right,y));
            dc.DrawLine(Trails[1],box.TopRight,box.BottomRight);
            int value = (int)Math.Round(Offset(1+phase/12%1,i));
            Label(dc,value.ToString("+0;-0;0")+"°",box.Right+33,y-6,ink);
            if (detailed)
            {
                var status = new Rect(w-134,y-pitch*.35,119,pitch*.7);
                dc.DrawRectangle(color==2 ? Red : null,color==0 ? Grid : Trails[color],status);
                Label(dc,color switch {0=>"同期",1=>"偏差",_=>"位相逸脱"},w-75,y-8,color==2 ? Base : ink);
            }
            else dc.DrawRectangle(null,Trails[color],new Rect(w-56,y-pitch*.35,46,pitch*.7));
        }
    }
}
