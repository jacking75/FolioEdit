using System.Text;

namespace FolioEdit.Core.Text;

/// <summary>Encoding instances. The code page provider is registered only when CP949 is first needed.</summary>
public static class TextEncodings
{
    private static Encoding? s_cp949;
    private static readonly Lock s_lock = new();

    public static Encoding Utf16LE { get; } = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: false);
    public static Encoding Utf16BE { get; } = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: false);
    public static Encoding Utf8 { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>CP949 with plain replacement fallbacks (no silent best-fit mapping).</summary>
    public static Encoding Cp949
    {
        get
        {
            if (s_cp949 is { } e) return e;
            lock (s_lock)
            {
                if (s_cp949 is null)
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    s_cp949 = Encoding.GetEncoding(949, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
                }
                return s_cp949;
            }
        }
    }

    public static Encoding Get(TextEncodingKind kind) => kind switch
    {
        TextEncodingKind.Utf8 => Utf8,
        TextEncodingKind.Utf16LE => Utf16LE,
        TextEncodingKind.Utf16BE => Utf16BE,
        TextEncodingKind.Cp949 => Cp949,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static ReadOnlySpan<byte> Bom(TextEncodingKind kind) => kind switch
    {
        TextEncodingKind.Utf8 => [0xEF, 0xBB, 0xBF],
        TextEncodingKind.Utf16LE => [0xFF, 0xFE],
        TextEncodingKind.Utf16BE => [0xFE, 0xFF],
        _ => [],
    };
}
