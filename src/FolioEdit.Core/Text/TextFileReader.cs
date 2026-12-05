using System.Buffers;
using System.IO.Hashing;
using System.Text;
using System.Text.Unicode;

namespace FolioEdit.Core.Text;

/// <param name="MaxLineLength">Longest line in UTF-8 bytes (without its line ending).</param>
public sealed record TextReadResult(TextFormat Format, bool IsAmbiguous, FileStamp Stamp, long Utf8Length, long MaxLineLength = 0);

/// <summary>
/// Streams a text file into an <see cref="IUtf8Sink"/> in fixed-size chunks. UTF-8 input is passed
/// through untouched; other encodings are transcoded chunk by chunk. The whole file is never held
/// as a managed string.
/// </summary>
public static class TextFileReader
{
    public const int DefaultChunkSize = 64 * 1024;

    public static TextReadResult Read(string path, IUtf8Sink sink, TextEncodingKind? forced = null, int chunkSize = DefaultChunkSize)
    {
        using var fs = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 0,
            Options = FileOptions.SequentialScan,
        });
        long lastWrite = File.GetLastWriteTimeUtc(path).Ticks;
        var result = Read(fs, sink, forced, chunkSize);
        return result with { Stamp = result.Stamp with { LastWriteUtcTicks = lastWrite } };
    }

    /// <summary>Reads from a seekable stream. The returned stamp has no timestamp.</summary>
    public static TextReadResult Read(Stream stream, IUtf8Sink sink, TextEncodingKind? forced = null, int chunkSize = DefaultChunkSize)
    {
        if (!stream.CanSeek) throw new ArgumentException("Stream must be seekable.", nameof(stream));
        chunkSize = Math.Max(chunkSize, 16);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(chunkSize + 4);
        try
        {
            long start = stream.Position;
            int headLength = ReadAtLeast(stream, buffer, Math.Min(chunkSize, 4096));
            var head = buffer.AsSpan(0, headLength);

            bool hasBom = EncodingDetector.TryDetectBom(head, out var bomKind, out int bomLength);
            TextEncodingKind kind;
            bool ambiguous = false;
            if (forced is { } f)
            {
                kind = f;
                if (!hasBom || bomKind != f) { hasBom = false; bomLength = 0; }
            }
            else if (hasBom)
            {
                kind = bomKind;
            }
            else if (EncodingDetector.GuessUtf16WithoutBom(head) is { } guess)
            {
                kind = guess;
                ambiguous = true;
            }
            else
            {
                kind = TextEncodingKind.Utf8;
            }

            var counter = new LineEndingCounter(sink);
            if (kind == TextEncodingKind.Utf8)
            {
                stream.Position = start + bomLength;
                var hash = new XxHash3();
                if (bomLength > 0) hash.Append(TextEncodings.Bom(TextEncodingKind.Utf8));
                bool valid = PassThroughUtf8(stream, counter, buffer, chunkSize, hash, stopOnInvalid: forced is null && !hasBom);
                if (valid || forced is not null || hasBom)
                {
                    long length = stream.Position - start;
                    return Finish(kind, hasBom, ambiguous, counter, length, hash.GetCurrentHashAsUInt64());
                }
                // Not UTF-8: start over as CP949 (the most likely legacy encoding for Korean text).
                sink.Reset();
                counter = new LineEndingCounter(sink);
                kind = TextEncodingKind.Cp949;
                ambiguous = true;
                hasBom = false;
                bomLength = 0;
            }

            stream.Position = start + bomLength;
            var hash2 = new XxHash3();
            if (bomLength > 0) hash2.Append(TextEncodings.Bom(kind));
            Transcode(stream, TextEncodings.Get(kind), counter, buffer, chunkSize, hash2);
            return Finish(kind, hasBom, ambiguous, counter, stream.Position - start, hash2.GetCurrentHashAsUInt64());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static TextReadResult Finish(TextEncodingKind kind, bool bom, bool ambiguous, LineEndingCounter counter, long length, ulong hash)
        => new(new TextFormat(kind, bom, counter.Dominant), ambiguous, new FileStamp(length, 0, hash), counter.Total, counter.MaxLineLength);

    private static int ReadAtLeast(Stream s, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buffer, total, count - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    /// <returns>false when invalid UTF-8 was found and <paramref name="stopOnInvalid"/> is set.</returns>
    private static bool PassThroughUtf8(Stream stream, IUtf8Sink sink, byte[] buffer, int chunkSize, XxHash3 hash, bool stopOnInvalid)
    {
        int carry = 0;
        while (true)
        {
            int n = stream.Read(buffer, carry, chunkSize);
            if (n > 0) hash.Append(buffer.AsSpan(carry, n));
            int available = carry + n;
            bool eof = n == 0;
            int tail = eof ? 0 : EncodingDetector.IncompleteUtf8Tail(buffer.AsSpan(0, available));
            var complete = buffer.AsSpan(0, available - tail);
            if (stopOnInvalid && !Utf8.IsValid(complete)) return false;
            if (!complete.IsEmpty) sink.Append(complete);
            if (eof) return true;
            buffer.AsSpan(available - tail, tail).CopyTo(buffer);
            carry = tail;
        }
    }

    private static void Transcode(Stream stream, Encoding source, IUtf8Sink sink, byte[] buffer, int chunkSize, XxHash3 hash)
    {
        var decoder = source.GetDecoder();
        var encoder = TextEncodings.Utf8.GetEncoder();
        char[] chars = ArrayPool<char>.Shared.Rent(source.GetMaxCharCount(chunkSize) + 2);
        byte[] utf8 = ArrayPool<byte>.Shared.Rent(TextEncodings.Utf8.GetMaxByteCount(chars.Length));
        try
        {
            while (true)
            {
                int n = stream.Read(buffer, 0, chunkSize);
                bool eof = n == 0;
                if (n > 0) hash.Append(buffer.AsSpan(0, n));
                int charCount = decoder.GetChars(buffer, 0, n, chars, 0, flush: eof);
                int byteCount = encoder.GetBytes(chars, 0, charCount, utf8, 0, flush: eof);
                if (byteCount > 0) sink.Append(utf8.AsSpan(0, byteCount));
                if (eof) break;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
            ArrayPool<byte>.Shared.Return(utf8);
        }
    }

    /// <summary>Counts line endings and the longest line in the UTF-8 stream while forwarding it.</summary>
    private sealed class LineEndingCounter(IUtf8Sink inner) : IUtf8Sink
    {
        private long _crlf, _lf, _cr;
        private bool _pendingCr;
        private long _lineStart, _maxLine;
        public long Total { get; private set; }

        public long MaxLineLength => Math.Max(_maxLine, _pendingCr ? 0 : Total - _lineStart);

        public void Append(ReadOnlySpan<byte> utf8)
        {
            long baseOffset = Total;
            Total += utf8.Length;
            int i = 0;
            if (_pendingCr && utf8.Length > 0)
            {
                if (utf8[0] == (byte)'\n') { _crlf++; i = 1; } else _cr++;
                _pendingCr = false;
                _lineStart = baseOffset + i;
            }
            while (true)
            {
                int k = utf8[i..].IndexOfAny((byte)'\r', (byte)'\n');
                if (k < 0) break;
                i += k;
                long length = baseOffset + i - _lineStart;
                if (length > _maxLine) _maxLine = length;
                if (utf8[i] == (byte)'\n') { _lf++; i++; _lineStart = baseOffset + i; continue; }
                if (i + 1 == utf8.Length) { _pendingCr = true; i++; break; }
                if (utf8[i + 1] == (byte)'\n') { _crlf++; i += 2; } else { _cr++; i++; }
                _lineStart = baseOffset + i;
            }
            inner.Append(utf8);
        }

        public void Reset()
        {
            _crlf = _lf = _cr = 0; _pendingCr = false; Total = 0; _lineStart = 0; _maxLine = 0;
            inner.Reset();
        }

        public LineEnding Dominant
        {
            get
            {
                long cr = _cr + (_pendingCr ? 1 : 0);
                if (_crlf == 0 && _lf == 0 && cr == 0) return LineEnding.CrLf;
                if (_crlf >= _lf && _crlf >= cr) return LineEnding.CrLf;
                return _lf >= cr ? LineEnding.Lf : LineEnding.Cr;
            }
        }
    }
}
