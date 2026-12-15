using System.Windows;
using System.Windows.Media;

namespace NaPovtore;

// Render the slow-changing gain curve independently from the live meter.
public sealed class EqCurve : FrameworkElement
{
    readonly double[] bands=new double[10];
    Pen? trace,rule,zero;
    Brush? shading;
    internal void Set(double[] gains,Brush ink,Brush grid,Brush center)
    {
        Array.Copy(gains,1,bands,0,10);
        if (trace?.Brush!=ink)
        {
            trace=new Pen(ink,2);
            rule=new Pen(grid,1);
            zero=new Pen(center,1.5);
            var color=((SolidColorBrush)ink).Color;
            shading=new LinearGradientBrush(color,Color.FromArgb(0,color.R,color.G,color.B),90) { Opacity=.23 };
            shading.Freeze();
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width=ActualWidth, height=ActualHeight;
        if (trace==null || width<=0 || height<=0) return;
        for(int i=0;i<=8;i++)
        {
            double y=height*i/8;
            dc.DrawLine(i==4 ? zero : rule,new Point(0,y),new Point(width,y));
        }
        double step=width/bands.Length;
        double Y(int n)=>height*(12-bands[n])/24;
        var path=new StreamGeometry();
        using (var g=path.Open())
        {
            g.BeginFigure(new Point(0,height),true,false);
            g.LineTo(new Point(0,Y(0)),false,false);
            g.LineTo(new Point(step*.5,Y(0)),true,false);
            for (int i=1;i<bands.Length;i++)
                g.BezierTo(new Point(i*step,Y(i-1)),new Point(i*step,Y(i)),new Point((i+.5)*step,Y(i)),true,false);
            g.LineTo(new Point(width,Y(9)),true,false);
            g.LineTo(new Point(width,height),false,false);
        }
        path.Freeze();
        dc.DrawGeometry(shading,trace,path);
    }
}

public sealed class EqSpectrum : FrameworkElement
{
    // Match incoming frequency bins to the logarithmic fader positions.
    static readonly double[] Positions=MusicSpectrum.Edges.Select(hz=>
        Math.Clamp((.5+Math.Log2(hz/31.25))/10,0,1)).ToArray();
    Brush? fill,edge;
    internal Brush Ink
    {
        set
        {
            if (edge is SolidColorBrush current && value is SolidColorBrush next && current.Color==next.Color) return;
            fill=value.Clone(); fill.Opacity=.13; fill.Freeze();
            edge=value.Clone(); edge.Opacity=.44; edge.Freeze();
        }
    }
    MusicSpectrum? spectrum;
    internal void Show(MusicSpectrum? signal)
    {
        spectrum=signal;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (spectrum==null || fill==null || ActualHeight<=0) return;
        for(int i=0;i<MusicSpectrum.Count;i++)
        {
            double x=Positions[i]*ActualWidth;
            double width=Positions[i+1]*ActualWidth-x-3;
            double height=Math.Clamp(spectrum.Bands[i],0,1)*ActualHeight;
            if (width<=0 || height<=0) continue;
            dc.DrawRectangle(fill,null,new Rect(x+1.5,ActualHeight-height,width,height));
            dc.DrawRectangle(edge,null,new Rect(x+1.5,ActualHeight-height,width,1));
        }
    }
}
