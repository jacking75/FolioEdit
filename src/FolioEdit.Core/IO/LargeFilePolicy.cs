namespace FolioEdit.Core.IO;

public enum LoadProfile
{
    /// <summary>Full editing with highlighting and wrapping.</summary>
    Normal,
    /// <summary>Editable, but highlighting and word wrap are off (very long lines).</summary>
    Reduced,
    /// <summary>Opened read-only without undo history, highlighting or word wrap; loaded in the background.</summary>
    Large,
}

public static class LargeFilePolicy
{
    public const long LargeFileBytes = 32L * 1024 * 1024;

    /// <summary>Lines longer than this make layout and lexing slow enough to disable both.</summary>
    public const long LongLineBytes = 64 * 1024;

    public static bool IsLarge(long length) => length >= LargeFileBytes;

    /// <summary>Profile decided before loading, from the file size only.</summary>
    public static LoadProfile BeforeLoad(long fileLength) => IsLarge(fileLength) ? LoadProfile.Large : LoadProfile.Normal;

    /// <summary>Final profile once the content (and its longest line) is known.</summary>
    public static LoadProfile AfterLoad(LoadProfile initial, long utf8Length, long maxLineLength)
    {
        if (initial == LoadProfile.Large || IsLarge(utf8Length)) return LoadProfile.Large;
        return maxLineLength >= LongLineBytes ? LoadProfile.Reduced : LoadProfile.Normal;
    }
}
