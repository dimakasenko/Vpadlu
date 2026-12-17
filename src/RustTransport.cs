using System.Runtime.InteropServices;

namespace NaPovtore;

internal static unsafe partial class RustCore
{
    internal const int Stop = -1, Restart = -2, Replay = -3, Refill = -4;
    [DllImport(Library)] static extern int vp_next(int current, int length, int step, int repeat, int station, byte* blocked);
    [DllImport(Library)] static extern int vp_rating(double seconds, int finished, int skipped);

    internal static int Rating(double seconds, bool finished, bool skipped) =>
        vp_rating(seconds, finished ? 1 : 0, skipped ? 1 : 0);

    // step 0 means the track ended. A null set selects ordinary queue rules.
    internal static int Next(List<SongItem> queue, SongItem current, int step, bool repeat,
        HashSet<string>? unavailable)
    {
        int position = queue.IndexOf(current);
        if (unavailable == null || unavailable.Count == 0)
            return vp_next(position,queue.Count,step,repeat ? 1 : 0,unavailable == null ? 0 : 1,null);

        Span<byte> blocked = queue.Count<=512 ? stackalloc byte[queue.Count] : new byte[queue.Count];
        for (int i=0; i<queue.Count; i++) blocked[i] = unavailable.Contains(queue[i].Link) ? (byte)1 : (byte)0;
        fixed (byte* flags = blocked)
            return vp_next(position,queue.Count,step,repeat ? 1 : 0,1,flags);
    }
}
