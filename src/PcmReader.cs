using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NAudio.Wave;

namespace NaPovtore;

internal static unsafe partial class RustCore
{
    [DllImport(Library)] static extern nint vp_open(char* name, int length, out int rate, out int channels, out long samples);
    [DllImport(Library)] static extern int vp_read(Decoder stream, float* buffer, int length);
    [DllImport(Library)] static extern int vp_seek(Decoder stream, long frame);
    [DllImport(Library)] static extern void vp_close(nint stream);

    internal sealed class Decoder : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal Decoder(string path, out int rate, out int channels, out long samples) : base(true)
        {
            fixed (char* name = path) SetHandle(vp_open(name, path.Length, out rate, out channels, out samples));
        }
        internal int Read(Span<float> output)
        {
            fixed (float* data = output) return vp_read(this, data, output.Length);
        }
        internal bool Seek(long frame) => vp_seek(this, frame) != 0;
        protected override bool ReleaseHandle()
        {
            vp_close(handle);
            return true;
        }
    }
}

// PCM lengths and positions are interleaved sample counts, not byte offsets.
// The old decoder covers unusual formats (e.g. compressed WAV) and files with
// a missing duration. Normal streaming and cached clips share the Rust path.
internal sealed class PcmReader : IDisposable
{
    readonly string path;
    RustCore.Decoder? decoder;
    AudioFileReader? fallback;
    internal WaveFormat WaveFormat { get; }
    internal long Samples { get; }
    internal long Position { get; private set; }
    internal bool Native => decoder != null;

    internal PcmReader(string path)
    {
        this.path = path;
        var stream = new RustCore.Decoder(path, out int rate, out int channels, out long samples);
        if (!stream.IsInvalid)
        {
            decoder = stream;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
            Samples = samples;
        }
        else
        {
            stream.Dispose();
            fallback = new AudioFileReader(path);
            WaveFormat = fallback.WaveFormat;
            Samples = fallback.Length / sizeof(float);
        }
    }

    AudioFileReader CompatibilityReader()
    {
        if (fallback != null) return fallback;
        var alternate = new AudioFileReader(path);
        if (alternate.WaveFormat.SampleRate != WaveFormat.SampleRate ||
            alternate.WaveFormat.Channels != WaveFormat.Channels)
        {
            alternate.Dispose();
            throw new InvalidDataException("Incompatible audio format");
        }
        fallback = alternate;
        decoder?.Dispose();
        decoder = null;
        return alternate;
    }

    internal int Read(Span<float> buffer)
    {
        if (buffer.IsEmpty) return 0;
        int n;
        if (decoder != null)
        {
            n = decoder.Read(buffer);
            if (n < 0)
            {
                var reader = CompatibilityReader();
                reader.Position = Position * sizeof(float);
                n = reader.Read(buffer);
            }
        }
        else n = fallback!.Read(buffer);
        Position += n;
        return n;
    }

    internal void Seek(long position)
    {
        if (decoder == null || !decoder.Seek(position / WaveFormat.Channels))
            CompatibilityReader().Position = position * sizeof(float);
        Position = position;
    }

    public void Dispose()
    {
        decoder?.Dispose();
        fallback?.Dispose();
    }
}
