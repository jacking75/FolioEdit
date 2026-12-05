using System.Net;
using System.Text.Json;
using FolioEdit.Core.Session;

namespace FolioEdit.Core.Drive;

/// <summary>The six save states shown in the status bar for Drive documents.</summary>
public enum DriveSaveStatus
{
    Unsaved,
    LocalDraft,
    Pending,
    Uploading,
    Saved,
    Conflict,
}

/// <summary>
/// Save-state machine of one Drive document. Typing during an upload keeps the document unsaved
/// even when that upload succeeds (it carried the older text).
/// </summary>
public sealed class DriveSyncTracker
{
    public DriveSaveStatus Status { get; private set; } = DriveSaveStatus.Saved;
    public bool EditedDuringUpload { get; private set; }

    public static string Label(DriveSaveStatus s) => s switch
    {
        DriveSaveStatus.Unsaved => "미저장",
        DriveSaveStatus.LocalDraft => "로컬 초안 복구 가능",
        DriveSaveStatus.Pending => "Drive 전송 대기",
        DriveSaveStatus.Uploading => "업로드 중",
        DriveSaveStatus.Saved => "Drive 저장 완료",
        _ => "충돌",
    };

    public string Label() => Label(Status);

    /// <summary>State after a restart, from the recorded link and whether a draft was recovered.</summary>
    public static DriveSyncTracker Restore(DriveLink link, bool recoveredDraft)
    {
        var t = new DriveSyncTracker();
        t.Status = link.Conflict ? DriveSaveStatus.Conflict
            : link.PendingUpload ? DriveSaveStatus.Pending
            : recoveredDraft || link.FileId is null ? DriveSaveStatus.LocalDraft
            : DriveSaveStatus.Saved;
        return t;
    }

    public void OnEdited()
    {
        switch (Status)
        {
            case DriveSaveStatus.Uploading: EditedDuringUpload = true; break;
            case DriveSaveStatus.Saved:
            case DriveSaveStatus.LocalDraft: Status = DriveSaveStatus.Unsaved; break;
            // Pending stays pending (the queued upload sends the latest text); a conflict stays until resolved.
        }
    }

    /// <summary>Back at the remote version (reload, discard): nothing to save.</summary>
    public void OnClean()
    {
        EditedDuringUpload = false;
        Status = DriveSaveStatus.Saved;
    }

    public void OnUploadStarted()
    {
        EditedDuringUpload = false;
        Status = DriveSaveStatus.Uploading;
    }

    /// <summary>Upload succeeded; returns true when the document is now clean.</summary>
    public bool OnUploadSucceeded()
    {
        Status = EditedDuringUpload ? DriveSaveStatus.Unsaved : DriveSaveStatus.Saved;
        bool clean = !EditedDuringUpload;
        EditedDuringUpload = false;
        return clean;
    }

    /// <summary>Offline or sign-in expired: the request is kept and retried later.</summary>
    public void OnDeferred()
    {
        EditedDuringUpload = false;
        Status = DriveSaveStatus.Pending;
    }

    public void OnConflict()
    {
        EditedDuringUpload = false;
        Status = DriveSaveStatus.Conflict;
    }

    /// <summary>A failure that is neither offline nor a conflict: the text simply stays unsaved.</summary>
    public void OnFailed()
    {
        EditedDuringUpload = false;
        Status = DriveSaveStatus.Unsaved;
    }
}

public enum DriveSaveOutcome
{
    Saved,
    /// <summary>The remote file changed (or vanished / became read-only) since the base version: nothing was overwritten.</summary>
    Conflict,
    /// <summary>No connection: keep the draft and the pending request.</summary>
    Offline,
    /// <summary>Sign-in needed: keep the draft and the pending request.</summary>
    AuthRequired,
    /// <summary>The target folder is gone or not writable: ask for another location (never fall back to the root).</summary>
    FolderUnavailable,
    /// <summary>A file with that name already exists in the folder: ask for another name or folder.</summary>
    NameConflict,
    Failed,
}

public sealed record DriveSaveResult(DriveSaveOutcome Outcome, DriveFile? File = null, DriveFile? Remote = null, string? Message = null);

public sealed record DriveOpenResult(DriveLink Link, byte[] Content, bool FromCache, bool IsExportCopy, DateTimeOffset? LastChecked, string? Message = null);

/// <summary>
/// Open/save rules for Drive documents on top of <see cref="DriveClient"/>: conflict checks against
/// the base version, duplicate-safe creation, folder checks and an offline cache.
/// </summary>
public sealed class DriveDocuments(DriveClient client, DriveCache cache)
{
    public DriveClient Client => client;
    public DriveCache Cache => cache;

    // ------------------------------------------------------------------ open

