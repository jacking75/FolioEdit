using System.Buffers;
using System.Text;

namespace FolioEdit.Core.Text;

public readonly record struct UnrepresentableChar(long Utf8Offset, string Text);

public sealed record UnrepresentableReport(int Count, IReadOnlyList<UnrepresentableChar> Samples)
{
    public bool IsEmpty => Count == 0;
}

/// <summary>Writes UTF-8 document content to a stream in the document's on-disk format.</summary>
public static class TextEncoder
{
    private const int ChunkBytes = 64 * 1024;

    public static void Write(IUtf8Content content, TextFormat format, Stream destination)
    {
        if (format.HasBom) destination.Write(TextEncodings.Bom(format.Encoding));

        if (format.Encoding == TextEncodingKind.Utf8)
        {
            for (int i = 0; i < content.SegmentCount; i++)
            {
                var seg = content.GetSegment(i);
                while (!seg.IsEmpty)
                {
                    int n = Math.Min(seg.Length, ChunkBytes);
                    destination.Write(seg[..n]);
                    seg = seg[n..];
                }
            }
            return;
        }

        var target = TextEncodings.Get(format.Encoding);
        var decoder = TextEncodings.Utf8.GetDecoder();
        var encoder = target.GetEncoder();
        char[] chars = ArrayPool<char>.Shared.Rent(ChunkBytes + 4);
        byte[] bytes = ArrayPool<byte>.Shared.Rent(target.GetMaxByteCount(chars.Length));
        try
        {
            int segCount = content.SegmentCount;
            for (int i = 0; i < segCount; i++)
            {
                var seg = content.GetSegment(i);
                while (!seg.IsEmpty)
                {
                    int n = Math.Min(seg.Length, ChunkBytes);
                    int c = decoder.GetChars(seg[..n], chars, flush: false);
                    int b = encoder.GetBytes(chars.AsSpan(0, c), bytes, flush: false);
                    destination.Write(bytes, 0, b);
                    seg = seg[n..];
                }
            }
            int fc = decoder.GetChars([], chars, flush: true);
            int fb = encoder.GetBytes(chars.AsSpan(0, fc), bytes, flush: true);
            destination.Write(bytes, 0, fb);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    /// <summary>
    /// Finds characters that cannot be written in <paramref name="target"/> (they would be replaced).
    /// Offsets are UTF-8 byte positions in the content, i.e. editor positions.
    /// </summary>
    public static UnrepresentableReport FindUnrepresentable(IUtf8Content content, TextEncodingKind target, int maxSamples = 20)
    {
        var samples = new List<UnrepresentableChar>();
        int count = 0;
        long offset = 0;
        Span<byte> carry = stackalloc byte[4];
        int carryLen = 0;
        int segCount = content.SegmentCount;

        for (int s = 0; s < segCount; s++)
        {
            var seg = content.GetSegment(s);
            if (seg.IsEmpty) continue;
            if (carryLen > 0)
            {
                // A sequence split across the segment boundary.
                int take = Math.Min(4 - carryLen, seg.Length);
                seg[..take].CopyTo(carry[carryLen..]);
                var status = Rune.DecodeFromUtf8(carry[..(carryLen + take)], out var rune, out int consumed);
                Check(rune, status, offset);
                if (consumed <= carryLen)
                {
                    offset += carryLen;
                }
                else
                {
                    offset += consumed;
                    seg = seg[(consumed - carryLen)..];
                }
                carryLen = 0;
            }

            while (!seg.IsEmpty)
            {
                int ascii = seg.IndexOfAnyExceptInRange((byte)0, (byte)0x7F);
                if (ascii < 0) { offset += seg.Length; break; }
                offset += ascii;
                seg = seg[ascii..];

                var st = Rune.DecodeFromUtf8(seg, out var r, out int used);
                if (st == OperationStatus.NeedMoreData && s + 1 < segCount)
                {
                    seg.CopyTo(carry);
                    carryLen = seg.Length;
                    break;
                }
                Check(r, st, offset);
                offset += used;
                seg = seg[used..];
            }
        }
        if (carryLen > 0) Check(default, OperationStatus.InvalidData, offset);
        return new UnrepresentableReport(count, samples);

        void Check(Rune rune, OperationStatus status, long at)
        {
            bool bad = status != OperationStatus.Done
                ? target != TextEncodingKind.Utf8
                : !IsRepresentable(rune, target);
            if (!bad) return;
            count++;
            if (samples.Count < maxSamples)
                samples.Add(new UnrepresentableChar(at, status == OperationStatus.Done ? rune.ToString() : "�"));
        }
    }

    private static byte[]? s_cp949Map;

    public static bool IsRepresentable(Rune rune, TextEncodingKind target)
    {
        if (target != TextEncodingKind.Cp949) return true;
        if (rune.Value < 0x80) return true;
        if (rune.Value > 0xFFFF) return false;
        var map = s_cp949Map ??= BuildMap(TextEncodings.Cp949);
        return (map[rune.Value >> 3] & (1 << (rune.Value & 7))) != 0;
    }

    private static byte[] BuildMap(Encoding baseEncoding)
    {
        var fallback = new FlagFallback();
        var enc = Encoding.GetEncoding(baseEncoding.CodePage, fallback, DecoderFallback.ReplacementFallback);
        var map = new byte[8192];
        Span<char> one = stackalloc char[1];
        for (int c = 0; c < 0x10000; c++)
        {
            if (c is >= 0xD800 and <= 0xDFFF) continue;
            one[0] = (char)c;
            fallback.Hit = false;
            enc.GetByteCount(one);
            if (!fallback.Hit) map[c >> 3] |= (byte)(1 << (c & 7));
        }
        return map;
    }

    private sealed class FlagFallback : EncoderFallback
    {
        public bool Hit;
        public override int MaxCharCount => 0;
        public override EncoderFallbackBuffer CreateFallbackBuffer() => new Buffer(this);

        private sealed class Buffer(FlagFallback owner) : EncoderFallbackBuffer
        {
            public override int Remaining => 0;
            public override bool Fallback(char charUnknown, int index) { owner.Hit = true; return false; }
            public override bool Fallback(char high, char low, int index) { owner.Hit = true; return false; }
            public override char GetNextChar() => '\0';
            public override bool MovePrevious() => false;
        }
    }
}
