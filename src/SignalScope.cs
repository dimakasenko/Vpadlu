using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NaPovtore;

// The decorative wave scrolls independently of the live meters and history.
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

    Pen[] Phases = null!;
    Pen Axis = null!, Hash = null!, Grid = null!, Pulse = null!;
    Brush Base = null!, Mint = null!, Red = null!, Off = null!, White = null!, Amber = null!;
    Typeface Typeface = null!;
    Pen[] Trails = null!;
    Pen[] phaseGlow=[],trailGlow=[];
    static Pen[] Halos(Pen[] lines,double width,double strength)
    {
        return lines.Select(line=>{
            var brush=line.Brush.Clone();
            brush.Opacity*=strength;
            var pen=new Pen(brush,width) { LineJoin=PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }).ToArray();
    }

    void OriginalPalette()
    {
        Phases = new[] {
            "6F1C0C","82270C","9C350C","B5410F","D4520C","E55E08","F36D03","FF7F09","FF9827",
            "FF7543","FE5C67","FC548D","E24BAA","C35AC5","976AE0","646DEC","427EFC","358DFF"
        }.Select(c=>Line(c,1.15)).ToArray();
        Axis = Line("B3EEDECB"); Hash = Line("786F6258"); Grid = Line("4E361F");
        Base = Ink("060405"); Mint = Ink("5EE39B"); Red = Ink("EF221B");
        Off = Ink("1B0E0D"); White = Ink("F4E8DC"); Amber = Ink("F08724");
        Typeface = new(new FontFamily("pack://application:,,,/Vpadlu;component/Fonts/#Share Tech Mono, pack://application:,,,/Vpadlu;component/Fonts/#Shippori Mincho B1, Consolas"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
        Trails = [Line("FFDB83",1.6),Line("FF9827",1.6),Line("FF2D22",1.6)];
        Pulse = Line("C1FB6FC0");
    }

    (Brush? fill, Pen edge)[]? cells;
    internal void SetPalette(bool original,bool modern,Func<string,Brush> paint,FontFamily font)
    {
        cells=null;
        if (original) OriginalPalette();
        else
        {
            static Pen Stroke(Brush ink,double width=1)
            {
                var pen=new Pen(ink,width);
                pen.Freeze();
                return pen;
            }
            Base=paint("Ground"); Mint=paint("Positive"); Red=paint("SeriesEnd");
            Off=paint("Surface"); White=paint("Text"); Amber=paint("Accent");
            if (modern)
            {
                static Brush Tint(Brush source,double opacity)
                {
                    var result=source.Clone();
                    result.Opacity=opacity;
                    result.Freeze();
                    return result;
                }
                Base=paint("Surface");
                Off=paint("Ground");
                var blue=paint("SeriesEnd");
                var lit=paint("BlueLit");
                Red=lit;
                cells=[(null,Stroke(paint("IdleCell"))),(Tint(blue,.42),Stroke(blue)),
                       (Tint(lit,.38),Stroke(lit)),(paint("AlarmFill"),Stroke(paint("Alert")))];
            }
            Axis=Stroke(paint("Quiet")); Hash=Stroke(paint("Line")); Grid=Stroke(paint("SoftLine"));
            Trails=[Stroke(Amber,1.6),Stroke(paint("Neutral"),1.6),Stroke(Red,1.6)];
            Pulse=Stroke(paint("SeriesMid"));
            Typeface=new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
            Phases=new Pen[18];
            for(int i=0;i<Phases.Length;i++)
            {
                var ink=(i<9 ? Amber : paint("SeriesEnd")).Clone();
                ink.Opacity=.32+.68*(1-Math.Abs(i-8.5)/8.5);
                Phases[i]=Stroke(ink,1.15);
            }
        }
        // The large wave is drawn once into the existing cached scrolling layer.
        phaseGlow=original ? [] : Halos(Phases,5,.095);
        trailGlow=original ? [] : Halos(Trails,5,.14);
        labels.Clear();
        lastHistory=-1;
        InvalidateVisual();
    }
    readonly Dictionary<(string,Brush),DrawingGroup> labels = new();
    readonly byte[] heights = new byte[MusicSpectrum.Count];
    MusicSpectrum? signal;
    int lastHistory=-1;
    const double Wavelength=.82, LoopSeconds=17;
    double travel;
    readonly TranslateTransform sweep = new();
    readonly ContainerVisual viewport = new();
    readonly DrawingVisual waveLayer = new();

    public SignalScope()
    {
        ClipToBounds = true;
        waveLayer.Transform = sweep;
        waveLayer.CacheMode = new BitmapCache();
        viewport.Children.Add(waveLayer);
        AddVisualChild(viewport);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) =>
        index==0 ? viewport : throw new ArgumentOutOfRangeException(nameof(index));
    bool animate;
    int motionRate=60;
    internal void Animate(bool enabled,int fps=60)
    {
        if (animate==enabled && motionRate==fps) return;
        motionRate=fps;
        animate=enabled;
        ResetClocks();
    }

    void ResetClocks()
    {
        // One rigid, periodic image. Preserve its phase on pause and resize.
        double phase=travel>0 ? Math.Clamp(1+sweep.X/travel,0,1)%1 : 0;
        sweep.BeginAnimation(TranslateTransform.XProperty,null);
        travel=ActualWidth*Wavelength;
        sweep.X=(phase-1)*travel;
        if (!animate || mode!=0 || !IsVisible || travel<=0) return;
        var move = new DoubleAnimation(-travel,0,TimeSpan.FromSeconds(LoopSeconds))
        {
            BeginTime=TimeSpan.FromSeconds(-phase*LoopSeconds),
            RepeatBehavior=RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(move,motionRate);
        sweep.BeginAnimation(TranslateTransform.XProperty,move);
    }
    int mode;
    public bool Compact { get; set; }
    public int Mode
    {
        get => mode;
        set
        {
            if (mode==value) return;
            waveLayer.RenderOpen().Close();
            viewport.Clip = null;
            lastHistory=-1;
            mode=value;
            ResetClocks();
            InvalidateVisual();
        }
    }

    internal void Advance(MusicSpectrum? data)
    {
        signal=data;
        if (mode==0)
        {
            // Only fade on pause. Neither bass nor treble changes the drawing.
            double opacity=animate || data==null ? 1 : Math.Min(1,data.Energy*3);
            if (waveLayer.Opacity!=opacity) waveLayer.Opacity=opacity;
            return;
        }
        // History changes at 10 Hz. Do not rebuild its paths for every FFT.
        if (mode==2 && lastHistory==data?.HistoryVersion) return;
        if (mode==1)
        {
            bool changed=false;
            int columns=Compact ? 6 : 16;
            for (int i=0;i<columns;i++)
            {
                float level=data==null ? 0 : Compact ? data.Levels[i] : data.Bands[i];
                byte height=(byte)Math.Round(level*(Compact ? 8 : 20));
                if (heights[i]==height) continue;
                heights[i]=height;
                changed=true;
            }
            if (!changed) return;
        }
        lastHistory=data?.HistoryVersion ?? -1;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        ResetClocks();
        lastHistory=-1;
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
            var formatted = new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                Typeface,11,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            label=new DrawingGroup();
            using (var context=label.Open()) context.DrawText(formatted,new Point(-formatted.Width*.5,0));
            label.Freeze();
            labels.Add((text,ink),label);
        }
        dc.PushTransform(new TranslateTransform(x,y));
        dc.DrawDrawing(label);
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth,h = ActualHeight;
        if (w < 10 || h < 10) return;
        if (Phases==null) OriginalPalette();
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
        viewport.Clip=new RectangleGeometry(new Rect(0,top,w,bottom-top));
        // Draw one extra wavelength to cover the viewport throughout the loop.
        // All strokes repeat at the same seam. The ruler stays stationary.
        double period=w*Wavelength, width=w+period;
        using var strokes = waveLayer.RenderOpen();
        for (int i=0;i<Phases.Length;i++)
        {
            double channel = (i-9)/9d;
            double dx = (.54 + channel*.23 - .072*channel*channel)*w;
            var curve = Graph(width, t => center-amplitude*Math.Cos((t*width-dx)*2*Math.PI/period),364);
            if (phaseGlow.Length!=0) strokes.DrawGeometry(null,phaseGlow[i],curve);
            strokes.DrawGeometry(null, Phases[i], curve);
        }
        if (!Compact)
        {
            var carrier = Graph(width,x=>center+Math.Sin(x*width*16*Math.PI/period)*amplitude*.26,728);
            strokes.PushOpacity(.48);
            strokes.DrawGeometry(null,Pulse,carrier);
            strokes.Pop();
        }
    }

    void Levels(DrawingContext dc,double w,double h)
    {
        int columns = Compact ? 6 : 16, rows = Compact ? 8 : 20;
        double cell = (w-20)/columns, unit = Math.Max(1,(h-33)/rows);
        for (int i=0;i<columns;i++)
        {
            double x=12+cell*i;
            int value=heights[i];
            for (int j=0;j<rows;j++)
            {
                Brush fill = j>=value ? Off : Compact ? (value<4?Red:Mint) : j>=17 ? Red : j>=14 ? Amber : Mint;
                var rect=new Rect(x,h-23-unit*(j+1),Math.Max(1,cell-4),Math.Max(1,unit-2));
                if (cells==null) dc.DrawRectangle(fill,null,rect);
                else
                {
                    int state=j>=value ? 0 : fill==Red ? 3 : 1+j%2;
                    dc.DrawRectangle(cells[state].fill,cells[state].edge,rect);
                    if (state==3)
                    {
                        double middle=rect.Y+rect.Height*.5;
                        dc.DrawLine(Trails[0],new Point(x+rect.Width*.2,middle),new Point(x+rect.Width*.8,middle));
                    }
                }
            }
            int hz=MusicSpectrum.Edges[i];
            string label = Compact ? (w<360 ? (i+1).ToString("00") : MusicSpectrum.Names[i]) :
                hz>=1000 ? (hz/1000d).ToString("0.#",CultureInfo.InvariantCulture)+"k" : hz.ToString();
            Label(dc,label,x+cell*.5-2,h-19,White);
        }
        double threshold=h-23-(Compact?3.5:17)*unit;
        if (trailGlow.Length!=0) dc.DrawLine(trailGlow[2],new Point(12,threshold),new Point(w-12,threshold));
        dc.DrawLine(Trails[2],new Point(12,threshold),new Point(w-12,threshold));
    }

    void History(DrawingContext dc,double w,double h)
    {
        bool detailed = !Compact && w>=535;
        int channels = Math.Clamp((int)(h/19), 2, 6);
        double width = Math.Max(1,w-(detailed ? 265 : 130)), pitch = (h-(detailed ? 36 : 6))/channels;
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
            int group = (int)Math.Round(i*5d/(channels-1));
            int color = group%3;
            double y = 3 + pitch*(i+.5);
            Brush ink = color==0 ? Mint : color==1 ? Amber : Red;
            Label(dc,detailed ? MusicSpectrum.Names[group] : "CH "+(group+1).ToString("00"),33,y-6,ink);
            var box = new Rect(64,y-.37*pitch,width,.74*pitch);
            dc.DrawRectangle(Off,Grid,box);
            dc.DrawLine(Grid,new Point(box.Left,y),new Point(box.Right,y));
            float level=signal?.Levels[group] ?? 0;
            if (signal!=null)
            {
                var trace=Graph(width, t => y+pitch*(.31-.62*signal.Past(group,(int)Math.Round(t*(MusicSpectrum.HistoryLength-1)))),MusicSpectrum.HistoryLength-1);
                dc.PushTransform(new TranslateTransform(box.Left,0));
                dc.PushOpacity(.24+.76*Math.Min(1,signal.Energy*3));
                if (trailGlow.Length!=0) dc.DrawGeometry(null,trailGlow[color],trace);
                dc.DrawGeometry(null,Trails[color],trace);
                dc.Pop();
                dc.Pop();
            }
            dc.DrawLine(Trails[1],box.TopRight,box.BottomRight);
            int value = (int)Math.Round(100*level);
            Label(dc,value+"%",box.Right+33,y-6,ink);
            if (detailed)
            {
                var status = new Rect(w-134,y-pitch*.35,119,pitch*.7);
                dc.DrawRectangle(Off,Grid,status);
                dc.DrawRectangle(ink,null,new Rect(status.Left,status.Bottom-3,status.Width*level,3));
                Label(dc,MusicSpectrum.Names[group]+" Hz",w-75,y-7,ink);
            }
            else dc.DrawRectangle(null,Trails[color],new Rect(w-56,y-pitch*.35,46,pitch*.7));
        }
    }
}
