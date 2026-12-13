using System.Windows;
using System.Windows.Media;

namespace NaPovtore;

public sealed class WaveDisplay : FrameworkElement
{
    static Brush ColorBrush(string value)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
        b.Freeze();
        return b;
    }
    static readonly Brush Inactive = ColorBrush("#695F81");
    static readonly Brush Active = ColorBrush("#C5AAFF");
    static readonly Pen Marker = new(Brushes.White, 1.6);
    static readonly double[] Shape = [5,8,13,7,19,10,26,34,18,11,22,44,31,20,37,56,35,16,24,49,66,45,21,32,55,40,18,12,23,42,30,17,26,39,20,12,21,13,8,11,5];
    public bool Decorative { get; set; }
    public float[]? Peaks { get; set; }
    double position;
    public double Position
    {
        get => position;
        set { position = Math.Clamp(value, 0, 1); InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (Decorative)
        {
            var color = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute, StartPoint = new(0,0), EndPoint = new(w,0),
                GradientStops = {
                    new(Color.FromRgb(92,75,136),0),new(Color.FromRgb(167,125,255),.3),
                    new(Color.FromRgb(224,195,255),.52),new(Color.FromRgb(160,133,255),.76),
                    new(Color.FromRgb(93,78,143),1) }
            };
            for (int i = 0; i < Shape.Length; i++)
            {
                double y = Shape[i];
                dc.DrawRoundedRectangle(color, null, new Rect((i+.5)*w/Shape.Length - 2.1, (h-y)/2, 4.2, y), 2.1, 2.1);
            }
            return;
        }
        int count = Peaks?.Length ?? 96;
        for (int i = 0; i < count; i++)
        {
            double x = w * (i + .5) / count;
            double size = Math.Max(3, (Peaks?[i] ?? .06f) * (h-10));
            if (!double.IsFinite(size)) size = 3;
            dc.DrawRoundedRectangle(x <= position*w ? Active : Inactive, null, new Rect(x-1.25, (h-size)/2, 2.5, size), 1.25, 1.25);
        }
        double cursor = Math.Clamp(w * position, 1, Math.Max(1,w-1));
        dc.DrawLine(Marker,new Point(cursor,3),new Point(cursor,h-3));
    }
}
