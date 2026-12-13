using System.IO;
using NAudio.Wave;

namespace NaPovtore;

// Audio runs on WASAPI's render thread. A wrap is filled within the current
// buffer, so starting the next pass never depends on a timer or UI callback.
internal sealed class LoopSource : ISampleProvider, IDisposable
{
    readonly Lock gate = new();
    readonly AudioFileReader reader;
    readonly float[]? clip;
    int index;
    volatile float gain = 0.4f;
    float limiterGain = 1f;
    readonly float limiterRelease;
    public volatile bool Repeat = true;
    public WaveFormat WaveFormat => reader.WaveFormat;
    public long Samples { get; }
    public double Seconds => (double)Samples / WaveFormat.Channels / WaveFormat.SampleRate;
    internal const int MaxGain = 3;
    public float Gain { get => gain; set => gain = Math.Clamp(value, 0, MaxGain); }
    public double Fraction
    {
        get
        {
            lock (gate)
            {
                long n = clip == null ? reader.Position / sizeof(float) : index;
                return Math.Clamp((double)n / Samples, 0, 1);
            }
        }
    }

    public LoopSource(string path, CancellationToken token = default)
    {
        reader = new AudioFileReader(path);
        try
        {
            Samples = reader.Length / sizeof(float);
            if (Samples <= 0 || WaveFormat.Channels <= 0 || WaveFormat.SampleRate <= 0)
                throw new InvalidDataException();
            limiterRelease = 1f - MathF.Exp(-1f / (0.075f * WaveFormat.SampleRate));
            // Short clips stay decoded. Longer recordings are streamed.
            if (reader.Length <= 24 * 1024 * 1024)
            {
                float[] data = new float[Samples + WaveFormat.SampleRate * WaveFormat.Channels];
                int n = 0;
                while (n < data.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int got = reader.Read(data.AsSpan(n, Math.Min(data.Length - n, 8192 * WaveFormat.Channels)));
                    if (got == 0) break;
                    n += got;
                }
                if (n == 0) throw new InvalidDataException();
                if (n < data.Length)
                {
                    clip = data;
                    Samples = n;
                }
                else reader.Position = 0;
            }
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public void Seek(double fraction)
    {
        lock (gate)
        {
            int channels = WaveFormat.Channels;
            long frame = (long)(Math.Clamp(fraction, 0, 1) * (Samples / channels));
            long pos = Math.Max(0, Math.Min(frame * channels, Samples - channels));
            if (clip == null) reader.Position = pos * sizeof(float);
            else index = (int)pos;
            limiterGain = 1f;
        }
    }

    public int Read(Span<float> buffer)
    {
        lock (gate)
        {
            int filled = 0;
            bool rewound = false;
            while (filled < buffer.Length)
            {
                int n;
                if (clip != null)
                {
                    n = Math.Min((int)Samples - index, buffer.Length - filled);
                    clip.AsSpan(index, n).CopyTo(buffer[filled..]);
                    index += n;
                }
                else n = reader.Read(buffer[filled..]);
                if (n == 0)
                {
                    if (!Repeat || rewound) break;
                    if (clip == null) reader.Position = 0;
                    index = 0;
                    rewound = true;
                    continue;
                }
                filled += n;
                rewound = false;
            }
            ApplyGain(buffer[..filled]);
            return filled;
        }
    }

    void ApplyGain(Span<float> samples)
    {
        float level = gain;
        if (level <= 1f)
        {
            limiterGain = 1f;
            if (level == 0) samples.Clear();
            else if (level != 1f)
                for (int i = 0; i < samples.Length; i++) samples[i] *= level;
            return;
        }

        const float knee = 0.86f;
        const float headroom = 0.98f - knee;
        int channels = WaveFormat.Channels;
        for (int offset = 0; offset < samples.Length; offset += channels)
        {
            var frame = samples.Slice(offset, Math.Min(channels, samples.Length - offset));
            float peak = 0f;
            foreach (float sample in frame) peak = Math.Max(peak, Math.Abs(sample));
            peak *= level;
            float allowedGain = 1f;
            if (peak > knee)
            {
                float above = peak - knee;
                float limitedPeak = knee + headroom * (above / (above + headroom));
                allowedGain = limitedPeak / peak;
            }
            // Share gain across channels and release gradually to preserve the stereo balance.
            limiterGain = Math.Min(allowedGain, limiterGain + (1f - limiterGain) * limiterRelease);
            float frameGain = limiterGain * level;
            for (int i = 0; i < frame.Length; i++) frame[i] *= frameGain;
        }
    }

    public float[] Analyze(string path, CancellationToken token)
    {
        const int count = 96;
        var peaks = new float[count];
        using var file = clip == null ? new AudioFileReader(path) : null;
        var scratch = new float[8192 * WaveFormat.Channels];
        long position = 0;
        for (int k = 0; k < count; k++)
        {
            token.ThrowIfCancellationRequested();
            long end = ((k + 1) * Samples / count) / WaveFormat.Channels * WaveFormat.Channels;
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
                foreach (float f in part)
                {
                    peak = Math.Max(peak, Math.Abs(f));
                    power += f * f;
                }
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
        lock (gate) reader.Dispose();
    }
}
