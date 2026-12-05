using FolioEdit.Core.Text;

namespace FolioEdit.Core.Recovery;

/// <summary>Byte gap buffer used to replay recovery deltas onto a base copy.</summary>
public sealed class GapBuffer : IUtf8Content
{
    private byte[] _buffer;
    private int _gapStart;
    private int _gapEnd;

    public GapBuffer(ReadOnlySpan<byte> initial, int extraCapacity = 4096)
    {
        _buffer = new byte[initial.Length + Math.Max(extraCapacity, 16)];
        initial.CopyTo(_buffer);
        _gapStart = initial.Length;
        _gapEnd = _buffer.Length;
    }

    private GapBuffer(int length, int extraCapacity)
    {
        _buffer = new byte[length + Math.Max(extraCapacity, 16)];
        _gapStart = length;
        _gapEnd = _buffer.Length;
    }

    /// <summary>Creates a buffer of <paramref name="length"/> bytes to be filled through <see cref="InitialSpan"/>.</summary>
    internal static GapBuffer Allocate(int length, int extraCapacity = 4096) => new(length, extraCapacity);

    internal Span<byte> InitialSpan => _buffer.AsSpan(0, _gapStart);

    public long Length => _buffer.Length - (_gapEnd - _gapStart);
    public int SegmentCount => 2;

    public ReadOnlySpan<byte> GetSegment(int index)
        => index == 0 ? _buffer.AsSpan(0, _gapStart) : _buffer.AsSpan(_gapEnd);

    public void Insert(long position, ReadOnlySpan<byte> data)
    {
        if (position < 0 || position > Length) throw new ArgumentOutOfRangeException(nameof(position));
        MoveGap((int)position);
        EnsureGap(data.Length);
        data.CopyTo(_buffer.AsSpan(_gapStart));
        _gapStart += data.Length;
    }

    public void Delete(long position, long length)
    {
        if (position < 0 || length < 0 || position + length > Length) throw new ArgumentOutOfRangeException(nameof(position));
        MoveGap((int)position);
        _gapEnd += (int)length;
    }

    public byte[] ToArray()
    {
        var result = new byte[Length];
        GetSegment(0).CopyTo(result);
        GetSegment(1).CopyTo(result.AsSpan(_gapStart));
        return result;
    }

    private void MoveGap(int position)
    {
        if (position == _gapStart) return;
        int gap = _gapEnd - _gapStart;
        if (position < _gapStart)
        {
            int count = _gapStart - position;
            Buffer.BlockCopy(_buffer, position, _buffer, _gapEnd - count, count);
        }
        else
        {
            int count = position - _gapStart;
            Buffer.BlockCopy(_buffer, _gapEnd, _buffer, _gapStart, count);
        }
        _gapStart = position;
        _gapEnd = position + gap;
    }

    private void EnsureGap(int needed)
    {
        int gap = _gapEnd - _gapStart;
        if (gap >= needed) return;
        int tail = _buffer.Length - _gapEnd;
        int newSize = Math.Max(_buffer.Length * 2, _buffer.Length - gap + needed + 4096);
        var next = new byte[newSize];
        Buffer.BlockCopy(_buffer, 0, next, 0, _gapStart);
        Buffer.BlockCopy(_buffer, _gapEnd, next, newSize - tail, tail);
        _buffer = next;
        _gapEnd = newSize - tail;
    }
}
