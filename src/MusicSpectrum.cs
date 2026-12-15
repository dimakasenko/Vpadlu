using NAudio.Dsp;

namespace NaPovtore;

// One writer (WASAPI), one reader (worker). Never wait for the UI or run
// an FFT on the render thread. A detached tap can't update the next song.
internal sealed class LocalSpectrum(int sampleRate, int channels)
{
    const int Size = 4096, Capacity = Size * 4;
    readonly float[] left = new float[Capacity];
    readonly float[]? right = channels>1 ? new float[Capacity] : null;
    readonly float[] input = new float[Size], db = new float[MusicSpectrum.Count];
    readonly Complex[] bins = new Complex[Size/2+1];
    readonly FftProcessor fft = new(Size, FftWindowType.Hann);
    readonly int[] edges = MusicSpectrum.Edges.Select(hz=>
        Math.Clamp((int)Math.Ceiling(hz*(double)Size/sampleRate),1,Size/2+1)).ToArray();
    long published, consumed;
    Task<bool>? pending;

    internal void Write(ReadOnlySpan<float> samples)
    {
        long cursor = published;
        for (int i=0; i<=samples.Length-channels; i+=channels)
        {
            int index = (int)cursor++ & (Capacity-1);
            left[index] = samples[i];
            if (right!=null) right[index] = samples[i+1];
        }
        Volatile.Write(ref published,cursor);
    }

    bool Analyze()
    {
        long end = Volatile.Read(ref published);
        if (end==consumed) return false;
        int offset = (int)(end-Size) & (Capacity-1);
        int n = Math.Min(Size,Capacity-offset);
        Array.Fill(db,-200f);
        void AnalyzeChannel(float[] ring)
        {
            Array.Copy(ring,offset,input,0,n);
            if (n<Size) Array.Copy(ring,0,input,n,Size-n);
            fft.RealForward(input,bins);
            int k = edges[0];
            for (int band=0; band<db.Length; band++)
            {
                int stop = edges[band+1];
                float peak=0;
                for (; k<stop; k++)
                {
                    var c=bins[k];
                    peak=Math.Max(peak,c.X*c.X+c.Y*c.Y);
                }
                if (peak>0 && float.IsFinite(peak)) db[band]=Math.Max(db[band],10*MathF.Log10(peak));
            }
        }
        AnalyzeChannel(left);
        if (right!=null) AnalyzeChannel(right);
        consumed=end;
        return Volatile.Read(ref published)-end <= Capacity-Size;
    }

    internal void Poll(MusicSpectrum display)
    {
        if (pending is { IsCompleted:false }) return;
        if (pending is { IsCompletedSuccessfully:true, Result:true }) display.Accept(db);
        pending = Volatile.Read(ref published)==consumed ? null : Task.Run(Analyze);
    }
}

// Both sources report the maximum FFT magnitude in the same frequency bands.
// Only relative levels are displayed. These are not calibrated sound levels.
internal sealed class MusicSpectrum
{
    internal const int Count=16, Groups=6, HistoryLength=120;
    internal static readonly int[] Edges=[24,48,72,100,145,200,290,415,600,860,1250,1800,2660,4000,6200,9600,16500];
    static readonly int[] Boundaries=[0,3,6,9,11,14,16];
    internal static readonly string[] Names=["24–100","100–290","290–860","860–1.8k","1.8–6.2k","6.2–16k"];
    internal readonly float[] Bands=new float[Count], Levels=new float[Groups];
    readonly float[] target=new float[Count];
    readonly float[,] history=new float[Groups,HistoryLength];
    int head;
    long received, advanced, sampled;
    float reference=-200, slowBass;
    internal float Beat { get; private set; }
    internal float Energy { get; private set; }
    internal int Frames { get; private set; }
    internal int HistoryVersion { get; private set; }
    internal float Past(int channel,int index) => history[channel,(head+index)%HistoryLength];

    internal void Reset()
    {
        Array.Clear(history);
        Silence();
        head=Frames=0;
        received=sampled=advanced=0;
        ResetReference();
    }

    internal void Silence()
    {
        Array.Clear(Bands);
        Array.Clear(Levels);
        Array.Clear(target);
        Energy=Beat=slowBass=0;
        sampled=0;
        HistoryVersion++;
    }

    internal void ResetReference() => reference=-200;

    internal void Accept(ReadOnlySpan<float> magnitudes)
    {
        long now=Environment.TickCount64;
        float peak=-200;
        foreach(float db in magnitudes) peak=Math.Max(peak,db);
        if (peak < -165) Array.Clear(target);
        else
        {
            // Track the recent ceiling slowly so that dynamics survive, including
            // when the widget attenuates audio before our branch.
            reference=Math.Max(peak, reference-Math.Clamp(now-received,0,200)*.003f);
            for (int i=0;i<Count;i++)
                target[i]=Math.Clamp((magnitudes[i]-reference+51+i*.65f)/58,0,1);
        }
        received=now;
        Frames++;
    }

    internal void Advance(bool playing)
    {
        long now=Environment.TickCount64;
        float dt=Math.Clamp(now-advanced,1,1000)*.001f;
        advanced=now;
        if (!playing || now-received>200) Array.Clear(target);
        float attack=1-MathF.Exp(-dt/.028f), release=1-MathF.Exp(-dt/(playing ? .135f : .087f));
        if (!playing && now-received>540) release=1;
        Energy=0;
        for (int i=0;i<Count;i++)
        {
            Bands[i]+=(target[i]-Bands[i])*(target[i]>Bands[i] ? attack : release);
            if (Bands[i]<.003f) Bands[i]=0;
            Energy=Math.Max(Energy,Bands[i]);
        }
        for (int g=0;g<Groups;g++)
        {
            float peak=0;
            for (int i=Boundaries[g];i<Boundaries[g+1];i++) peak=Math.Max(peak,Bands[i]);
            Levels[g]=peak;
        }
        float bass=Levels[0];
        Beat=Math.Max(Beat*MathF.Exp(-dt/.115f), Math.Clamp((bass-slowBass-.025f)*3.2f,0,1));
        slowBass+=(bass-slowBass)*(1-MathF.Exp(-dt/.24f));
        if (Energy==0) Beat=0;
        if (!playing) { sampled=0; HistoryVersion++; return; }
        if (sampled==0) sampled=now-100;
        int steps=(int)Math.Min(HistoryLength,(now-sampled)/100);
        for (int j=0;j<steps;j++)
        {
            for (int g=0;g<Groups;g++) history[g,head]=j==steps-1 ? Levels[g] : 0;
            head=(head+1)%HistoryLength;
        }
        sampled+=steps*100;
        HistoryVersion+=steps;
        if (steps==HistoryLength) sampled=now;
    }
}
