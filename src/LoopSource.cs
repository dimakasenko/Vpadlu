using System.IO;
using NAudio.Wave;
using SoundTouch;

namespace NaPovtore;

// Audio runs on WASAPI's render thread. A wrap is filled within the current
// buffer, so starting the next pass never depends on a timer or UI callback.
internal sealed class LoopSource : ISampleProvider, IDisposable
{
    readonly Lock gate = new();
    readonly PcmReader reader;
    readonly float[]? clip;
    int index;
    SoundTouchProcessor? tempo;
    float[]? stretchInput;
    bool flushed;
    double rate=1, played;
    volatile float gain = 0.4f;
    float limiterGain = 1f;
    readonly float limiterRelease;
    public volatile bool Repeat = true;
    volatile LocalSpectrum? tap;
    internal LocalSpectrum? Tap
    {
        get => tap;
        set
        {
            var previous = tap;
            tap = value;
            if (previous != value) previous?.Dispose();
        }
    }
    // Keep source positions and tempo in decoder units. A mono file uses a
    // stereo device stream so SPACE can change without reopening WASAPI.
    readonly long decodedSamples;
    readonly bool mono;
    RustCore.Surround? surround;
    float space;
    public WaveFormat WaveFormat { get; }
    public long Samples => mono ? decodedSamples*2 : decodedSamples;
    public double Seconds => (double)Samples / WaveFormat.Channels / WaveFormat.SampleRate;
    internal bool SupportsSurround => WaveFormat.Channels==2 && WaveFormat.SampleRate is >=8000 and <=384000;
    internal const int MaxGain = 3;
    public float Gain { get => gain; set => gain = Math.Clamp(value, 0, MaxGain); }
    public double Fraction
    {
        get
        {
            lock (gate)
            {
                double n = tempo!=null ? played : clip == null ? reader.Position : index;
                return Math.Clamp((double)n / decodedSamples, 0, 1);
            }
        }
    }

