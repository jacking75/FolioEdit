namespace FolioEdit.Core.Settings;

public enum EditorTheme
{
    /// <summary>Light chrome with the dark editor of the mockup.</summary>
    Standard,
    Light,
    Dark,
}

public enum EditorRendering
{
    /// <summary>GDI drawing: fewer threads and less memory.</summary>
    Gdi,
    DirectWrite,
}

public sealed class DriveRecentEntry
{
    public string Account { get; set; } = "";
    public string FileId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? FolderPath { get; set; }
}

public sealed class AppSettings
{
    public const int MaxRecentFiles = 12;

    public string FontName { get; set; } = "Consolas";
    public double FontSize { get; set; } = 11;
    public bool WordWrap { get; set; } = true;
    public bool LineNumbers { get; set; } = true;
    public bool HighlightCurrentLine { get; set; } = true;
    public EditorTheme Theme { get; set; } = EditorTheme.Standard;
    public int TabWidth { get; set; } = 4;
    public bool UseTabs { get; set; }
    public bool AutoIndent { get; set; } = true;
    public bool ShowWhitespace { get; set; }
    public bool ShowLineEndings { get; set; }
    public EditorRendering Rendering { get; set; } = EditorRendering.Gdi;
    public bool ExplorerVisible { get; set; } = true;
    /// <summary>Explorer panel width in logical (96 DPI) pixels.</summary>
    public int ExplorerWidth { get; set; } = DefaultExplorerWidth;
    public const int DefaultExplorerWidth = 224, MinExplorerWidth = 140, MaxExplorerWidth = 800;
    /// <summary>Font size (px) of the Markdown preview.</summary>
    public int PreviewFontSize { get; set; } = 15;
    /// <summary>Scroll the preview along with the source editor.</summary>
    public bool PreviewScrollSync { get; set; } = true;
    /// <summary>Last Drive folder used for saving, per account (account email → folder id).</summary>
    public Dictionary<string, string> DriveLastFolders { get; set; } = [];
    /// <summary>Drive documents opened before (explorer "Google Drive" section).</summary>
    public List<DriveRecentEntry> DriveRecent { get; set; } = [];

    public void AddDriveRecent(DriveRecentEntry entry)
    {
        DriveRecent.RemoveAll(e => e.FileId == entry.FileId && string.Equals(e.Account, entry.Account, StringComparison.OrdinalIgnoreCase));
        DriveRecent.Insert(0, entry);
        if (DriveRecent.Count > 30) DriveRecent.RemoveRange(30, DriveRecent.Count - 30);
    }
    public List<string> RecentFiles { get; set; } = [];

    public void AddRecent(string path)
    {
        RemoveRecent(path);
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecentFiles) RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
    }

    public void RemoveRecent(string path)
    {
        for (int i = RecentFiles.Count - 1; i >= 0; i--)
            if (string.Equals(RecentFiles[i], path, StringComparison.OrdinalIgnoreCase)) RecentFiles.RemoveAt(i);
    }

    /// <summary>Clamps values loaded from disk into supported ranges.</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(FontName)) FontName = "Consolas";
        FontSize = Math.Clamp(FontSize, 6, 72);
        TabWidth = Math.Clamp(TabWidth, 1, 16);
        RecentFiles ??= [];
        PreviewFontSize = Math.Clamp(PreviewFontSize, 8, 40);
        ExplorerWidth = Math.Clamp(ExplorerWidth, MinExplorerWidth, MaxExplorerWidth);
        DriveLastFolders ??= [];
        DriveRecent ??= [];
    }
}
