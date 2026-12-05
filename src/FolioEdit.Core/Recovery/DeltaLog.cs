using System.Buffers.Binary;
using System.IO.Hashing;

namespace FolioEdit.Core.Recovery;

/// <summary>
/// Append-only change log format. File = header + records; record = [u32 bodyLength][body][u32 crc32(body)].
/// Body = [u8 op][i64 position] followed by inserted bytes (insert) or [i64 length] (delete).
/// </summary>
public static class DeltaLog
{
    public static ReadOnlySpan<byte> Header => "FELOG001"u8;
    public const int HeaderLength = 8;

    internal const byte OpInsert = 1;
    internal const byte OpDelete = 2;

    public readonly record struct ReplayResult(int Records, long ValidLength, bool ReachedEnd);

    /// <summary>Applies records to <paramref name="target"/> until the end or the first damaged record.</summary>
    public static ReplayResult Replay(ReadOnlySpan<byte> log, GapBuffer target)
    {
        if (log.Length < HeaderLength || !log[..HeaderLength].SequenceEqual(Header))
            return new ReplayResult(0, 0, false);
        int pos = HeaderLength;
        int records = 0;
        while (pos < log.Length)
        {
            if (log.Length - pos < 4) break;
            int bodyLength = BinaryPrimitives.ReadInt32LittleEndian(log[pos..]);
            if (bodyLength < 9 || log.Length - pos - 4 < (long)bodyLength + 4) break;
            var body = log.Slice(pos + 4, bodyLength);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(log[(pos + 4 + bodyLength)..]);
            if (Crc32.HashToUInt32(body) != crc) break;

            byte op = body[0];
            long position = BinaryPrimitives.ReadInt64LittleEndian(body[1..]);
            if (op == OpInsert)
            {
                if (position < 0 || position > target.Length) break;
                target.Insert(position, body[9..]);
            }
            else if (op == OpDelete && bodyLength == 17)
            {
                long length = BinaryPrimitives.ReadInt64LittleEndian(body[9..]);
                if (position < 0 || length < 0 || position + length > target.Length) break;
                target.Delete(position, length);
            }
            else
            {
                break;
            }
            pos += 4 + bodyLength + 4;
            records++;
        }
        return new ReplayResult(records, pos, pos == log.Length);
    }
}

/// <summary>
/// Accumulates editor deltas in memory between checkpoints. Adjacent typing and backspacing are
/// coalesced so a burst of keystrokes becomes a single record.
/// </summary>
public sealed class DeltaLogBuilder
{
    private byte[] _buffer = new byte[256];
    private int _length;
    private int _lastRecord = -1;

    public int Length => _length;
    public bool IsEmpty => _length == 0;

    public void AddInsert(long position, ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty) return;
        if (_lastRecord >= 0 && _buffer[_lastRecord + 4] == DeltaLog.OpInsert)
        {
            int bodyLength = BinaryPrimitives.ReadInt32LittleEndian(_buffer.AsSpan(_lastRecord));
            long lastPos = BinaryPrimitives.ReadInt64LittleEndian(_buffer.AsSpan(_lastRecord + 5));
            long lastLen = bodyLength - 9;
            if (position == lastPos + lastLen && _lastRecord + 4 + bodyLength == _length)
            {
                Ensure(text.Length);
                text.CopyTo(_buffer.AsSpan(_length));
                _length += text.Length;
                BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_lastRecord), bodyLength + text.Length);
                return;
            }
        }
        Ensure(4 + 9 + text.Length);
        _lastRecord = _length;
        var span = _buffer.AsSpan(_length);
        BinaryPrimitives.WriteInt32LittleEndian(span, 9 + text.Length);
        span[4] = DeltaLog.OpInsert;
        BinaryPrimitives.WriteInt64LittleEndian(span[5..], position);
        text.CopyTo(span[13..]);
        _length += 4 + 9 + text.Length;
    }

    public void AddDelete(long position, long length)
    {
        if (length <= 0) return;
        if (_lastRecord >= 0 && _buffer[_lastRecord + 4] == DeltaLog.OpDelete)
        {
            var body = _buffer.AsSpan(_lastRecord + 4);
            long lastPos = BinaryPrimitives.ReadInt64LittleEndian(body[1..]);
            long lastLen = BinaryPrimitives.ReadInt64LittleEndian(body[9..]);
            if (position == lastPos)
            {
                BinaryPrimitives.WriteInt64LittleEndian(body[9..], lastLen + length);
                return;
            }
            if (position + length == lastPos)
            {
                BinaryPrimitives.WriteInt64LittleEndian(body[1..], position);
                BinaryPrimitives.WriteInt64LittleEndian(body[9..], lastLen + length);
                return;
            }
        }
        Ensure(4 + 17);
        _lastRecord = _length;
        var span = _buffer.AsSpan(_length);
        BinaryPrimitives.WriteInt32LittleEndian(span, 17);
        span[4] = DeltaLog.OpDelete;
        BinaryPrimitives.WriteInt64LittleEndian(span[5..], position);
        BinaryPrimitives.WriteInt64LittleEndian(span[13..], length);
        _length += 4 + 17;
    }

    /// <summary>Returns the pending records in file format (with checksums) and clears the builder.</summary>
    public byte[] Drain()
    {
        int count = 0;
        for (int p = 0; p < _length;)
        {
            int body = BinaryPrimitives.ReadInt32LittleEndian(_buffer.AsSpan(p));
            p += 4 + body;
            count++;
        }
        var output = new byte[_length + count * 4];
        int o = 0;
        for (int p = 0; p < _length;)
        {
            int body = BinaryPrimitives.ReadInt32LittleEndian(_buffer.AsSpan(p));
            _buffer.AsSpan(p, 4 + body).CopyTo(output.AsSpan(o));
            o += 4 + body;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(o), Crc32.HashToUInt32(_buffer.AsSpan(p + 4, body)));
            o += 4;
            p += 4 + body;
        }
        Clear();
        return output;
    }

    public void Clear()
    {
        _length = 0;
        _lastRecord = -1;
        if (_buffer.Length > 1024 * 1024) _buffer = new byte[256];
    }

    private void Ensure(int extra)
    {
        if (_length + extra <= _buffer.Length) return;
        Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + extra));
    }
}
