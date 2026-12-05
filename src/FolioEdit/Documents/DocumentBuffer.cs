using FolioEdit.Core.Drive;
using FolioEdit.Core.IO;
using FolioEdit.Core.Recovery;
using FolioEdit.Core.Session;
using FolioEdit.Core.Text;
using FolioEdit.Editor;

namespace FolioEdit.Documents;

internal enum RecoveryMode
{
    /// <summary>Nothing on disk for this document (clean, or never checkpointed).</summary>
    None,
    /// <summary>Next checkpoint must write a fresh base copy.</summary>
    NeedsBase,
    /// <summary>A base copy exists; deltas are appended to its log.</summary>
    Incremental,
}

/// <summary>
/// One open document. The text lives only in the native Scintilla document (<see cref="SciDoc"/>);
/// unloaded documents keep just their path and recovery metadata.
/// </summary>
internal sealed class DocumentBuffer
{
    public required string Id { get; init; }
    public string? Path { get; set; }
    public string? Title { get; set; }
    public string Storage { get; set; } = "local";
    public TextFormat Format { get; set; } = TextFormat.NewDocument;
    public bool EncodingAmbiguous { get; set; }
    public FileStamp? Saved { get; set; }

    /// <summary>Native document pointer (one reference owned by this object), 0 when unloaded.</summary>
    public nint SciDoc { get; set; }
    public bool IsLoaded => SciDoc != 0;

    /// <summary>Scintilla reports the document differs from its save point.</summary>
    public bool SciModified { get; set; }
    /// <summary>Restored or archived draft whose content was never saved to its file.</summary>
    public bool RecoveredUnsaved { get; set; }
    /// <summary>Encoding or line-ending conversion requested but not yet saved.</summary>
    public bool FormatChanged { get; set; }
    /// <summary>The file was deleted or moved while open; the text is kept as unsaved content.</summary>
    public bool SourceMissing { get; set; }
    public bool IsDirty => SciModified || RecoveredUnsaved || FormatChanged || SourceMissing;
    /// <summary>The user's own unsaved changes (excludes the "source missing" state).</summary>
    public bool HasEdits => SciModified || RecoveredUnsaved || FormatChanged;
    /// <summary>Removed from the document list (closed).</summary>
    public bool IsClosed { get; set; }

    /// <summary>Per-document language override (language id or "text"); null = by extension.</summary>
    public string? LanguageOverride { get; set; }
    /// <summary>Language whose lexer is set on the native document ("" = none); null = not applied yet.</summary>
    public string? AppliedLanguage { get; set; }
    /// <summary>Encoding chosen with "다른 인코딩으로 다시 열기"; used again when the file is reloaded.</summary>
    public TextEncodingKind? ForcedEncoding { get; set; }

    public LoadProfile Profile { get; set; }
    /// <summary>A large document switched to full editing by the user.</summary>
    public bool EditUnlocked { get; set; }
    public bool IsReadOnly => Profile == LoadProfile.Large && !EditUnlocked;
    public bool Loading { get; set; }

    public bool Archived { get; set; }
    /// <summary>Message to show once when the document is first displayed (e.g. external change).</summary>
    public string? PendingNotice { get; set; }

    public readonly List<ScintillaView> Views = [];

    // Recovery bookkeeping (UI thread only).
    public RecoveryMode Mode { get; set; }
    public int RecoveryGeneration { get; set; }
    public long RecoveryLogLength { get; set; }
    public long LastBaseLength { get; set; }
    public int LastGeneration { get; set; }
    public bool RecoveryDirty { get; set; }
    private DeltaLogBuilder? _pending;
    public DeltaLogBuilder Pending => _pending ??= new DeltaLogBuilder();
    public bool HasPending => _pending is { IsEmpty: false };

    public string DisplayName => Path is not null ? System.IO.Path.GetFileName(Path) : Title ?? "제목 없음";

    /// <summary>Google Drive binding (Storage == "drive"); null for local and untitled documents.</summary>
    public DriveLink? Drive { get; set; }
    /// <summary>Drive save state shown in the status bar.</summary>
    public DriveSyncTracker? DriveSync { get; set; }
    public bool IsDrive => Drive is not null;

    /// <summary>Name used to pick the document type and language (file path, or the Drive file name).</summary>
    public string? TypeName => Path ?? Drive?.Name;
    /// <summary>File the text is read from: the local path, or the Drive document's cached copy.</summary>
    public string? SourcePath => Path ?? Drive?.CachePath;

    public bool IsHtml => TypeName is { } n && (n.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));
    public bool IsMarkdown => TypeName is { } n && (n.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase));

    public TabMode DefaultMode => IsHtml ? TabMode.Html : TabMode.Edit;

    public DocumentRecord ToRecord() => new()
    {
        Id = Id,
        Path = Path,
        Title = Path is null ? Title : null,
        Storage = Storage,
        Encoding = Format.Encoding,
        HasBom = Format.HasBom,
        EncodingAmbiguous = EncodingAmbiguous,
        LineEnding = Format.LineEnding,
        Language = LanguageOverride,
        Saved = Saved is { } s ? FileStampRecord.From(s) : null,
        Dirty = IsDirty,
        Archived = Archived,
        Drive = Drive?.Clone(),
        Recovery = IsDirty && Mode == RecoveryMode.Incremental
            ? new RecoveryRef { Generation = RecoveryGeneration, LogLength = RecoveryLogLength }
            : null,
    };

    public static DocumentBuffer FromRecord(DocumentRecord r)
    {
        var d = new DocumentBuffer
        {
            Id = r.Id,
            Path = r.Path,
            Title = r.Title,
            Storage = r.Storage,
            Format = new TextFormat(r.Encoding, r.HasBom, r.LineEnding),
            EncodingAmbiguous = r.EncodingAmbiguous,
            Saved = r.Saved?.ToStamp(),
            Archived = r.Archived,
            LanguageOverride = r.Language,
            Drive = r.Storage == "drive" ? r.Drive : null,
        };
        if (d.Drive is { } link) d.DriveSync = DriveSyncTracker.Restore(link, r.Dirty);
        if (r.Dirty && r.Recovery is { } rec)
        {
            d.RecoveredUnsaved = true;
            d.Mode = RecoveryMode.Incremental;
            d.RecoveryGeneration = rec.Generation;
            d.RecoveryLogLength = rec.LogLength;
            d.LastGeneration = rec.Generation;
        }
        return d;
    }
}
