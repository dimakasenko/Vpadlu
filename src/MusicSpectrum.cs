namespace NaPovtore;

// One writer (WASAPI), one reader (worker). Never wait for the UI or run
// an FFT on the render thread. A detached tap can't update the next song.
internal sealed class LocalSpectrum(int sampleRate, int channels) : IDisposable
{
    const int Size = 4096, Capacity = Size * 4;
    readonly float[] left = new float[Capacity];
    readonly float[]? right = channels>1 ? new float[Capacity] : null;
    readonly float[] input = new float[channels > 1 ? 2 * Size : Size], db = new float[MusicSpectrum.Count];
    readonly RustCore.FftPlan fft = new(sampleRate);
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
        void CopyChannel(float[] ring, int start)
        {
            Array.Copy(ring,offset,input,start,n);
            if (n<Size) Array.Copy(ring,0,input,start+n,Size-n);
        }
        CopyChannel(left,0);
        if (right!=null) CopyChannel(right,Size);
        consumed=end;
        return Volatile.Read(ref published)-end <= Capacity-Size && fft.Analyze(input,db);
    }

    // Poll and detach both run on the dispatcher. Write only touches the
    // managed ring, so disposal never blocks the audio thread.
    public void Dispose()
    {
        if (pending is { IsCompleted:false } worker)
            _ = worker.ContinueWith(_ => fft.Dispose(), TaskScheduler.Default);
        else fft.Dispose();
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
    internal static readonly string[] Names=["24–100","100–290","290–860","860–1.8k","1.8–6.2k","6.2–16k"];
    RustCore.Meter meter = new() { Reference=-200 };
    internal ReadOnlySpan<float> Bands => meter.Bands;
    internal ReadOnlySpan<float> Levels => meter.Levels;
    internal float Beat => meter.Beat;
    internal float Energy => meter.Energy;
    internal int Frames { get; private set; }
    internal int HistoryVersion => meter.Version;
    internal float Past(int channel,int index) => meter.History[((meter.Head+index)%HistoryLength)*Groups+channel];

    internal void Reset()
    {
        meter = new() { Reference=-200, Version=meter.Version+1 };
        Frames=0;
    }

    internal void Silence()
    {
        meter.Bands=default;
        meter.Levels=default;
        meter.Target=default;
        meter.Energy=meter.Beat=meter.SlowBass=0;
        meter.Sampled=0;
        meter.Version++;
    }

    internal void ResetReference() => meter.Reference=-200;

    internal void Accept(ReadOnlySpan<float> magnitudes)
    {
        if (magnitudes.Length!=Count) throw new ArgumentException(nameof(magnitudes));
        RustCore.Update(ref meter,true,magnitudes);
        Frames++;
    }

    internal void Advance(bool playing) => RustCore.Update(ref meter,playing,default);
}
