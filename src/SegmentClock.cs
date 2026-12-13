using System.Windows;
using System.Windows.Media;

namespace NaPovtore;

// Six digits drawn as seven-segment polygons. No system font or bitmap scaling.
public sealed class SegmentClock : FrameworkElement
{
    static readonly byte[] Masks = [0x3f,0x06,0x5b,0x4f,0x66,0x6d,0x7d,0x07,0x7f,0x6f];
    static readonly Geometry[] Segments =
    [
        Geometry.Parse("M2,0 H19 L16,4 H5 Z"),
        Geometry.Parse("M20,1 L21,3 V16 L19,18 16.8,16 V5 Z"),
        Geometry.Parse("M19,19 L21,21 V34 L20,36 16.8,32 V21 Z"),
        Geometry.Parse("M2,37 H19 L16,33 H5 Z"),
        Geometry.Parse("M1,36 L0,34 V21 L2,19 4.2,21 V32 Z"),
        Geometry.Parse("M1,1 L0,3 V16 L2,18 4.2,16 V5 Z"),
        Geometry.Parse("M3,18.5 L5.3,16 H15.7 L18,18.5 15.7,21 H5.3 Z")
    ];
    static readonly Brush Lit = new SolidColorBrush(Color.FromRgb(255,42,26));
    static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(37,12,10));
    static readonly double[] Offsets = [0,25,59,84,116,136];
    readonly DrawingGroup[] digits = new DrawingGroup[6];
    int last = -1;

    public SegmentClock()
    {
        for (int i=0;i<6;i++) digits[i] = new DrawingGroup();
        SetDigits(0,0,0);
    }

    internal void SetDigits(int a, int b, int c)
    {
        int value = (a%100)*10000 + b*100 + c;
        if (value == last) return;
        int previous = last;
        last = value;
        for (int i=5;i>=0;i--)
        {
            if (previous < 0 || value%10 != previous%10)
            {
                using var dc = digits[i].Open();
                int mask = Masks[value%10];
                for (int j=0;j<7;j++) dc.DrawGeometry((mask & (1<<j)) != 0 ? Lit : Dim, null, Segments[j]);
            }
            value /= 10;
            if (previous >= 0) previous /= 10;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double scale = Math.Min(ActualWidth/156, ActualHeight/37);
        if (scale<=0) return;
        dc.PushTransform(new MatrixTransform(scale,0,-.077*scale,scale,
            (ActualWidth-156*scale)/2+3*scale, (ActualHeight-37*scale)/2));
        for (int i=0;i<6;i++)
        {
            double size = i>=4 ? .78 : 1;
            dc.PushTransform(new MatrixTransform(size,0,0,size,Offsets[i],37*(1-size)));
            dc.DrawDrawing(digits[i]);
            dc.Pop();
        }
        foreach (var (x,y,r) in new[]{ (52.5,11.0,2.0), (52.5,26.0,2.0), (110.0,16.0,1.6), (110.0,28.0,1.6) })
            dc.DrawEllipse(Lit,null,new Point(x,y),r,r);
        dc.Pop();
    }
}
