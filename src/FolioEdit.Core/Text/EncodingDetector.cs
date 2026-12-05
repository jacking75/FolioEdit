using System.Text.Unicode;

namespace FolioEdit.Core.Text;

public readonly record struct DetectionResult(TextEncodingKind Encoding, bool HasBom, bool IsAmbiguous);

public static class EncodingDetector
{
    public static bool TryDetectBom(ReadOnlySpan<byte> head, out TextEncodingKind kind, out int bomLength)
    {
        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            kind = TextEncodingKind.Utf8; bomLength = 3; return true;
        }
        if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE)
        {
            kind = TextEncodingKind.Utf16LE; bomLength = 2; return true;
        }
        if (head.Length >= 2 && head[0] == 0xFE && head[1] == 0xFF)
        {
            kind = TextEncodingKind.Utf16BE; bomLength = 2; return true;
        }
        kind = TextEncodingKind.Utf8; bomLength = 0;
        return false;
    }

    /// <summary>
    /// Guesses UTF-16 without a BOM from the distribution of zero bytes (mostly-ASCII UTF-16 text).
    /// </summary>
    public static TextEncodingKind? GuessUtf16WithoutBom(ReadOnlySpan<byte> head)
    {
        int pairs = Math.Min(head.Length, 4096) / 2;
        if (pairs < 2) return null;
        int evenZeros = 0, oddZeros = 0;
        for (int i = 0; i < pairs; i++)
        {
            if (head[2 * i] == 0) evenZeros++;
            if (head[2 * i + 1] == 0) oddZeros++;
        }
        if (oddZeros * 10 >= pairs * 4 && evenZeros * 20 < pairs) return TextEncodingKind.Utf16LE;
        if (evenZeros * 10 >= pairs * 4 && oddZeros * 20 < pairs) return TextEncodingKind.Utf16BE;
        return null;
    }

    /// <summary>Whole-buffer detection. The streaming reader applies the same rules incrementally.</summary>
    public static DetectionResult Detect(ReadOnlySpan<byte> data)
    {
        if (TryDetectBom(data, out var bomKind, out _))
            return new DetectionResult(bomKind, true, false);
        if (GuessUtf16WithoutBom(data) is { } utf16)
            return new DetectionResult(utf16, false, true);
        if (Utf8.IsValid(data))
            return new DetectionResult(TextEncodingKind.Utf8, false, false);
        return new DetectionResult(TextEncodingKind.Cp949, false, true);
    }

    /// <summary>True when the bytes form valid CP949 (ASCII + lead/trail pairs).</summary>
    public static bool IsPlausibleCp949(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b < 0x80) continue;
            if (b < 0x81 || b == 0xFF || i + 1 >= data.Length) return false;
            byte t = data[++i];
            bool ok = t is (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A) or (>= 0x81 and <= 0xFE);
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>Number of trailing bytes that start an incomplete UTF-8 sequence (0..3).</summary>
    internal static int IncompleteUtf8Tail(ReadOnlySpan<byte> s)
    {
        int n = s.Length;
        for (int i = 1; i <= 3 && i <= n; i++)
        {
            byte b = s[n - i];
            if ((b & 0xC0) == 0x80) continue;
            int need = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
            return need > i ? i : 0;
        }
        return 0;
    }
}
