using System.Runtime.InteropServices;
using FolioEdit.Core.Text;

namespace FolioEdit.Documents;

/// <summary>
/// A copy of document text in unmanaged memory. Recovery base copies use it so a large document
/// does not leave a large-object-heap array behind until the next full GC.
/// </summary>
internal sealed unsafe class NativeSnapshot : IUtf8Content, IDisposable
{
    private byte* _data;

    public long Length { get; }
    public int SegmentCount => 1;

    private NativeSnapshot(long length)
    {
        Length = length;
        _data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, length));
    }

    public static NativeSnapshot Copy(IUtf8Content source)
    {
        var snap = new NativeSnapshot(source.Length);
        long offset = 0;
        for (int i = 0; i < source.SegmentCount; i++)
        {
            var seg = source.GetSegment(i);
            seg.CopyTo(new Span<byte>(snap._data + offset, seg.Length));
            offset += seg.Length;
        }
        return snap;
    }

    public ReadOnlySpan<byte> GetSegment(int index)
    {
        ObjectDisposedException.ThrowIf(_data == null, this);
        return new ReadOnlySpan<byte>(_data, checked((int)Length));
    }

    public void Dispose()
    {
        if (_data == null) return;
        NativeMemory.Free(_data);
        _data = null;
    }
}
