using FolioEdit.Core.IO;
using FolioEdit.Core.Drive;
using FolioEdit.Core.Session;
using FolioEdit.Core.Languages;
using FolioEdit.Core.Recovery;
using FolioEdit.Core.Settings;
using FolioEdit.Core.Text;
using FolioEdit.Editor;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Documents;

/// <summary>
/// Owns documents and their native buffers. A hidden utility Scintilla window is used to create
/// documents (ILoader) and to read, search and bulk-edit text without disturbing visible views.
/// </summary>
internal sealed class DocumentManager
{
    private readonly ScintillaView _util;
    private readonly nint _emptyDoc;
    private readonly List<DocumentBuffer> _docs = [];

    public AppSettings Settings { get; }
    public RecoveryStore? Store { get; }
    public IReadOnlyList<DocumentBuffer> Documents => _docs;

    /// <summary>Raised when a document's dirty flag, name or format changes.</summary>
    public event Action<DocumentBuffer>? DocumentStateChanged;

    /// <summary>Raised after a document got a new native buffer while views were showing it (reload).</summary>
    public event Action<DocumentBuffer>? DocumentReloaded;

    /// <summary>Raised when a document was loaded, unloaded, closed or got a new path (file watching).</summary>
    public event Action<DocumentBuffer>? WatchStateChanged;

    /// <summary>Called before reading recovery data so queued background writes finish first.</summary>
    public Action? BeforeRecoveryRead { get; set; }

