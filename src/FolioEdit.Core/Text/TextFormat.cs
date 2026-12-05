namespace FolioEdit.Core.Text;

public enum TextEncodingKind
{
    Utf8,
    Utf16LE,
    Utf16BE,
    Cp949,
}

public enum LineEnding
{
    CrLf,
    Lf,
    Cr,
}

/// <summary>How a document's bytes are laid out on disk. Preserved on save.</summary>
public readonly record struct TextFormat(TextEncodingKind Encoding, bool HasBom, LineEnding LineEnding)
{
    public static TextFormat NewDocument => new(TextEncodingKind.Utf8, false, LineEnding.CrLf);

    public string EncodingLabel => Encoding switch
    {
        TextEncodingKind.Utf8 => HasBom ? "UTF-8 BOM" : "UTF-8",
        TextEncodingKind.Utf16LE => "UTF-16 LE",
        TextEncodingKind.Utf16BE => "UTF-16 BE",
        TextEncodingKind.Cp949 => "CP949",
        _ => "?",
    };

    public string LineEndingLabel => LineEnding switch
    {
        LineEnding.CrLf => "CRLF",
        LineEnding.Lf => "LF",
        _ => "CR",
    };
}

/// <summary>Identity of a file version: used to detect external changes between runs.</summary>
public readonly record struct FileStamp(long Length, long LastWriteUtcTicks, ulong Hash)
{
    /// <summary>Cheap probe (no hashing). Returns null when the file does not exist.</summary>
    public static (long Length, long LastWriteUtcTicks)? Probe(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        return (info.Length, info.LastWriteTimeUtc.Ticks);
    }
}