    public LoopSource(string path, CancellationToken token = default)
    {
        RustCore.Initialize();
        reader = new PcmReader(path);
        try
        {
            mono=reader.WaveFormat.Channels==1;
            WaveFormat=mono ? WaveFormat.CreateIeeeFloatWaveFormat(reader.WaveFormat.SampleRate,2) : reader.WaveFormat;
            decodedSamples = reader.Samples;
            if (decodedSamples <= 0 || reader.WaveFormat.Channels <= 0 || WaveFormat.SampleRate <= 0)
                throw new InvalidDataException();
            limiterRelease = 1f - MathF.Exp(-1f / (0.075f * WaveFormat.SampleRate));
            // Only keep short, frequently looping samples decoded. Larger
            // tracks use the same streaming decoder as long recordings.
            if (reader.Samples <= 2 * 1024 * 1024 / sizeof(float))
            {
                int padding=Math.Min(16384,WaveFormat.SampleRate) * reader.WaveFormat.Channels;
                float[] data = new float[decodedSamples + padding];
                int n = 0;
                while (n < data.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int got = reader.Read(data.AsSpan(n, Math.Min(data.Length - n, 8192 * reader.WaveFormat.Channels)));
                    if (got == 0) break;
                    n += got;
                }
                if (n == 0) throw new InvalidDataException();
                if (n < data.Length)
                {
                    clip = data;
                    decodedSamples = n;
                    reader.Dispose(); // The clip owns all PCM now.
                }
                else reader.Seek(0);
            }
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    internal void SetSpace(int percent)
    {
        lock (gate)
        {
            if (!SupportsSurround) return;
            space=Math.Clamp(percent,0,100)*.01f;
            if (space>0) surround ??= new RustCore.Surround(WaveFormat.SampleRate);
        }
    }

    internal void SetSpeed(double speed)
    {
        if (speed is <.5 or >2 || !double.IsFinite(speed)) throw new ArgumentOutOfRangeException(nameof(speed));
        lock (gate)
        {
            if (speed==rate) return;
            SoundTouchProcessor? next = null;
            if (speed!=1)
            {
                next = new SoundTouchProcessor { SampleRate=WaveFormat.SampleRate, Channels=reader.WaveFormat.Channels, Tempo=speed };
                stretchInput ??= new float[1024*reader.WaveFormat.Channels];
            }
            // Discard any queued stretch output at its audible source time.
            // At 1x we go back to the original sample-for-sample decoder.
            double position=Fraction;
            rate=speed;
            tempo=next;
            Seek(position);
        }
    }

    public void Seek(double fraction)
    {
        lock (gate)
        {
            int channels = reader.WaveFormat.Channels;
            long frame = (long)(Math.Clamp(fraction, 0, 1) * (decodedSamples / channels));
            long pos = Math.Max(0, Math.Min(frame * channels, decodedSamples - channels));
            if (clip == null) reader.Seek(pos);
            else index = (int)pos;
            tempo?.Clear();
            surround?.Reset();
            played=pos;
            flushed=false;
            limiterGain = 1f;
        }
    }

    public int Read(Span<float> buffer)
    {
        lock (gate)
        {
            var input=mono ? buffer[..(buffer.Length/2)] : buffer;
            int filled=tempo==null ? Decode(input) : Stretch(input,tempo);
            if (mono)
            {
                for (int i=filled-1;i>=0;i--) buffer[2*i]=buffer[2*i+1]=buffer[i];
                filled*=2;
            }
            var frames=buffer[..filled];
            bool processed=surround?.Process(frames,space)==true;
            Tap?.Write(frames);
            limiterGain=RustCore.Gain(frames,WaveFormat.Channels,gain,limiterGain,limiterRelease,processed);
            return filled;
        }
    }

    int Stretch(Span<float> buffer, SoundTouchProcessor processor)
    {
        int channels=reader.WaveFormat.Channels, written=0;
        while (buffer.Length-written>=channels)
        {
            int frames=processor.ReceiveSamples(buffer[written..],(buffer.Length-written)/channels);
            if (frames>0)
            {
                written+=frames*channels;
                continue;
            }
            if (flushed) break;
            int samples=Decode(stretchInput);
            if (samples<channels)
            {
                processor.Flush();
                flushed=true;
            }
            else processor.PutSamples(stretchInput.AsSpan(0,samples),samples/channels);
        }
        played+=written*rate;
        played=Repeat ? played%decodedSamples : Math.Min(played,decodedSamples);
        return written;
    }

    int Decode(Span<float> buffer)
    {
        if (clip != null) return RustCore.Clip(clip.AsSpan(0, (int)decodedSamples), buffer, ref index, Repeat);
        int filled = 0;
        bool rewound = false;
        while (filled < buffer.Length)
        {
            int n = reader.Read(buffer[filled..]);
            if (n == 0)
            {
                if (!Repeat || rewound) break;
                reader.Seek(0);
                rewound = true;
                continue;
            }
            filled += n;
            rewound = false;
        }
        return filled;
    }

    public float[] Analyze(string path, CancellationToken token)
    {
        const int count = 96;
        var peaks = new float[count];
        using var file = clip == null ? new PcmReader(path) : null;
        var scratch = new float[8192 * reader.WaveFormat.Channels];
        long position = 0;
        for (int k = 0; k < count; k++)
        {
            token.ThrowIfCancellationRequested();
            long end = ((k + 1) * decodedSamples / count) / reader.WaveFormat.Channels * reader.WaveFormat.Channels;
            double power = 0;
            int samples = 0;
            float peak = 0;
            while (position < end)
            {
                token.ThrowIfCancellationRequested();
                int n = (int)Math.Min(end - position, scratch.Length);
                ReadOnlySpan<float> part;
                if (clip != null) part = clip.AsSpan((int)position, n);
                else
                {
                    n = file!.Read(scratch.AsSpan(0, n));
                    if (n == 0) break;
                    part = scratch.AsSpan(0, n);
                }
                RustCore.Power(part, ref peak, ref power);
                samples += n;
                position += n;
            }
            peaks[k] = (float)Math.Sqrt(power / Math.Max(1, samples)) * .8f + peak * .2f;
        }
        float max = Math.Max(.001f, peaks.Max());
        for (int i = 0; i < count; i++) peaks[i] = Math.Clamp(peaks[i] / max, 0, 1);
        return peaks;
    }

    public void Dispose()
    {
        Tap = null;
        lock (gate)
        {
            surround?.Dispose();
            reader.Dispose();
        }
    }
}