    public DocumentManager(Control owner, AppSettings settings, RecoveryStore? store)
    {
        Settings = settings;
        Store = store;
        _util = new ScintillaView { Visible = false, UseDirectWrite = false, Bounds = new Rectangle(0, 0, 1, 1) };
        owner.Controls.Add(_util);
        _emptyDoc = _util.Call(SCI_CREATEDOCUMENT, 0, SC_DOCUMENTOPTION_DEFAULT);
        _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc);
        _util.Call(SCI_SETREADONLY, 1);
    }

    public nint EmptyDocument => _emptyDoc;

    public IDocumentStore StoreFor(DocumentBuffer doc) => doc.IsDrive ? DriveCacheStore.Instance : LocalDocumentStore.Instance;

    public DocumentBuffer? FindByPath(string path)
    {
        foreach (var d in _docs)
            if (d.Path is not null && string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)) return d;
        return null;
    }

    public DocumentBuffer? FindById(string id)
    {
        foreach (var d in _docs) if (d.Id == id) return d;
        return null;
    }

    public void Add(DocumentBuffer doc)
    {
        doc.IsClosed = false;
        _docs.Add(doc);
        WatchStateChanged?.Invoke(doc);
    }

    public DocumentBuffer CreateUntitled(string title)
    {
        var doc = new DocumentBuffer { Id = NewId(), Title = title };
        _docs.Add(doc);
        return doc;
    }

    /// <summary>Creates a document for <paramref name="path"/> and loads it now (errors surface to the caller).</summary>
    public DocumentBuffer OpenFile(string path)
    {
        var doc = new DocumentBuffer { Id = NewId(), Path = Path.GetFullPath(path) };
        LoadFromSource(doc, null);
        _docs.Add(doc);
        return doc;
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Creates a Drive document whose text is read from <see cref="DriveLink.CachePath"/>.</summary>
    public DocumentBuffer OpenDrive(DriveLink link, bool exportCopy)
    {
        var doc = new DocumentBuffer
        {
            Id = NewId(),
            Storage = "drive",
            Title = link.Name,
            Drive = link,
            DriveSync = new DriveSyncTracker(),
        };
        LoadFromSource(doc, null);
        if (exportCopy)
        {
            // Not on Drive yet: keep it dirty so it is recovered and saved as a new file.
            doc.RecoveredUnsaved = true;
            doc.DriveSync.OnEdited();
        }
        Add(doc);
        return doc;
    }

    /// <summary>An upload of the text as it was at the save point candidate finished: mark it saved.</summary>
    public void MarkDriveSaved(DocumentBuffer doc)
    {
        if (doc.IsLoaded)
        {
            _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
            _util.Call(SCI_SETSAVEPOINT);
            _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc);
        }
        doc.Title = doc.Drive?.Name ?? doc.Title;
        doc.SciModified = false;
        doc.RecoveredUnsaved = false;
        doc.FormatChanged = false;
        doc.RecoveryDirty = true;
        DocumentStateChanged?.Invoke(doc);
    }

    /// <summary>Encodes the current text with the document's format (for uploads).</summary>
    public byte[] EncodeForUpload(DocumentBuffer doc)
    {
        using var lease = Read(doc);
        using var ms = new MemoryStream(checked((int)Math.Min(int.MaxValue, lease.Content.Length + 16)));
        TextEncoder.Write(lease.Content, doc.Format, ms);
        return ms.ToArray();
    }

    /// <summary>Loads the native buffer if needed: recovery content first, else the source file.</summary>
    public void EnsureLoaded(DocumentBuffer doc)
    {
        if (doc.IsLoaded) return;
        if (doc.RecoveredUnsaved && Store is not null && TryLoadFromRecovery(doc)) return;
        if (doc.SourcePath is not { } source || (doc.Path is null && !File.Exists(source)))
        {
            doc.SciDoc = CreateEmpty();
            if (doc.IsDrive && !doc.RecoveredUnsaved)
                doc.PendingNotice = "Drive 문서의 로컬 사본이 없습니다. Google Drive에서 다시 여세요.";
            if (doc.RecoveredUnsaved)
            {
                doc.PendingNotice = "복구 기록을 읽지 못해 빈 문서로 열었습니다.";
                doc.RecoveredUnsaved = false;
                doc.Mode = RecoveryMode.None;
            }
            return;
        }
        bool wasRecovered = doc.RecoveredUnsaved;
        LoadFromSource(doc, doc.ForcedEncoding);
        if (wasRecovered)
        {
            doc.RecoveredUnsaved = false;
            doc.Mode = RecoveryMode.None;
            doc.PendingNotice = "복구 기록을 읽지 못해 디스크의 파일을 열었습니다.";
        }
    }

    private bool TryLoadFromRecovery(DocumentBuffer doc)
    {
        BeforeRecoveryRead?.Invoke();
        var recovered = Store!.ReadDocument(doc.Id, doc.RecoveryGeneration, doc.RecoveryLogLength);
        if (recovered is null) return false;
        long length = recovered.Content.Length;
        var profile = LargeFilePolicy.AfterLoad(LoadProfile.Normal, length, 0);
        using var sink = new SciLoaderSink(_util, length, noStyles: profile == LoadProfile.Large);
        for (int i = 0; i < recovered.Content.SegmentCount; i++) sink.Append(recovered.Content.GetSegment(i));
        doc.SciDoc = sink.Complete();
        doc.Profile = profile;
        doc.EditUnlocked = true; // a draft must stay editable whatever its size
        MarkLoaded(doc);
        doc.Mode = RecoveryMode.Incremental;
        doc.RecoveryGeneration = recovered.Generation;
        doc.RecoveryLogLength = recovered.ValidLogLength;
        doc.LastBaseLength = length;
        doc.LastGeneration = Math.Max(doc.LastGeneration, recovered.Generation);
        if (recovered.Damaged)
        {
            doc.PendingNotice = "복구 기록 일부가 손상되어 마지막 정상 기록까지 복원했습니다.";
            doc.Mode = RecoveryMode.NeedsBase;
            doc.RecoveryDirty = true;
        }
        if (doc.Path is not null && doc.Saved is { } saved && SourceChange.Check(doc.Path, saved) != SourceStatus.Unchanged)
        {
            doc.PendingNotice = "원본 파일이 마지막 저장 이후 바뀌었습니다. 복구된 초안은 저장하기 전까지 원본과 별도로 보관됩니다.";
        }
        WatchStateChanged?.Invoke(doc);
        return true;
    }

    private void LoadFromSource(DocumentBuffer doc, TextEncodingKind? forced)
    {
        long size = new FileInfo(doc.SourcePath!).Length;
        var initial = LargeFilePolicy.BeforeLoad(size);
        using var sink = new SciLoaderSink(_util, size + size / 2, noStyles: initial == LoadProfile.Large);
        var result = StoreFor(doc).Load(doc, sink, forced);
        var newDoc = sink.Complete();
        FinishLoad(doc, newDoc, result, initial);
    }

    /// <summary>Loads a file on a worker thread (large files). The document must not be loaded or shown yet.</summary>
    public async Task LoadInBackgroundAsync(DocumentBuffer doc, TextEncodingKind? forced, IProgress<long>? progress, CancellationToken ct)
    {
        long size = new FileInfo(doc.Path!).Length;
        var initial = LargeFilePolicy.BeforeLoad(size);
        doc.Loading = true;
        var sink = new SciLoaderSink(_util, size + size / 8, noStyles: initial == LoadProfile.Large) { Cancellation = ct, Progress = progress };
        try
        {
            var store = StoreFor(doc);
            var result = await Task.Run(() => store.Load(doc, sink, forced), ct);
            FinishLoad(doc, sink.Complete(), result, initial);
        }
        finally
        {
            sink.Dispose();
            doc.Loading = false;
        }
    }

    private void FinishLoad(DocumentBuffer doc, nint newDoc, TextReadResult result, LoadProfile initial)
    {
        if (doc.SciDoc != 0) Release(doc);
        doc.SciDoc = newDoc;
        doc.Profile = LargeFilePolicy.AfterLoad(initial, result.Utf8Length, result.MaxLineLength);
        doc.EditUnlocked = false;
        doc.AppliedLanguage = null;
        MarkLoaded(doc);
        doc.Format = result.Format;
        doc.EncodingAmbiguous = result.IsAmbiguous;
        doc.Saved = result.Stamp;
        doc.SciModified = false;
        doc.FormatChanged = false;
        doc.SourceMissing = false;
        if (doc.Profile == LoadProfile.Reduced)
            doc.PendingNotice = "매우 긴 줄이 있어 구문 강조와 자동 줄바꿈을 껐습니다.";
        WatchStateChanged?.Invoke(doc);
    }

    private nint CreateEmpty() => _util.Call(SCI_CREATEDOCUMENT, 0, SC_DOCUMENTOPTION_DEFAULT);

    /// <summary>
    /// Loader-built documents start without a usable save point (modifications would not be
    /// reported); establish one at the loaded state. Large documents stay read-only without undo.
    /// </summary>
    private void MarkLoaded(DocumentBuffer doc)
    {
        bool large = doc.IsReadOnly;
        _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        _util.Call(SCI_SETCODEPAGE, SC_CP_UTF8);
        _util.Call(SCI_SETUNDOCOLLECTION, large ? 0 : 1);
        _util.Call(SCI_EMPTYUNDOBUFFER);
        _util.Call(SCI_SETSAVEPOINT);
        _util.Call(SCI_SETREADONLY, large ? 1 : 0);
        _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc);
    }

    /// <summary>Switches a large read-only document to full editing (undo history on).</summary>
    public void UnlockEditing(DocumentBuffer doc)
    {
        if (!doc.IsLoaded || !doc.IsReadOnly) return;
        doc.EditUnlocked = true;
        _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        _util.Call(SCI_SETREADONLY, 0);
        _util.Call(SCI_SETUNDOCOLLECTION, 1);
        _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc);
        DocumentStateChanged?.Invoke(doc);
    }

    /// <summary>
    /// Reads the file again into a new native buffer and moves every view to it, keeping caret and
    /// scroll position. Unsaved changes are dropped.
    /// </summary>
    public void Reload(DocumentBuffer doc, TextEncodingKind? forced)
    {
        var views = doc.Views.ToArray();
        var states = new (long Anchor, long Caret, long FirstLine)[views.Length];
        for (int i = 0; i < views.Length; i++)
        {
            var v = views[i];
            states[i] = (v.Call(SCI_GETANCHOR), v.Call(SCI_GETCURRENTPOS), v.Call(SCI_DOCLINEFROMVISIBLE, v.Call(SCI_GETFIRSTVISIBLELINE)));
        }
        LoadFromSource(doc, forced);
        doc.ForcedEncoding = forced;
        doc.RecoveredUnsaved = false;
        doc.Pending.Clear();
        doc.RecoveryDirty = true;
        for (int i = 0; i < views.Length; i++)
        {
            var v = views[i];
            v.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
            ApplyDocumentSettings(v, doc);
            long len = v.Call(SCI_GETLENGTH);
            v.Call(SCI_SETSEL, (nint)Math.Min(states[i].Anchor, len), (nint)Math.Min(states[i].Caret, len));
            v.Call(SCI_SETFIRSTVISIBLELINE, v.Call(SCI_VISIBLEFROMDOCLINE, (nint)states[i].FirstLine));
        }
        UpdateRecorder(doc);
        if (views.Length > 0) ApplyLanguage(views[0], doc);
        DocumentReloaded?.Invoke(doc);
        ContentChanged?.Invoke(doc);
        DocumentStateChanged?.Invoke(doc);
    }

    // ------------------------------------------------------------------ views

    public void Attach(ScintillaView view, DocumentBuffer doc)
    {
        if (view.AttachedDocument == doc) return;
        EnsureLoaded(doc);
        Detach(view, clear: false);
        view.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        ApplyDocumentSettings(view, doc);
        view.AttachedDocument = doc;
        doc.Views.Add(view);
        UpdateRecorder(doc);
        ApplyLanguage(view, doc);
        bool modified = view.Call(SCI_GETMODIFY) != 0;
        if (modified != doc.SciModified)
        {
            doc.SciModified = modified;
            DocumentStateChanged?.Invoke(doc);
        }
    }

    public void Detach(ScintillaView view, bool clear)
    {
        if (view.AttachedDocument is { } d)
        {
            d.Views.Remove(view);
            view.Call(SCI_SETMODEVENTMASK, 0);
            view.AttachedDocument = null;
            UpdateRecorder(d);
        }
        if (clear && view.IsHandleCreated) view.Call(SCI_SETDOCPOINTER, 0, _emptyDoc);
    }

    /// <summary>Exactly one attached view reports modifications for the document.</summary>
    private static void UpdateRecorder(DocumentBuffer doc)
    {
        for (int i = 0; i < doc.Views.Count; i++)
            doc.Views[i].Call(SCI_SETMODEVENTMASK, i == 0 ? SC_MOD_INSERTTEXT | SC_MOD_DELETETEXT : 0);
    }

    /// <summary>The language highlighting should use (none for large or very-long-line documents).</summary>
    public static Language? EffectiveLanguage(DocumentBuffer doc)
        => doc.Profile == LoadProfile.Normal ? LanguageCatalog.Resolve(doc.LanguageOverride, doc.TypeName) : null;

    /// <summary>Sets the document's lexer through <paramref name="view"/> when it differs from the wanted one.</summary>
    public void ApplyLanguage(ScintillaView view, DocumentBuffer doc)
    {
        var language = EffectiveLanguage(doc);
        string want = language?.Id ?? "";
        if (doc.AppliedLanguage == want) return;
        if (doc.AppliedLanguage is null && language is null)
        {
            doc.AppliedLanguage = "";
            return;
        }
        Lexers.Apply(view, language);
        doc.AppliedLanguage = want;
    }

    public void ApplyDocumentSettings(ScintillaView view, DocumentBuffer doc)
    {
        view.Call(SCI_SETCODEPAGE, SC_CP_UTF8);
        view.Call(SCI_SETEOLMODE, EolMode(doc.Format.LineEnding));
        view.Call(SCI_SETTABWIDTH, Settings.TabWidth);
        view.Call(SCI_SETUSETABS, Settings.UseTabs ? 1 : 0);
        view.Call(SCI_SETINDENT, 0);
        view.Call(SCI_SETWRAPMODE, Settings.WordWrap && doc.Profile == LoadProfile.Normal ? SC_WRAP_WORD : SC_WRAP_NONE);
    }

    private static int EolMode(LineEnding e) => e switch
    {
        LineEnding.Lf => SC_EOL_LF,
        LineEnding.Cr => SC_EOL_CR,
        _ => SC_EOL_CRLF,
    };

    public void OnSavePoint(DocumentBuffer doc, bool modified)
    {
        if (doc.SciModified == modified) return;
        doc.SciModified = modified;
        doc.RecoveryDirty = true;
        DocumentStateChanged?.Invoke(doc);
    }

    public void NotifyChanged(DocumentBuffer doc) => DocumentStateChanged?.Invoke(doc);

    /// <summary>Text of a document changed (typing, replace, reload): previews re-render.</summary>
    public event Action<DocumentBuffer>? ContentChanged;
    public void NotifyContentChanged(DocumentBuffer doc) => ContentChanged?.Invoke(doc);

    // ------------------------------------------------------------------ format commands

    /// <summary>Converts all line endings (one undo step) and makes the document save with them.</summary>
    public void ConvertLineEndings(DocumentBuffer doc, LineEnding target)
    {
        EnsureLoaded(doc);
        int mode = EolMode(target);
        _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        _util.Call(SCI_SETEOLMODE, mode);
        _util.Call(SCI_CONVERTEOLS, mode);
        AfterDetachedEdit(doc);
        _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc);
        foreach (var v in doc.Views) v.Call(SCI_SETEOLMODE, mode);
        if (doc.Format.LineEnding != target)
        {
            doc.Format = doc.Format with { LineEnding = target };
            doc.FormatChanged = true;
        }
        doc.RecoveryDirty = true;
        DocumentStateChanged?.Invoke(doc);
    }

    public void ChangeEncoding(DocumentBuffer doc, TextEncodingKind encoding, bool bom)
    {
        var format = doc.Format with { Encoding = encoding, HasBom = bom };
        if (format == doc.Format) return;
        doc.Format = format;
        doc.EncodingAmbiguous = false;
        doc.FormatChanged = true;
        doc.RecoveryDirty = true;
        DocumentStateChanged?.Invoke(doc);
    }

    // ------------------------------------------------------------------ detached search / edit

    /// <summary>Runs <paramref name="action"/> with the document shown in the hidden utility view.</summary>
    public T WithDocument<T>(DocumentBuffer doc, Func<ScintillaView, T> action)
    {
        EnsureLoaded(doc);
        _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        try { return action(_util); }
        finally { _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc); }
    }

    /// <summary>Like <see cref="WithDocument"/> for edits; keeps dirty and recovery state right when no view is attached.</summary>
    public int EditDetached(DocumentBuffer doc, Func<ScintillaView, int> edit)
    {
        EnsureLoaded(doc);
        _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        try
        {
            int changes = edit(_util);
            if (changes > 0) AfterDetachedEdit(doc);
            return changes;
        }
        finally { _util.Call(SCI_SETDOCPOINTER, 0, _emptyDoc); }
    }

    /// <summary>
    /// Without a visible view nobody records deltas or save-point changes, so the next checkpoint
    /// writes a fresh base copy and the dirty flag is read directly.
    /// </summary>
    private void AfterDetachedEdit(DocumentBuffer doc)
    {
        if (doc.Views.Count > 0) return;
        doc.SciModified = _util.Call(SCI_GETMODIFY) != 0;
        if (doc.HasPending) doc.Pending.Clear();
        if (doc.Mode == RecoveryMode.Incremental) doc.Mode = RecoveryMode.NeedsBase;
        doc.RecoveryDirty = true;
        ContentChanged?.Invoke(doc);
        DocumentStateChanged?.Invoke(doc);
    }

    // ------------------------------------------------------------------ content access

    /// <summary>Temporarily attaches the document to the utility view for zero-copy reading.</summary>
    public ContentLease Read(DocumentBuffer doc)
    {
        EnsureLoaded(doc);
        _util.Call(SCI_SETDOCPOINTER, 0, doc.SciDoc);
        return new ContentLease(this, new SciContent(_util));
    }

    public readonly struct ContentLease(DocumentManager owner, SciContent content) : IDisposable
    {
        public SciContent Content => content;
        public void Dispose() => owner._util.Call(SCI_SETDOCPOINTER, 0, owner._emptyDoc);
    }

    /// <summary>Copies the text into unmanaged memory (released right after the background write; no GC heap growth).</summary>
    public NativeSnapshot Snapshot(DocumentBuffer doc)
    {
        using var lease = Read(doc);
        return NativeSnapshot.Copy(lease.Content);
    }

    public long Length(DocumentBuffer doc)
    {
        if (!doc.IsLoaded) return 0;
        using var lease = Read(doc);
        return lease.Content.Length;
    }

    public UnrepresentableReport CheckEncodable(DocumentBuffer doc, TextEncodingKind target)
    {
        if (target == TextEncodingKind.Utf8) return new UnrepresentableReport(0, []);
        using var lease = Read(doc);
        return TextEncoder.FindUnrepresentable(lease.Content, target);
    }

    /// <summary>Writes the document atomically. On success the save point moves; on failure nothing changes.</summary>
    /// <exception cref="SaveException"/>
    public void Save(DocumentBuffer doc, string path, TextFormat format, FileStamp? expected)
    {
        FileStamp stamp;
        using (var lease = Read(doc))
        {
            // Saving to a path always writes a local file (a Drive document saved locally becomes a local document).
            stamp = LocalDocumentStore.Instance.Save(path, expected, lease.Content, format);
            _util.Call(SCI_SETSAVEPOINT);
        }
        string full = Path.GetFullPath(path);
        bool renamed = !string.Equals(full, doc.Path, StringComparison.OrdinalIgnoreCase);
        doc.Path = full;
        doc.Title = null;
        if (doc.IsDrive)
        {
            doc.Drive = null;
            doc.DriveSync = null;
            doc.Storage = "local";
            renamed = true;
        }
        doc.Format = format;
        doc.Saved = stamp;
        doc.SciModified = false;
        doc.RecoveredUnsaved = false;
        doc.FormatChanged = false;
        doc.SourceMissing = false;
        doc.RecoveryDirty = true;
        if (renamed) WatchStateChanged?.Invoke(doc);
        DocumentStateChanged?.Invoke(doc);
    }

    /// <summary>Drops the native buffer but keeps the document (archived drafts already on disk).</summary>
    public void Unload(DocumentBuffer doc)
    {
        if (doc.Views.Count > 0 || !doc.IsLoaded) return;
        bool dirty = doc.IsDirty;
        Release(doc);
        doc.SciModified = false;
        doc.RecoveredUnsaved = dirty;
        doc.FormatChanged = false;
        doc.SourceMissing = false;
        doc.Pending.Clear();
        WatchStateChanged?.Invoke(doc);
    }

    public void Close(DocumentBuffer doc)
    {
        foreach (var v in doc.Views.ToArray()) Detach(v, clear: true);
        Release(doc);
        _docs.Remove(doc);
        doc.IsClosed = true;
        WatchStateChanged?.Invoke(doc);
    }

    private void Release(DocumentBuffer doc)
    {
        if (doc.SciDoc == 0) return;
        _util.Call(SCI_RELEASEDOCUMENT, 0, doc.SciDoc);
        doc.SciDoc = 0;
        doc.AppliedLanguage = null;
    }
}
