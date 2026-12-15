using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace NaPovtore;

// The grain and bloom maps are independent of playback and window size.
// Only lit segments contribute light. The sharp vector cores are drawn on top.
internal static class TerminalFx
{
    internal static readonly ImageBrush Grain = MakeGrain();
    static readonly DoubleAnimationUsingKeyFrames GrainX=Jumps(97,1458);
    static readonly DoubleAnimationUsingKeyFrames GrainY=Jumps(101,1459);

    // Jump to a different patch of the frozen texture, never pan between frames.
    // Coprime lengths keep the two axes from repeating together for several minutes.
    static DoubleAnimationUsingKeyFrames Jumps(int frames,int seed)
    {
        const int fps=24;
        var animation=new DoubleAnimationUsingKeyFrames {
            Duration=TimeSpan.FromSeconds((double)frames/fps),
            RepeatBehavior=RepeatBehavior.Forever
        };
        var random=new Random(seed);
        for (int i=0;i<frames;i++)
        {
            var time=KeyTime.FromTimeSpan(TimeSpan.FromSeconds((double)i/fps));
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(-random.Next(128),time));
        }
        Timeline.SetDesiredFrameRate(animation,fps);
        animation.Freeze();
        return animation;
    }

    internal static void AnimateGrain(TranslateTransform offset,bool running)
    {
        if (offset.HasAnimatedProperties==running) return;
        offset.BeginAnimation(TranslateTransform.XProperty,running ? GrainX : null);
        offset.BeginAnimation(TranslateTransform.YProperty,running ? GrainY : null);
    }

    static ImageBrush MakeGrain()
    {
        const int size=256;
        var pixels=new uint[size*size];
        var random=new Random(1457);
        for (int i=0;i<pixels.Length;i++)
        {
            double noise=random.NextDouble()+random.NextDouble()+random.NextDouble()-1.5;
            const double strength=8.5*1.03;
            // 50% is now the previous maximum. Keep the same distribution and grain size.
            uint alpha=4u*(uint)Math.Round(Math.Abs(noise)*(noise>0 ? strength : 2*strength));
            pixels[i]=noise>0 ? alpha*0x01010101u : alpha<<24;
        }
        var brush=new ImageBrush(Bitmap(size,size,pixels)) {
            ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,size,size),
            TileMode=TileMode.Tile
        };
        brush.Freeze();
        return brush;
    }

    static BitmapSource Bitmap(int w,int h,uint[] pixels)
    {
        var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,pixels,w*4);
        bitmap.Freeze();
        return bitmap;
    }

    internal static DropShadowEffect Glow(Brush brush,double radius,double opacity)
    {
        var effect=new DropShadowEffect {
            Color=((SolidColorBrush)brush).Color,ShadowDepth=0,BlurRadius=radius,
            Opacity=opacity,RenderingBias=RenderingBias.Performance
        };
        effect.Freeze();
        return effect;
    }

    internal sealed class Bloom
    {
        readonly BitmapSource horizontal,vertical,point;
        internal Bloom(Color color,double intensity)
        {
            horizontal=Map(color,14,0,intensity);
            vertical=Map(color,0,13,intensity);
            point=Map(color,0,0,intensity);
        }

        // Two Gaussian falloffs give a narrow bright edge and a much softer halo.
        // Generate three small textures once per palette, shared by both clocks.
        static BitmapSource Map(Color tint,int lengthX,int lengthY,double intensity)
        {
            const int scale=2;
            int width=(32+lengthX)*scale,height=(32+lengthY)*scale;
            var pixels=new uint[width*height];
            for(int y=0;y<height;y++)
            for(int x=0;x<width;x++)
            {
                double dx=Math.Max(0,Math.Abs((x+.5-width*.5)/scale)-lengthX*.5);
                double dy=Math.Max(0,Math.Abs((y+.5-height*.5)/scale)-lengthY*.5);
                double d2=dx*dx+dy*dy;
                double amount=Math.Min(1,intensity*(.35*Math.Exp(-d2/14)+.16*Math.Exp(-d2/88)));
                uint Channel(byte value)=>(uint)Math.Round(value*amount);
                pixels[y*width+x]=(Channel(255)<<24)|(Channel(tint.R)<<16)|(Channel(tint.G)<<8)|Channel(tint.B);
            }
            return Bitmap(width,height,pixels);
        }

        internal void Segment(DrawingContext dc,int index,Rect bounds)
        {
            var image=index is 0 or 3 or 6 ? horizontal : vertical;
            double w=image.PixelWidth*.5,h=image.PixelHeight*.5;
            dc.DrawImage(image,new Rect(bounds.X+(bounds.Width-w)/2,bounds.Y+(bounds.Height-h)/2,w,h));
        }

        internal void Dot(DrawingContext dc,double x,double y,double radius)
        {
            double half=radius*7;
            dc.DrawImage(point,new Rect(x-half,y-half,half*2,half*2));
        }
    }
}
