using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NaPovtore;

// Win-x64 only. Keep pinned spans local to a call and off the managed heap.
// No JSON, callbacks, allocations or locks on the audio path.
internal static unsafe partial class RustCore
{
    const string Library = "vpadlu_core";
    static RustCore()
    {
        if (vpadlu_abi() != 2) throw new BadImageFormatException("Incompatible Vpadlu core");
    }

    // Trigger DLL loading and the ABI check on the opening worker, before WASAPI starts.
    internal static void Initialize() { }

    [DllImport(Library)] static extern uint vpadlu_abi();
    [DllImport(Library)] static extern float vp_gain(float* data, int length, int channels, float level, float envelope, float release, int protect);
    [DllImport(Library)] static extern int vp_clip(float* src, int length, float* dst, int capacity, ref int index, int repeat);
    [DllImport(Library)] static extern void vp_power(float* data, int length, ref float peak, ref double power);
    [DllImport(Library)] static extern nint vp_fft_new(int sampleRate, int* edges);
    [DllImport(Library)] static extern void vp_fft_free(nint plan);
    [DllImport(Library)] static extern int vp_fft(FftPlan plan, float* data, int length, float* output);

    internal static float Gain(Span<float> samples, int channels, float level, float envelope, float release, bool protect=false)
    {
        fixed (float* data = samples) return vp_gain(data, samples.Length, channels, level, envelope, release,protect ? 1 : 0);
    }

    [DllImport(Library)] static extern nint vp_surround_new(int sampleRate);
    [DllImport(Library)] static extern int vp_surround(Surround state, float* data, int length, float amount);
    [DllImport(Library)] static extern void vp_surround_reset(Surround state);
    [DllImport(Library)] static extern void vp_surround_free(nint state);

    internal sealed class Surround : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal Surround(int rate) : base(true)
        {
            SetHandle(vp_surround_new(rate));
            if (IsInvalid) throw new ArgumentOutOfRangeException(nameof(rate));
        }
        internal bool Process(Span<float> samples,float amount)
        {
            fixed (float* data=samples) return vp_surround(this,data,samples.Length,amount)!=0;
        }
        internal void Reset()=>vp_surround_reset(this);
        protected override bool ReleaseHandle() { vp_surround_free(handle); return true; }
    }

    internal static int Clip(ReadOnlySpan<float> clip, Span<float> output, ref int index, bool repeat)
    {
        fixed (float* src = clip, dst = output)
            return vp_clip(src, clip.Length, dst, output.Length, ref index, repeat ? 1 : 0);
    }

    internal static void Power(ReadOnlySpan<float> samples, ref float peak, ref double power)
    {
        fixed (float* data = samples) vp_power(data, samples.Length, ref peak, ref power);
    }

    [InlineArray(MusicSpectrum.Count)] internal struct BandsBuffer { float first; }
    [InlineArray(MusicSpectrum.Groups)] internal struct LevelsBuffer { float first; }
    [InlineArray(MusicSpectrum.Groups*MusicSpectrum.HistoryLength)] internal struct HistoryBuffer { float first; }

    // Same sequential layout as native/src/meter.rs. Pass by reference to
    // update all bands and the history ring without marshaling any arrays.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Meter
    {
        internal long Received, Advanced, Sampled;
        internal int Head, Version;
        internal float Reference, SlowBass, Beat, Energy;
        internal BandsBuffer Target, Bands;
        internal LevelsBuffer Levels;
        internal HistoryBuffer History;
    }

    [DllImport(Library)] static extern int vp_meter(Meter* state, int size, long now, int playing, float* input);
    internal static void Update(ref Meter meter, bool playing, ReadOnlySpan<float> input)
    {
        if (input.Length is not (0 or 16)) throw new ArgumentException(nameof(input));
        fixed (Meter* state = &meter)
        fixed (float* data = input)
            if (vp_meter(state, sizeof(Meter), Environment.TickCount64, playing ? 1 : 0, data) == 0)
                throw new BadImageFormatException("Incompatible Vpadlu meter");
    }

    internal sealed class FftPlan : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal FftPlan(int rate) : base(true)
        {
            if (MusicSpectrum.Edges.Length != 17) throw new InvalidOperationException();
            fixed (int* edges = MusicSpectrum.Edges) SetHandle(vp_fft_new(rate, edges));
            if (IsInvalid) throw new ArgumentOutOfRangeException(nameof(rate));
        }

        // A single worker owns the plan. SafeHandle retains it during the call.
        internal bool Analyze(ReadOnlySpan<float> input, Span<float> db)
        {
            if (db.Length != 16) throw new ArgumentException(nameof(db));
            fixed (float* data = input, output = db) return vp_fft(this, data, input.Length, output) != 0;
        }

        protected override bool ReleaseHandle()
        {
            vp_fft_free(handle);
            return true;
        }
    }
}
