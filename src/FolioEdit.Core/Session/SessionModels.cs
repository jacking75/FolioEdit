using FolioEdit.Core.Text;

namespace FolioEdit.Core.Session;

public enum SplitOrientation
{
    /// <summary>Children side by side (left | right).</summary>
    Horizontal,
    /// <summary>Children stacked (top / bottom).</summary>
    Vertical,
}

public enum TabMode
{
    Edit,
    Preview,
    Html,
}

public sealed class SessionState
{
    public int FormatVersion { get; set; } = 1;
    public WindowPlacement? Window { get; set; }
    public List<WorkspaceState> Workspaces { get; set; } = [];
    public int ActiveWorkspace { get; set; }
    public List<DocumentRecord> Documents { get; set; } = [];
    public int UntitledCounter { get; set; }
}

public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class WorkspaceState
{
    public string Name { get; set; } = "";
    public SplitNodeState Root { get; set; } = new();
    /// <summary>Index of the focused pane in left-to-right leaf order.</summary>
    public int FocusedPane { get; set; }
}

/// <summary>Either a leaf (<see cref="Pane"/> set) or a branch (<see cref="First"/>/<see cref="Second"/> set).</summary>
public sealed class SplitNodeState
{
    public SplitOrientation Orientation { get; set; }
    public double Ratio { get; set; } = 0.5;
    public SplitNodeState? First { get; set; }
    public SplitNodeState? Second { get; set; }
    public PaneState? Pane { get; set; }
}

public sealed class PaneState
{
    public List<TabState> Tabs { get; set; } = [];
    public int ActiveTab { get; set; }
}

public sealed class TabState
{
    public string DocumentId { get; set; } = "";
    public TabMode Mode { get; set; }
    public ViewState View { get; set; } = new();
}

public sealed class ViewState
{
    public long Anchor { get; set; }
    public long Caret { get; set; }
    public long FirstLine { get; set; }
    public int XOffset { get; set; }
    public int Zoom { get; set; }

    public ViewState Clone() => (ViewState)MemberwiseClone();
}

public sealed class DocumentRecord
{
    public string Id { get; set; } = "";
    /// <summary>Full path for file-backed documents; null for untitled documents.</summary>
    public string? Path { get; set; }
    /// <summary>Display name for untitled documents.</summary>
    public string? Title { get; set; }
    /// <summary>Storage location kind ("local" or "drive").</summary>
    public string Storage { get; set; } = "local";
    public TextEncodingKind Encoding { get; set; }
    public bool HasBom { get; set; }
    public bool EncodingAmbiguous { get; set; }
    public LineEnding LineEnding { get; set; }
    /// <summary>Per-document language override (language id, or "text" for none); null = by extension.</summary>
    public string? Language { get; set; }
    /// <summary>The on-disk version the document was last loaded from or saved to.</summary>
    public FileStampRecord? Saved { get; set; }
    public bool Dirty { get; set; }
    /// <summary>Kept as a draft with no open tab ("초안으로 보관").</summary>
    public bool Archived { get; set; }
    /// <summary>Recovery content for dirty documents; null means the document loads from <see cref="Path"/>.</summary>
    public RecoveryRef? Recovery { get; set; }
    /// <summary>Google Drive binding (Storage == "drive").</summary>
    public DriveLink? Drive { get; set; }
}

/// <summary>Where a Drive document lives and which remote version it is based on.</summary>
public sealed class DriveLink
{
    public string Account { get; set; } = "";
    /// <summary>Null until the first successful upload (a new file or an exported Google Docs copy).</summary>
    public string? FileId { get; set; }
    public string? FolderId { get; set; }
    /// <summary>Display path of the folder ("내 드라이브/notes/2026").</summary>
    public string? FolderPath { get; set; }
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "text/plain";
    /// <summary>Remote version the local text is based on (0 = none yet).</summary>
    public long BaseVersion { get; set; }
    /// <summary>Id written into appProperties on create so a lost response can be detected without duplicates.</summary>
    public string? UploadId { get; set; }
    /// <summary>The user asked to upload and it has not succeeded yet (offline / sign-in expired).</summary>
    public bool PendingUpload { get; set; }
    /// <summary>Exported from this Google Docs file (kept untouched; saving creates a new .md file).</summary>
    public string? ExportedFrom { get; set; }
    public DateTimeOffset? LastChecked { get; set; }
    /// <summary>Local copy of the last downloaded/uploaded content (offline opening, clean restarts).</summary>
    public string? CachePath { get; set; }
    /// <summary>The last upload ended in a conflict that is not resolved yet.</summary>
    public bool Conflict { get; set; }

    public DriveLink Clone() => (DriveLink)MemberwiseClone();

    // A cancelled Save Copy must leave the original version, cache and upload identity intact.
    public DriveLink NewCopy(string name) => new()
    {
        Account = Account, FolderId = FolderId, FolderPath = FolderPath,
        Name = name, MimeType = MimeType, UploadId = Guid.NewGuid().ToString("N"),
    };
}

public sealed class FileStampRecord
{
    public long Length { get; set; }
    public long LastWriteUtcTicks { get; set; }
    public ulong Hash { get; set; }

    public static FileStampRecord From(FileStamp s) => new() { Length = s.Length, LastWriteUtcTicks = s.LastWriteUtcTicks, Hash = s.Hash };
    public FileStamp ToStamp() => new(Length, LastWriteUtcTicks, Hash);
}

public sealed class RecoveryRef
{
    public int Generation { get; set; }
    public long LogLength { get; set; }
}
