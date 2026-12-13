using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
    static readonly Typeface Typeface = new(new FontFamily("pack://application:,,,/Vpadlu;component/Fonts/#Share Tech Mono, Consolas"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
    static readonly Pen[] Trails = [Line("FFDB83",1.6),Line("FF9827",1.6),Line("FF2D22",1.6)];
    static readonly Pen Pulse = Line("C1FB6FC0");
    readonly Dictionary<(string,Brush),FormattedText> labels = new();
    readonly StreamGeometry[] history = new StreamGeometry[6];
    RenderTargetBitmap? harmonics;
    StreamGeometry? carrier;
    double phase;
    int mode;
    public bool Compact { get; set; }
    public int Mode
    {
        get => mode;
        set { mode=value; InvalidateVisual(); }
    }

    internal void Advance()
    {
        phase += .06;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        harmonics = null;
        carrier = null;
        Array.Clear(history);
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
        // Rasterize the 18 long, overlapping strokes once per viewport.
        // Panning the cached drawing avoids retessellating every frame.
        double drift = w*.115;
        if (harmonics == null)
        {
            double rasterScale = Math.Min(1.5, Math.Min(2048/(w+2*drift), 1000/h));
            var image = new RenderTargetBitmap((int)Math.Ceiling((w+2*drift)*rasterScale),
                (int)Math.Ceiling(h*rasterScale),96*rasterScale,96*rasterScale,PixelFormats.Pbgra32);
            var view = new DrawingVisual();
            using (var strokes = view.RenderOpen())
            {
                for (int i=0;i<Phases.Length;i++)
                {
                    double channel = (i-9)/9d;
                    double dx = (.54 + channel*.23 - .072*channel*channel)*w+drift;
                    double width = w+2*drift;
                    var curve = Graph(width, t => center-amplitude*Math.Cos((t*width-dx)*2*Math.PI/period),360);
                    strokes.DrawGeometry(null, Phases[i], curve);
                }
            }
            image.Render(view);
            image.Freeze();
            harmonics=image;
        }
        double x0 = drift*(Math.Sin(phase*.68)-1);
        dc.DrawImage(harmonics,new Rect(x0,0,w+2*drift,h));
        if (!Compact)
        {
            carrier ??= Graph(w*2,x=>Math.Sin(x*38*Math.PI)*amplitude*.26,1000);
            dc.PushTransform(new TranslateTransform(-(phase*.055%1)*w,center));
            dc.PushOpacity(.46);
            dc.DrawGeometry(null,Pulse,carrier);
            dc.Pop();
            dc.Pop();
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
            value=(int)Math.Ceiling(value*rows/20.0);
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

    void History(DrawingContext dc,double w,double h)
    {
        int channels = Math.Clamp((int)(h/19), 2, 6);
        double width = w-130, pitch = (h-6)/channels;
        for (int i=0;i<channels;i++)
        {
            int color = i%3;
            double y = 3 + pitch*(i+.5);
            Brush ink = color==0 ? Mint : color==1 ? Amber : Red;
            Label(dc,"CH "+(i+1).ToString("00"),35,y-6,ink);
            var box = new Rect(64,y-.37*pitch,width,.74*pitch);
            dc.DrawRectangle(Off,Grid,box);
            dc.PushClip(new RectangleGeometry(box));
            dc.DrawLine(Grid,new Point(box.Left,y),new Point(box.Right,y));
            history[i] ??= Graph(width*2,t=>{
                return y - pitch*Offset(t*2,i)/245;
            },480);
            dc.PushTransform(new TranslateTransform(box.Left-width*(phase/12%1),0));
            dc.DrawGeometry(null,Trails[color],history[i]);
            dc.Pop();
            dc.Pop();
            dc.DrawLine(Trails[1],box.TopRight,box.BottomRight);
            dc.DrawRectangle(null,Trails[color],new Rect(w-56,y-pitch*.35,46,pitch*.7));
            int value = (int)Math.Round(Offset(1+phase/12%1,i));
            Label(dc,value.ToString("+0;-0;0")+"°",w-33,y-6,ink);
        }
    }
}