    public async Task<DriveOpenResult> OpenAsync(string fileId, CancellationToken ct)
    {
        DriveFile meta;
        try
        {
            meta = await client.GetFileAsync(fileId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsOffline(ex) && cache.TryLoad(client.Account, fileId) is { } cached)
        {
            var link = new DriveLink
            {
                Account = client.Account, FileId = fileId, Name = cached.Entry.Name, MimeType = DriveMime.ForName(cached.Entry.Name),
                BaseVersion = cached.Entry.Version, LastChecked = cached.Entry.CheckedAt, CachePath = cached.Path,
            };
            return new DriveOpenResult(link, cached.Content, FromCache: true, IsExportCopy: false, cached.Entry.CheckedAt,
                $"오프라인: {cached.Entry.CheckedAt.ToLocalTime():yyyy-MM-dd HH:mm}에 확인한 사본을 열었습니다.");
        }
        if (meta.IsFolder) throw new InvalidOperationException("폴더는 열 수 없습니다.");
        string? folder = meta.Parents?.FirstOrDefault();
        var now = DateTimeOffset.UtcNow;
        if (meta.IsGoogleDocument)
        {
            byte[] md = await client.ExportAsync(fileId, DriveMime.Markdown, ct).ConfigureAwait(false);
            string name = Path.GetFileNameWithoutExtension(meta.Name) is { Length: > 0 } n ? n + ".md" : "문서.md";
            // An editable copy: no file id, so the first save creates a new .md file and the original stays untouched.
            var copy = new DriveLink
            {
                Account = client.Account, FolderId = folder, Name = name, MimeType = DriveMime.Markdown,
                ExportedFrom = fileId, LastChecked = now, UploadId = Guid.NewGuid().ToString("N"),
            };
            return new DriveOpenResult(copy, md, FromCache: false, IsExportCopy: true, now);
        }
        if (meta.IsGoogleApps) throw new InvalidOperationException("이 Google 파일 형식은 텍스트로 열 수 없습니다.");
        byte[] content = await client.DownloadAsync(fileId, ct).ConfigureAwait(false);
        string path = cache.Store(client.Account, meta, content, now);
        var result = new DriveLink
        {
            Account = client.Account, FileId = meta.Id, FolderId = folder, Name = meta.Name, MimeType = meta.MimeType,
            BaseVersion = meta.Version, LastChecked = now, CachePath = path,
        };
        return new DriveOpenResult(result, content, FromCache: false, IsExportCopy: false, now);
    }

    // ------------------------------------------------------------------ save

    /// <summary>
    /// Uploads <paramref name="content"/> for <paramref name="link"/>: updates the same file id when
    /// it has one (after checking that the remote is still at the base version), otherwise creates
    /// the file in <see cref="DriveLink.FolderId"/>. The link is updated on success only.
    /// </summary>
    public async Task<DriveSaveResult> SaveAsync(DriveLink link, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        try
        {
            return link.FileId is null
                ? await CreateAsync(link, content, ct).ConfigureAwait(false)
                : await UpdateAsync(link, content, ct).ConfigureAwait(false);
        }
        catch (DriveAuthException ex)
        {
            return new DriveSaveResult(DriveSaveOutcome.AuthRequired, Message: ex.Message);
        }
        catch (Exception ex) when (IsOffline(ex))
        {
            return new DriveSaveResult(DriveSaveOutcome.Offline, Message: "Drive에 연결할 수 없습니다.");
        }
        catch (DriveApiException ex)
        {
            return new DriveSaveResult(DriveSaveOutcome.Failed, Message: ex.Message);
        }
    }

    private async Task<DriveSaveResult> UpdateAsync(DriveLink link, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        var remote = await client.TryGetFileAsync(link.FileId!, ct).ConfigureAwait(false);
        // Drive v3 has no conditional (If-Match) content update: overwrite only when the remote is exactly
        // the base version and writable; anything else is a conflict and the caller keeps both versions.
        if (remote is null || remote.Trashed)
            return new DriveSaveResult(DriveSaveOutcome.Conflict, Remote: null, Message: "원격 파일이 삭제되었거나 더 이상 접근할 수 없습니다.");
        if (remote.Version != link.BaseVersion)
            return new DriveSaveResult(DriveSaveOutcome.Conflict, Remote: remote, Message: "다른 곳에서 원격 파일이 바뀌었습니다.");
        if (remote.Capabilities is { CanEdit: false })
            return new DriveSaveResult(DriveSaveOutcome.Conflict, Remote: remote, Message: "이 파일을 수정할 권한이 없습니다.");
        var updated = await client.UpdateContentAsync(link.FileId!, link.MimeType, content, ct).ConfigureAwait(false);
        Commit(link, updated, content);
        return new DriveSaveResult(DriveSaveOutcome.Saved, updated);
    }

    private async Task<DriveSaveResult> CreateAsync(DriveLink link, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        if (link.FolderId is not { } folderId) return new DriveSaveResult(DriveSaveOutcome.FolderUnavailable, Message: "저장할 폴더를 고르세요.");
        link.UploadId ??= Guid.NewGuid().ToString("N");

        // A previous attempt may have created the file and lost the response: look before sending again.
        if (await client.FindByUploadIdAsync(folderId, link.UploadId, ct).ConfigureAwait(false) is { } earlier)
        {
            Commit(link, earlier, content);
            return await UpdateAsync(link, content, ct).ConfigureAwait(false);
        }

        if (await CheckFolderAsync(folderId, ct).ConfigureAwait(false) is { } problem)
            return new DriveSaveResult(DriveSaveOutcome.FolderUnavailable, Message: problem);
        if ((await client.FindByNameAsync(folderId, link.Name, ct).ConfigureAwait(false)).Count > 0)
            return new DriveSaveResult(DriveSaveOutcome.NameConflict, Message: $"'{link.Name}' 파일이 이미 그 폴더에 있습니다.");

        DriveFile created;
        try
        {
            created = await client.CreateFileAsync(link.Name, folderId, link.MimeType, content, link.UploadId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsOffline(ex) || ex is DriveApiException { Status: >= HttpStatusCode.InternalServerError })
        {
            // The request may or may not have reached Drive. Check once; never send a second create blindly.
            DriveFile? found;
            try { found = await client.FindByUploadIdAsync(folderId, link.UploadId, ct).ConfigureAwait(false); }
            catch (Exception inner) when (IsOffline(inner)) { found = null; }
            if (found is null) throw;
            created = found;
        }
        Commit(link, created, content);
        return new DriveSaveResult(DriveSaveOutcome.Saved, created);
    }

    /// <summary>Null when files can be created in the folder, else the reason.</summary>
    public async Task<string?> CheckFolderAsync(string folderId, CancellationToken ct)
    {
        if (folderId == "root") return null;
        DriveFile? folder;
        try { folder = await client.TryGetFileAsync(folderId, ct).ConfigureAwait(false); }
        catch (DriveApiException ex) when (ex.IsForbidden) { folder = null; }
        if (folder is null || folder.Trashed) return "저장할 폴더가 삭제되었거나 접근할 수 없습니다. 다른 위치를 고르세요.";
        if (!folder.IsFolder) return "폴더가 아닙니다.";
        if (folder.Capabilities is { CanAddChildren: false }) return "이 폴더에 파일을 만들 권한이 없습니다. 다른 위치를 고르세요.";
        return null;
    }

    private void Commit(DriveLink link, DriveFile file, ReadOnlyMemory<byte> content)
    {
        link.FileId = file.Id;
        link.BaseVersion = file.Version;
        if (file.Parents?.FirstOrDefault() is { } parent) link.FolderId = parent;
        if (!string.IsNullOrEmpty(file.Name)) link.Name = file.Name;
        link.PendingUpload = false;
        link.Conflict = false;
        link.ExportedFrom = null;
        link.LastChecked = DateTimeOffset.UtcNow;
        try { link.CachePath = cache.Store(client.Account, file, content.ToArray(), link.LastChecked.Value); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Network-level failure (no HTTP status): treat as offline.</summary>
    public static bool IsOffline(Exception ex) => ex switch
    {
        HttpRequestException h => h.StatusCode is null,
        TaskCanceledException t => t.InnerException is TimeoutException,
        TimeoutException => true,
        _ => false,
    };
}

/// <summary>Last downloaded/uploaded content per Drive file, for offline opening and clean restarts.</summary>
public sealed class DriveCache(string root)
{
    public sealed record Cached(DriveCacheEntry Entry, byte[] Content, string Path);

    private string Folder(string account) => System.IO.Path.Combine(root, Safe(account));

    private static string Safe(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (!char.IsAsciiLetterOrDigit(chars[i]) && chars[i] is not ('.' or '-' or '_' or '@')) chars[i] = '_';
        return new string(chars);
    }

    public string Store(string account, DriveFile file, byte[] content, DateTimeOffset checkedAt)
    {
        string dir = Folder(account);
        Directory.CreateDirectory(dir);
        string path = System.IO.Path.Combine(dir, Safe(file.Id) + ".bin");
        IO.AtomicFileWriter.Write(path, s => s.Write(content));
        var entry = new DriveCacheEntry { FileId = file.Id, Name = file.Name, Version = file.Version, CheckedAt = checkedAt };
        IO.AtomicFileWriter.Write(path + ".json", s => JsonSerializer.Serialize(s, entry, DriveJsonContext.Default.DriveCacheEntry));
        return path;
    }

    public Cached? TryLoad(string account, string fileId)
    {
        string path = System.IO.Path.Combine(Folder(account), Safe(fileId) + ".bin");
        try
        {
            if (!File.Exists(path) || !File.Exists(path + ".json")) return null;
            var entry = JsonSerializer.Deserialize(File.ReadAllText(path + ".json"), DriveJsonContext.Default.DriveCacheEntry);
            return entry is null ? null : new Cached(entry, File.ReadAllBytes(path), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
