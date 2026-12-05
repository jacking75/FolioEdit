using System.Diagnostics;
using System.Net.NetworkInformation;
using FolioEdit.Core.Drive;
using FolioEdit.Core.Session;
using FolioEdit.Core.Settings;
using FolioEdit.Documents;
using FolioEdit.Drive;
using FolioEdit.UI;

namespace FolioEdit;

/// <summary>
/// Google Drive commands. Nothing here runs at startup: the Drive service (HTTP, tokens) is created
/// by the first Drive command, and lists are fetched only by the open/save dialogs.
/// </summary>
internal sealed partial class MainForm
{
    private DriveService? _drive;
    private bool _driveBusy;

    /// <summary>Creates the Drive service on first use; explains the setup when the client settings are missing.</summary>
    private DriveService? EnsureDrive()
    {
        if (_drive is not null) return _drive;
        _drive = DriveService.TryCreate(_paths, out string? problem);
        if (_drive is null)
        {
            MessageBox.Show(this, problem ?? DriveClientSource.NotIncludedMessage, "Google Drive", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }
        NetworkChange.NetworkAvailabilityChanged += (_, e) =>
        {
            if (e.IsAvailable && !IsDisposed) BeginInvoke(RetryPendingDriveUploads);
        };
        return _drive;
    }

    private void ShowDriveMenu(Point screen)
    {
        var menu = NewMenu();
        var doc = ActiveTab?.Doc;
        bool editable = ActiveTab is { Mode: Core.Session.TabMode.Edit } && doc is { IsHtml: false };
        menu.Items.Add(Item("Google Drive에서 열기…", () => _ = OpenFromDriveAsync()));
        menu.Items.Add(Item("Drive에 저장", () => { if (doc is not null) _ = SaveDriveAsync(doc, interactive: true); }, doc?.IsDrive == true && editable, "Ctrl+S"));
        menu.Items.Add(Item("폴더를 지정해 사본 저장…", () => { if (doc is not null) _ = SaveCopyToDriveAsync(doc); }, editable));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Google 계정 로그인…", () => _ = SignInAsync()));
        if (_drive is { Accounts.Count: > 0 } d)
        {
            var signOut = new ToolStripMenuItem("로그아웃");
            foreach (string a in d.Accounts.ToArray())
                signOut.DropDownItems.Add(Item(a, () => { d.SignOut(a); _status.ShowNotice($"{a} 계정에서 로그아웃했습니다."); }));
            menu.Items.Add(signOut);
        }
        menu.Show(screen);
    }

    private async Task SignInAsync()
    {
        if (EnsureDrive() is not { } drive) return;
        _status.ShowNotice("브라우저에서 Google 로그인을 마치세요…");
        try
        {
            string account = await drive.SignInAsync(null, CancellationToken.None);
            _status.ShowNotice($"{account} 계정으로 로그인했습니다.");
            RetryPendingDriveUploads();
        }
        catch (Exception ex) when (ex is DriveAuthException or HttpRequestException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            _status.ShowNotice("로그인하지 못했습니다: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ open

    private async Task OpenFromDriveAsync()
    {
        if (EnsureDrive() is not { } drive) return;
        RetryPendingDriveUploads();
        string? account = ActiveTab?.Doc.Drive?.Account ?? drive.Accounts.FirstOrDefault();
        using var dlg = new DrivePickerDialog(drive, DrivePickerMode.Open, account, null, null, null);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SelectedFile is not { } file || dlg.Account is not { } acc) return;
        await OpenDriveFileAsync(acc, file.Id, dlg.FolderPath);
    }

    private async Task OpenDriveFileAsync(string account, string fileId, string? folderPath)
    {
        foreach (var d in _docs.Documents)
        {
            if (d.Drive is { } l && l.FileId == fileId && string.Equals(l.Account, account, StringComparison.OrdinalIgnoreCase))
            {
                ShowDocument(d); // the same buffer: unsaved text is kept
                return;
            }
        }
        if (EnsureDrive() is not { } drive) return;
        _status.ShowNotice("Google Drive에서 불러오는 중…");
        DriveOpenResult result;
        try
        {
            result = await drive.For(account).OpenAsync(fileId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is DriveAuthException or DriveApiException or HttpRequestException or InvalidOperationException or IOException)
        {
            _status.ShowNotice("Drive 파일을 열 수 없습니다: " + (DriveDocuments.IsOffline(ex) ? "연결할 수 없고 저장된 사본도 없습니다." : ex.Message));
            return;
        }
        var link = result.Link;
        link.FolderPath ??= folderPath;
        try
        {
            if (result.IsExportCopy || link.CachePath is null) link.CachePath = drive.StoreExport(result.Content, link.Name);
            var doc = _docs.OpenDrive(link, result.IsExportCopy);
            if (result.IsExportCopy) doc.PendingNotice = "Google 문서를 Markdown 사본으로 열었습니다. 저장하면 새 .md 파일이 만들어지고 원본은 그대로 유지됩니다.";
            else if (result.Message is not null) doc.PendingNotice = result.Message;
            if (link.FileId is { } id) _settings.AddDriveRecent(new DriveRecentEntry { Account = account, FileId = id, Name = link.Name, FolderPath = link.FolderPath });
            PlaceDocument(doc);
            RefreshExplorer();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            _status.ShowNotice("Drive 파일을 열 수 없습니다: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ save

    /// <summary>Ctrl+S for a Drive document: update the same file id, or pick a folder for a new file.</summary>
    private async Task SaveDriveAsync(DocumentBuffer doc, bool interactive, bool targetChosen = false)
    {
        if (doc.Drive is not { } link || doc.DriveSync is not { } sync) return;
        if (link.FileId is null && !targetChosen && (interactive || link.FolderId is null))
        {
            if (!interactive) return;
            if (!PickDriveTarget(link, link.Name, out _)) return;
        }
        if (_driveBusy) { _status.ShowNotice("다른 Drive 업로드가 진행 중입니다."); return; }
        if (EnsureDrive() is not { } drive) return;
        _driveBusy = true;
        try
        {
            while (true)
            {
                byte[] content = _docs.EncodeForUpload(doc);
                sync.OnUploadStarted();
                link.PendingUpload = true;          // recorded so a crash or exit keeps the request
                _recovery.MarkDocumentChanged(doc);
                RefreshChrome();
                var result = await drive.For(link.Account).SaveAsync(link, content, CancellationToken.None);
                switch (result.Outcome)
                {
                    case DriveSaveOutcome.Saved:
                        link.PendingUpload = false;
                        if (sync.OnUploadSucceeded()) _docs.MarkDriveSaved(doc);
                        else _status.ShowNotice("업로드하는 동안 입력한 내용은 아직 저장되지 않았습니다.");
                        RememberDriveFolder(link);
                        if (link.FileId is { } id) _settings.AddDriveRecent(new DriveRecentEntry { Account = link.Account, FileId = id, Name = link.Name, FolderPath = link.FolderPath });
                        _status.ShowNotice($"Google Drive에 저장했습니다: {link.FolderPath}/{link.Name}");
                        break;
                    case DriveSaveOutcome.Offline:
                    case DriveSaveOutcome.AuthRequired:
                        sync.OnDeferred();
                        _status.ShowNotice((result.Message ?? "") + " 초안과 업로드 요청을 보관했다가 연결·로그인이 돌아오면 원격 변경부터 확인합니다.");
                        break;
                    case DriveSaveOutcome.Conflict:
                        sync.OnConflict();
                        link.PendingUpload = false;
                        link.Conflict = true;
                        _recovery.MarkDocumentChanged(doc);
                        RefreshChrome();
                        if (interactive) await ResolveConflictAsync(doc, result);
                        break;
                    case DriveSaveOutcome.FolderUnavailable:
                    case DriveSaveOutcome.NameConflict:
                        sync.OnFailed();
                        link.PendingUpload = false;
                        if (!interactive) break;
                        MessageBox.Show(this, result.Message, "Google Drive", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        if (link.FileId is null && PickDriveTarget(link, link.Name, out _)) continue;
                        break;
                    default:
                        sync.OnFailed();
                        link.PendingUpload = false;
                        _status.ShowNotice("Drive에 저장하지 못했습니다: " + result.Message);
                        break;
                }
                break;
            }
        }
        finally
        {
            _driveBusy = false;
            _recovery.MarkDocumentChanged(doc);
            RefreshAll();
        }
    }

    /// <summary>Remote changed since the base version: keep both versions, never overwrite.</summary>
    private async Task ResolveConflictAsync(DocumentBuffer doc, DriveSaveResult result)
    {
        var link = doc.Drive!;
        var mine = new TaskDialogButton("내 사본 저장");
        var remote = new TaskDialogButton("원격 버전 열기");
        var later = new TaskDialogButton("나중에");
        string remoteInfo = result.Remote is { } r ? $"원격: 버전 {r.Version} · {r.ModifiedTime?.ToLocalTime():yyyy-MM-dd HH:mm} 수정\n내 기준 버전: {link.BaseVersion}" : "";
        var page = new TaskDialogPage
        {
            Caption = "Google Drive 충돌",
            Heading = result.Message ?? "원격 파일이 바뀌었습니다.",
            Text = remoteInfo + "\n\n원격 파일은 덮어쓰지 않습니다. 내 내용을 같은 폴더에 새 파일로 저장하거나, 원격 버전을 새 탭에서 열어 비교하세요.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { mine, remote, later },
        };
        var choice = TaskDialog.ShowDialog(this, page);
        if (choice == mine)
        {
            string remoteId = link.FileId ?? "";
            // Detach from the remote file and save as a new file (same folder by default).
            link.FileId = null;
            link.BaseVersion = 0;
            link.UploadId = Guid.NewGuid().ToString("N");
            link.Conflict = false;
            link.Name = CopyName(link.Name);
            if (!PickDriveTarget(link, link.Name, out _))
            {
                link.Conflict = true;
                if (remoteId.Length > 0) link.FileId = remoteId;
                return;
            }
            _driveBusy = false;
            await SaveDriveAsync(doc, interactive: true, targetChosen: true);
        }
        else if (choice == remote && link.FileId is { } id)
        {
            // Keep my text as an unbound draft and open the remote file as its own document.
            link.FileId = null;
            link.BaseVersion = 0;
            link.UploadId = Guid.NewGuid().ToString("N");
            link.Conflict = false;
            link.Name = CopyName(link.Name);
            doc.Title = link.Name;
            doc.DriveSync!.OnEdited();
            _recovery.MarkDocumentChanged(doc);
            await OpenDriveFileAsync(link.Account, id, link.FolderPath);
        }
    }

    private static string CopyName(string name)
    {
        string ext = Path.GetExtension(name);
        string stem = Path.GetFileNameWithoutExtension(name);
        return $"{stem} (내 사본 {DateTime.Now:yyyyMMdd-HHmm}){ext}";
    }

    /// <summary>
    /// "폴더를 지정해 사본 저장": a new Drive file from the current text. A local or untitled source
    /// keeps its own save target and state; the new Drive document opens in a new tab.
    /// </summary>
    private async Task SaveCopyToDriveAsync(DocumentBuffer source)
    {
        if (source.IsDrive && source.Drive!.FileId is null)
        {
            await SaveDriveAsync(source, interactive: true);
            return;
        }
        if (EnsureDrive() is not { } drive) return;
        if (_driveBusy) { _status.ShowNotice("다른 Drive 업로드가 진행 중입니다."); return; }
        string name = source.TypeName is { } n ? Path.GetFileName(n) : source.DisplayName + ".txt";
        var link = new DriveLink { Account = source.Drive?.Account ?? "", Name = name, UploadId = Guid.NewGuid().ToString("N") };
        byte[] content = _docs.EncodeForUpload(source);
        _driveBusy = true;
        try
        {
            while (true)
            {
                if (!PickDriveTarget(link, link.Name, out _)) return;
                link.MimeType = DriveMime.ForName(link.Name);
                _status.SetState("업로드 중", true);
                var result = await drive.For(link.Account).SaveAsync(link, content, CancellationToken.None);
                if (result.Outcome is DriveSaveOutcome.NameConflict or DriveSaveOutcome.FolderUnavailable)
                {
                    MessageBox.Show(this, result.Message, "Google Drive", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    continue;
                }
                if (result.Outcome != DriveSaveOutcome.Saved)
                {
                    _status.ShowNotice("사본을 저장하지 못했습니다: " + result.Message + (result.Outcome is DriveSaveOutcome.Offline or DriveSaveOutcome.AuthRequired ? " (원본 문서는 그대로입니다)" : ""));
                    return;
                }
                RememberDriveFolder(link);
                var doc = _docs.OpenDrive(link, exportCopy: false);
                doc.Format = source.Format;
                _settings.AddDriveRecent(new DriveRecentEntry { Account = link.Account, FileId = link.FileId!, Name = link.Name, FolderPath = link.FolderPath });
                OpenInPane(FocusedPane, doc, null);
                _status.ShowNotice($"Google Drive에 사본을 저장했습니다: {link.FolderPath}/{link.Name}");
                return;
            }
        }
        finally
        {
            _driveBusy = false;
            RefreshAll();
        }
    }

    /// <summary>Shows the folder picker for <paramref name="link"/> (account, folder, name); false when cancelled.</summary>
    private bool PickDriveTarget(DriveLink link, string name, out string? folderPath)
    {
        folderPath = null;
        if (EnsureDrive() is not { } drive) return false;
        string? account = link.Account.Length > 0 ? link.Account : drive.Accounts.FirstOrDefault();
        string? folderId = link.FolderId, path = link.FolderPath;
        if (folderId is null && account is not null && _settings.DriveLastFolders.TryGetValue(account, out string? remembered))
        {
            int nl = remembered.IndexOf('\n');
            folderId = nl < 0 ? remembered : remembered[..nl];
            path = nl < 0 ? null : remembered[(nl + 1)..];
        }
        using var dlg = new DrivePickerDialog(drive, DrivePickerMode.Save, account, folderId, path, name);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Account is not { } acc) return false;
        if (!string.Equals(link.Account, acc, StringComparison.OrdinalIgnoreCase)) link.FileId = null;
        link.Account = acc;
        link.FolderId = dlg.FolderId;
        link.FolderPath = dlg.FolderPath;
        if (link.Name != dlg.FileName) link.UploadId = Guid.NewGuid().ToString("N");
        link.Name = dlg.FileName;
        link.MimeType = DriveMime.ForName(link.Name);
        folderPath = dlg.FolderPath;
        return true;
    }

    private void RememberDriveFolder(DriveLink link)
    {
        if (link.FolderId is { } f && link.Account.Length > 0)
            _settings.DriveLastFolders[link.Account] = f + "\n" + (link.FolderPath ?? "");
    }

    /// <summary>Retries uploads the user asked for while offline or signed out (each checks the remote version first).</summary>
    private async void RetryPendingDriveUploads()
    {
        if (_drive is null || _driveBusy) return;
        foreach (var doc in _docs.Documents.ToArray())
        {
            if (doc.Drive is not { PendingUpload: true } link || link.Account.Length == 0) continue;
            if (!_drive.Accounts.Contains(link.Account, StringComparer.OrdinalIgnoreCase)) continue;
            await SaveDriveAsync(doc, interactive: false);
        }
    }

    // ------------------------------------------------------------------ explorer

    private void AddDriveRows(List<ExplorerPanel.Row> rows, DocumentBuffer? activeDoc)
    {
        rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Section, Text = "Google Drive", Glyph = Glyphs.Cloud });
        var entries = new List<(string Folder, string Name, object Tag, bool Active, bool Dirty)>();
        var openIds = new HashSet<string>();
        foreach (var d in _docs.Documents)
        {
            if (d.Drive is not { } l) continue;
            if (l.FileId is { } id) openIds.Add(id);
            entries.Add((l.FolderPath ?? "폴더 미지정", d.DisplayName, d, d == activeDoc, d.IsDirty));
        }
        foreach (var e in _settings.DriveRecent)
            if (!openIds.Contains(e.FileId)) entries.Add((e.FolderPath ?? "내 드라이브", e.Name, e, false, false));
        if (entries.Count == 0)
        {
            rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Placeholder, Text = "Drive 문서 열기: 열기 → Google Drive", Tip = "툴바의 Google Drive 버튼으로 열거나 저장하세요." });
            return;
        }
        foreach (var group in entries.GroupBy(e => e.Folder).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Folder, Text = group.Key, Glyph = Glyphs.Cloud, Tip = group.Key });
            foreach (var e in group)
            {
                rows.Add(new ExplorerPanel.Row
                {
                    Kind = ExplorerPanel.RowKind.Item,
                    Text = e.Name,
                    Path = e.Name,
                    Tag = e.Tag,
                    Active = e.Active,
                    Dirty = e.Dirty,
                    Indent = 1,
                    Tip = $"Google Drive · {group.Key}/{e.Name}",
                });
            }
        }
    }
}
