namespace FolioEdit.Core.Text;

/// <summary>
/// Read-only UTF-8 document content exposed as a few contiguous segments, so that callers
/// (e.g. a native gap buffer) can be written out without copying the whole text.
/// </summary>
public interface IUtf8Content
{
    long Length { get; }
    int SegmentCount { get; }
    ReadOnlySpan<byte> GetSegment(int index);
}

/// <summary>Receives decoded UTF-8 text in order while a file is being read.</summary>
public interface IUtf8Sink
{
    void Append(ReadOnlySpan<byte> utf8);

    /// <summary>Discards everything appended so far (used when detection restarts with another encoding).</summary>
    void Reset();
}

public sealed class MemoryContent(ReadOnlyMemory<byte> data) : IUtf8Content
{
    public long Length => data.Length;
    public int SegmentCount => 1;
    public ReadOnlySpan<byte> GetSegment(int index) => data.Span;
}

/// <summary>Sink that accumulates into a growable array. Intended for tests and small buffers.</summary>
public sealed class MemoryUtf8Sink : IUtf8Sink
{
    private byte[] _buffer = new byte[256];
    private int _length;

    public void Append(ReadOnlySpan<byte> utf8)
    {
        if (_length + utf8.Length > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + utf8.Length));
        utf8.CopyTo(_buffer.AsSpan(_length));
        _length += utf8.Length;
    }

    public void Reset() => _length = 0;

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

    public byte[] ToArray() => WrittenSpan.ToArray();
}
