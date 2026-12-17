using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;

namespace NaPovtore;

internal static unsafe partial class RustCore
{
    // Keep in sync with native/src/cloud.rs. Codes 0 and -1 reject invalid
    // events. A rejected spectrum still releases the outstanding sample request.
    static readonly string[] Events = ["", "spectrum", "ready","duration","speed","noSpeed",
        "eqApplied","noEq","play","pause","end","position","blocked","noBoost"];

    [DllImport(Library)] static extern int vp_widget(byte* json, int length, float* bands, out double value);

    internal static string WidgetEvent(string json, Span<float> bands, out double value)
    {
        value=0;
        if (bands.Length != 16 || json.Length>2048) return "";
        Span<byte> bytes=stackalloc byte[Encoding.UTF8.GetByteCount(json)];
        Encoding.UTF8.GetBytes(json,bytes);
        fixed (byte* data=bytes)
        fixed (float* output=bands)
        {
            int code=vp_widget(data,bytes.Length,output,out value);
            return code<0 ? "invalidSpectrum" : Events[code];
        }
    }

    // A snapshot can change several times while scrolling. Build WPF objects
    // only once, after polling ends. All native buffers are freed immediately.
    internal sealed class CollectionPage
    {
        byte[] packed = new byte[5];
        internal int Count => BinaryPrimitives.ReadInt32LittleEndian(packed);
        internal bool HasArtwork => packed[4]!=0;

        internal void Read(string json)
        {
            var bytes=ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(json));
            try
            {
                int length=Encoding.UTF8.GetBytes(json,bytes);
                fixed (byte* data=bytes)
                {
                    byte* result=vp_request(Request.Page,data,length,out int size);
                    if (result==null) throw new JsonException("Invalid SoundCloud list");
                    try
                    {
                        if (size<5) throw new JsonException("Truncated SoundCloud list");
                        if (packed.Length<size) packed=new byte[size];
                        new ReadOnlySpan<byte>(result,size).CopyTo(packed);
                    }
                    finally { vp_release(result,size); }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(bytes,clearArray:true); }
        }

        static string ReadField(ref ReadOnlySpan<byte> buffer)
        {
            int length=BinaryPrimitives.ReadInt32LittleEndian(buffer);
            string value=Encoding.UTF8.GetString(buffer.Slice(4,length));
            buffer=buffer[(4+length)..];
            return value;
        }

        internal List<SongItem> Tracks()
        {
            int count=Count;
            var items=new List<SongItem>(count);
            ReadOnlySpan<byte> data=packed.AsSpan(5);
            for (int i=0;i<count;i++)
            {
                byte flags=data[0];
                data=data[1..];
                string link=ReadField(ref data), name=ReadField(ref data);
                string artist=ReadField(ref data), artwork=ReadField(ref data);
                if (!Links.Trusted(link)) continue;
                if (!Uri.TryCreate(artwork,UriKind.Absolute,out var art) || art.Scheme!="https" ||
                    !art.Host.EndsWith(".sndcdn.com",StringComparison.OrdinalIgnoreCase)) artwork="";
                items.Add(new SongItem { Link=link, Name=name, Artist=artist, Artwork=artwork,
                    IsPlaylist=(flags&1)!=0, IsLiked=(flags&2)!=0 });
            }
            return items;
        }
    }

    internal enum PageAction { Wait, Scroll, Done }
    [DllImport(Library)] static extern PageAction vp_scan(ref PageScan state, int step, int rows, int artwork);
    [StructLayout(LayoutKind.Sequential)]
    internal struct PageScan(string mode, bool more, int knownCount)
    {
        internal int Limit=mode=="detail" ? 34 : 24;
        int previous=-1, steady=0, known=knownCount, paging=more ? 1 : 0, search=mode=="search" ? 1 : 0;
        internal readonly int Delay => steady==0 ? 240 : 180;
        internal PageAction Observe(int step, int rows, bool artwork) =>
            vp_scan(ref this,step,rows,artwork ? 1 : 0);
    }
}
