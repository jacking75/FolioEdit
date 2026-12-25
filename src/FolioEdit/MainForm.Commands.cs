using FolioEdit.Core.IO;
using FolioEdit.Core.Session;
using FolioEdit.Core.Settings;
using FolioEdit.Core.Text;
using FolioEdit.Documents;
using FolioEdit.Editor;
using FolioEdit.UI;
using FolioEdit.Views;
using FolioEdit.Workspaces;
using static FolioEdit.Editor.Sci;

namespace FolioEdit;

internal sealed partial class MainForm
{
    private const string FileFilter = "모든 파일 (*.*)|*.*|텍스트 (*.txt;*.log;*.csv;*.ini)|*.txt;*.log;*.csv;*.ini|Markdown (*.md;*.markdown;*.mdown;*.mkd)|*.md;*.markdown;*.mdown;*.mkd|HTML (*.html;*.htm)|*.html;*.htm";

    private AppToolBar BuildToolbar()
    {
        var tb = new AppToolBar();
        tb.Add("문서 탐색기", Glyphs.Menu, _ => ToggleExplorer(), showText: false, tip: "문서 탐색기 열기/닫기");
        tb.AddSeparator();
        tb.Add("새 문서", Glyphs.NewDoc, _ => NewDocument(), tip: "새 문서 (Ctrl+N)");
        tb.Add("열기", Glyphs.Open, it => ShowOpenMenu(tb.MenuPoint(it)), tip: "문서 열기 (Ctrl+O)");
        _saveItem = tb.Add("저장", Glyphs.Save, _ => SaveActive(), tip: "저장 (Ctrl+S)");
        _saveItem.DropDown = it => ShowSaveMenu(tb.MenuPoint(it));
        tb.Add("Google Drive", Glyphs.Cloud, it => ShowDriveMenu(tb.MenuPoint(it)), tip: "Google Drive에서 열기 · 저장 · 사본 저장");
        tb.AddSeparator();
        tb.Add("분할", Glyphs.Split, it => ShowSplitMenu(tb.MenuPoint(it)), tip: "활성 분할 나누기");
        var preview = tb.Add("미리보기", Glyphs.Preview, _ => OpenPreview(), tip: "Markdown·HTML 원문과 미리보기 나란히 (▾ 보기 방식)");
        preview.DropDown = it => ShowPreviewMenu(tb.MenuPoint(it));
        tb.AddSpring();
        tb.Add("찾기", Glyphs.Search, _ => ShowFind(FindBarMode.Find), showText: false, tip: "찾기 (Ctrl+F) · 바꾸기 (Ctrl+H) · 줄 이동 (Ctrl+G)");
        tb.Add("설정", Glyphs.Settings, _ => ShowSettings(), tip: "편집기 설정");
        return tb;
    }

    // ------------------------------------------------------------------ open

    private void NewDocument()
    {
        var doc = _docs.CreateUntitled(NextUntitledName());
        OpenInPane(FocusedPane, doc, TabMode.Edit);
    }

    private void ShowOpenDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "문서 열기",
            Filter = FileFilter,
            Multiselect = true,
            RestoreDirectory = true,
        };
        if (ActiveTab?.Doc.Path is { } p) dlg.InitialDirectory = Path.GetDirectoryName(p);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        foreach (string f in dlg.FileNames) OpenPath(f);
    }

    private void OpenPath(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _status.ShowNotice("잘못된 경로입니다: " + path);
            return;
        }
        if (_docs.FindByPath(full) is { } existing)
        {
            ShowDocument(existing);
            return;
        }
        if (!File.Exists(full))
        {
            _settings.RemoveRecent(full);
            RefreshExplorer();
            MessageBox.Show(this, $"파일을 찾을 수 없습니다.\n{full}", "FolioEdit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (LargeFilePolicy.BeforeLoad(new FileInfo(full).Length) == LoadProfile.Large)
        {
            OpenLarge(full);
            return;
        }

        DocumentBuffer doc;
        try
        {
            doc = _docs.OpenFile(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            MessageBox.Show(this, $"파일을 열 수 없습니다.\n{full}\n\n{ex.Message}", "FolioEdit", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        _settings.AddRecent(full);
        PlaceDocument(doc);
        if (doc.PendingNotice is { } notice && ActiveTab?.Doc != doc) _status.ShowNotice(notice);
    }

    /// <summary>Shows a newly opened document, replacing an untouched empty "제목 없음" tab like most editors do.</summary>
    private void PlaceDocument(DocumentBuffer doc)
    {
        var pane = FocusedPane;
        if (pane.Active is { } current && current.Doc.Path is null && !current.Doc.IsDrive && !current.Doc.IsDirty && current.Doc.IsLoaded
            && CountTabs(current.Doc) == 1 && DocumentLength(current.Doc) == 0)
        {
            var old = current.Doc;
            int index = pane.ActiveIndex;
            pane.Tabs[index] = new TabEntry(doc, doc.DefaultMode);
            _area.HostFor(pane)?.ShowActive();
            _docs.Close(old);
            _recovery.MarkSessionChanged();
            RefreshAll();
            _area.HostFor(pane)?.FocusContent();
            return;
        }
        OpenInPane(pane, doc, null);
    }

    private long DocumentLength(DocumentBuffer doc) => _docs.Length(doc);

    /// <summary>Shows an already open document: its tab in the current workspace, or a new tab in the focused pane.</summary>
    private void ShowDocument(DocumentBuffer doc)
    {
        foreach (var p in Ws.Panes())
        {
            int i = p.Tabs.FindIndex(t => t.Doc == doc);
            if (i < 0) continue;
            p.ActiveIndex = i;
            _area.HostFor(p)?.ShowActive();
            SetFocusedPane(p, focusContent: true);
            RefreshAll();
            return;
        }
        OpenInPane(FocusedPane, doc, null);
    }

    private void OpenInPane(Pane pane, DocumentBuffer doc, TabMode? mode)
    {
        var m = mode ?? doc.DefaultMode;
        int index = pane.Tabs.FindIndex(t => t.Doc == doc && t.Mode == m);
        if (index < 0)
        {
            index = pane.ActiveIndex + 1;
            pane.Tabs.Insert(Math.Clamp(index, 0, pane.Tabs.Count), new TabEntry(doc, m));
            index = Math.Clamp(index, 0, pane.Tabs.Count - 1);
        }
        doc.Archived = false;
        pane.ActiveIndex = index;
        _area.HostFor(pane)?.ShowActive();
        _recovery.MarkSessionChanged();
        SetFocusedPane(pane, focusContent: true);
        RefreshAll();
    }

    // ------------------------------------------------------------------ save

    private void SaveActive()
    {
        if (ActiveTab is not { } t) return;
        if (!t.CanSave) _status.ShowNotice("읽기 전용 보기입니다. 원문 탭에서 저장하세요.");
        else if (t.Doc.IsDrive) _ = SaveDriveAsync(t.Doc, interactive: true);
        else SaveLocal(t.Doc);
    }

    private void SaveActiveAs()
    {
        if (ActiveTab is { CanSave: true } t) SaveAs(t.Doc);
    }

    private bool SaveLocal(DocumentBuffer doc)
        => doc.Path is null ? SaveAs(doc) : SaveTo(doc, doc.Path, doc.Format);

    private bool SaveAs(DocumentBuffer doc)
    {
        using var dlg = new SaveFileDialog
        {
            Title = "다른 이름으로 저장",
            Filter = FileFilter,
            FileName = doc.Path is null ? (doc.IsDrive ? doc.DisplayName : doc.DisplayName + ".txt") : Path.GetFileName(doc.Path),
            OverwritePrompt = false, // SaveTo confirms the exact version being replaced.
            AddExtension = false,
        };
        if (doc.Path is not null) dlg.InitialDirectory = Path.GetDirectoryName(doc.Path);
        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        string target = Path.GetFullPath(dlg.FileName);
        if (_docs.FindByPath(target) is { } other && other != doc)
        {
            MessageBox.Show(this, "같은 경로의 문서가 이미 열려 있습니다. 그 문서를 닫은 뒤 다시 시도하세요.", "FolioEdit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return SaveTo(doc, target, doc.Format);
    }

    private bool SaveTo(DocumentBuffer doc, string path, TextFormat format)
    {
        bool sameFile = string.Equals(doc.Path, path, StringComparison.OrdinalIgnoreCase);
        FileStamp? expected = sameFile ? doc.Saved : null;
        if (format.Encoding != TextEncodingKind.Utf8)
        {
            var report = _docs.CheckEncodable(doc, format.Encoding);
            if (!report.IsEmpty)
            {
                string sample = string.Join(" ", report.Samples.Take(5).Select(s => s.Text));
                var utf8 = new TaskDialogButton("UTF-8로 저장");
                var keep = new TaskDialogButton("그대로 저장 (? 로 바뀜)");
                var cancel = new TaskDialogButton("취소");
                var page = new TaskDialogPage
                {
                    Caption = "FolioEdit",
                    Heading = $"{report.Count}개의 글자를 {format.EncodingLabel}(으)로 저장할 수 없습니다.",
                    Text = $"예: {sample}\n그대로 저장하면 해당 글자는 '?'로 바뀝니다.",
                    Icon = TaskDialogIcon.Warning,
                    Buttons = { utf8, keep, cancel },
                };
                var r = TaskDialog.ShowDialog(this, page);
                if (r == utf8) format = new TextFormat(TextEncodingKind.Utf8, false, format.LineEnding);
                else if (r != keep) return false;
            }
        }
        while (true)
        {
            try
            {
                string? oldPath = doc.Path;
                _docs.Save(doc, path, format, expected);
                if (oldPath != doc.Path) RefreshPreviewPaths(doc);
                RefreshLanguageViews(doc);
                _settings.AddRecent(doc.Path!);
                _recovery.MarkDocumentChanged(doc);
                RefreshAll();
                _status.ShowNotice("저장했습니다: " + doc.DisplayName);
                return true;
            }
            catch (SaveConflictException conflict)
            {
                var saveAs = new TaskDialogButton("다른 이름으로 저장");
                var overwrite = new TaskDialogButton("덮어쓰기");
                var cancel = TaskDialogButton.Cancel;
                var page = new TaskDialogPage
                {
                    Caption = "FolioEdit",
                    Heading = expected is null ? "같은 이름의 파일이 있습니다." : "다른 창이나 프로그램에서 파일을 변경했습니다.",
                    Text = $"{path}\n\n덮어쓰면 디스크에 있는 내용이 현재 편집 내용으로 바뀝니다.",
                    Icon = TaskDialogIcon.Warning,
                    Buttons = { saveAs, overwrite, cancel },
                    DefaultButton = cancel,
                };
                var result = TaskDialog.ShowDialog(this, page);
                if (result == saveAs) return SaveAs(doc);
                if (result != overwrite) return false;
                expected = conflict.Current; // Prompt again if another save happened during the dialog.
            }
            catch (SaveException ex)
            {
                string reason = ex.Kind switch
                {
                    SaveErrorKind.DiskFull => "디스크 공간이 부족합니다.",
                    SaveErrorKind.AccessDenied => "파일에 쓸 권한이 없습니다. 읽기 전용 파일이거나 보호된 폴더일 수 있습니다.",
                    SaveErrorKind.Locked => "다른 프로그램이 파일을 사용 중입니다.",
                    SaveErrorKind.NotFound => "저장할 폴더를 찾을 수 없습니다.",
                    _ => "파일을 저장하지 못했습니다.",
                };
                var retry = new TaskDialogButton("다시 시도");
                var saveAs = new TaskDialogButton("다른 이름으로 저장");
                var cancel = new TaskDialogButton("취소");
                var page = new TaskDialogPage
                {
                    Caption = "FolioEdit",
                    Heading = reason,
                    Text = $"{path}\n원본 파일과 편집 중인 초안은 그대로 유지됩니다.\n\n{ex.Message}",
                    Icon = TaskDialogIcon.Error,
                    Buttons = { retry, saveAs, cancel },
                };
                var r = TaskDialog.ShowDialog(this, page);
                if (r == retry) continue;
                if (r == saveAs) return SaveAs(doc);
                return false;
            }
        }
    }

    private bool _savingAll;

    private async Task<bool> SaveAllDirtyAsync(bool forceSaveAs = false)
    {
        if (_savingAll) return false;
        _savingAll = true;
        try
        {
            // Archived drafts stay private unless emergency recovery explicitly asks for a copy.
            bool NeedsSave(DocumentBuffer d) => d.IsDirty && (forceSaveAs || !d.Archived);
            var dirty = _docs.Documents.Where(NeedsSave).OrderBy(d => d.IsDrive).ToArray();
            foreach (var d in dirty)
            {
                if (IsDisposed) return false;
                if (d.IsClosed || !NeedsSave(d)) continue;
                if (forceSaveAs)
                {
                    if (!SaveAs(d)) return false;
                }
                else if (d.IsDrive) await SaveDriveAsync(d, interactive: true);
                else if (!SaveLocal(d)) return false;
            }
            return !IsDisposed && !_docs.Documents.Any(NeedsSave);
        }
        finally { _savingAll = false; }
    }

    // FormClosing is synchronous. Cancel this attempt while uploads run and recheck on close.
    private bool SaveBeforeExit(bool forceSaveAs)
    {
        var pending = SaveAllDirtyAsync(forceSaveAs);
        if (pending.IsCompletedSuccessfully) return pending.Result;
        _ = CloseAfterSaveAsync(pending);
        return false;
    }

    private async Task CloseAfterSaveAsync(Task<bool> pending)
    {
        if (await pending && !IsDisposed) Close();
    }

    // ------------------------------------------------------------------ close

    private enum CloseChoice { Save, Archive, Discard, Cancel }

    private CloseChoice AskCloseDirty(DocumentBuffer doc)
    {
        var save = new TaskDialogButton("저장");
        var archive = new TaskDialogButton("초안으로 보관") { Enabled = _recovery.Enabled };
        var discard = new TaskDialogButton("변경 폐기");
        var cancel = new TaskDialogButton("취소");
        var page = new TaskDialogPage
        {
            Caption = "FolioEdit",
            Heading = $"'{doc.DisplayName}'의 변경 내용을 저장할까요?",
            Text = "초안으로 보관하면 문서 탐색기의 '초안'에서 다시 열 수 있습니다.",
            Icon = TaskDialogIcon.Warning,
            AllowCancel = true,
            Buttons = { save, archive, discard, cancel },
        };
        var r = TaskDialog.ShowDialog(this, page);
        if (r == save) return CloseChoice.Save;
        if (r == archive) return CloseChoice.Archive;
        if (r == discard) return CloseChoice.Discard;
        return CloseChoice.Cancel;
    }

    private async Task SaveAndCloseDriveTabAsync(Pane pane, TabEntry tab)
    {
        await SaveDriveAsync(tab.Doc, interactive: true);
        if (!IsDisposed && !tab.Doc.IsClosed && !tab.Doc.IsDirty && pane.Tabs.Contains(tab))
            CloseTab(pane, tab);
    }

    /// <summary>Returns false when cancelled or waiting on an asynchronous save.</summary>
    private bool CloseTab(Pane pane, TabEntry tab)
    {
        var doc = tab.Doc;
        bool last = CountTabs(doc) == 1;
        if (last && doc.IsDirty)
        {
            switch (AskCloseDirty(doc))
            {
                case CloseChoice.Save:
                    if (doc.IsDrive)
                    {
                        _ = SaveAndCloseDriveTabAsync(pane, tab);
                        return false;
                    }
                    if (!SaveLocal(doc)) return false;
                    break;
                case CloseChoice.Archive:
                    doc.Archived = true;
                    break;
                case CloseChoice.Discard:
                    break;
                default:
                    return false;
            }
        }
        RemoveTab(pane, tab);
        if (CountTabs(doc) == 0)
        {
            if (doc.Archived) ArchiveDocument(doc);
            else _docs.Close(doc);
        }
        _recovery.MarkSessionChanged();
        RefreshAll();
        return true;
    }

    /// <summary>Removes a tab; an emptied non-root pane is removed and its neighbour fills the space.</summary>
    private void RemoveTab(Pane pane, TabEntry tab)
    {
        int index = pane.Tabs.IndexOf(tab);
        if (index < 0) return;
        bool wasActive = index == pane.ActiveIndex;
        pane.Tabs.RemoveAt(index);
        var owner = _workspaces.Find(w => w.Contains(pane));
        if (pane.Tabs.Count == 0)
        {
            pane.ActiveIndex = -1;
            if (owner is not null && pane.Parent is not null)
            {
                _area.HostFor(pane)?.Unbind();
                owner.Remove(pane);
                if (owner == Ws) _area.Bind(Ws);
                return;
            }
        }
        else if (index < pane.ActiveIndex || (wasActive && pane.ActiveIndex >= pane.Tabs.Count))
        {
            pane.ActiveIndex = Math.Max(0, pane.ActiveIndex - (index < pane.ActiveIndex ? 1 : 0));
            pane.ActiveIndex = Math.Min(pane.ActiveIndex, pane.Tabs.Count - 1);
        }
        _area.HostFor(pane)?.ShowActive();
    }

    private void ArchiveDocument(DocumentBuffer doc)
    {
        if (!_recovery.Enabled) return;
        doc.Archived = true;
        _recovery.MarkDocumentChanged(doc);
        _recovery.Checkpoint();   // snapshot/deltas are copied synchronously
        _docs.Unload(doc);
        _status.ShowNotice($"'{doc.DisplayName}'을(를) 초안으로 보관했습니다.");
    }

    // ------------------------------------------------------------------ splits

    private void SplitFocused(SplitOrientation orientation)
    {
        var pane = FocusedPane;
        var added = new Pane();
        if (pane.Active is { } t)
        {
            added.Tabs.Add(new TabEntry(t.Doc, t.Mode) { View = t.View.Clone() });
            added.ActiveIndex = 0;
        }
        _area.HostFor(pane)?.SaveState();
        Ws.Split(pane, orientation, added);
        Ws.Focused = added;
        _area.Bind(Ws);
        _recovery.MarkSessionChanged();
        RefreshAll();
        _area.HostFor(added)?.FocusContent();
    }

    private void ClosePane(Pane pane)
    {
        if (pane.Parent is null)
        {
            _status.ShowNotice("마지막 분할입니다.");
            return;
        }
        while (pane.Tabs.Count > 0)
            if (!CloseTab(pane, pane.Tabs[^1])) return;
    }

    private Pane NextPaneOrSplit(Pane from)
    {
        var panes = Ws.Panes();
        if (panes.Count > 1) return panes[(panes.IndexOf(from) + 1) % panes.Count];
        var added = new Pane();
        Ws.Split(from, SplitOrientation.Horizontal, added);
        _area.Bind(Ws);
        return added;
    }

    private void MoveTabToNextPane(Pane pane, TabEntry tab)
    {
        _area.HostFor(pane)?.SaveState();
        var target = NextPaneOrSplit(pane);
        int existing = target.Tabs.FindIndex(t => t.Doc == tab.Doc && t.Mode == tab.Mode);
        if (existing >= 0) target.ActiveIndex = existing;
        else
        {
            target.Tabs.Add(tab);
            target.ActiveIndex = target.Tabs.Count - 1;
        }
        RemoveTab(pane, tab);
        _area.HostFor(target)?.ShowActive();
        _recovery.MarkSessionChanged();
        SetFocusedPane(target, focusContent: true);
        RefreshAll();
    }

    private void AddViewToNextPane(Pane pane, TabEntry tab)
    {
        _area.HostFor(pane)?.SaveState();
        var target = NextPaneOrSplit(pane);
        OpenInPane(target, tab.Doc, tab.Mode);
    }

    private void CycleTab(int delta)
    {
        var pane = FocusedPane;
        if (pane.Tabs.Count < 2) return;
        pane.ActiveIndex = ((pane.ActiveIndex + delta) % pane.Tabs.Count + pane.Tabs.Count) % pane.Tabs.Count;
        _area.HostFor(pane)?.ShowActive();
        _recovery.MarkViewChanged();
        RefreshAll();
        _area.HostFor(pane)?.FocusContent();
    }

    private void CyclePane(int delta)
    {
        var panes = Ws.Panes();
        if (panes.Count < 2) { _area.HostFor(FocusedPane)?.FocusContent(); return; }
        int i = panes.IndexOf(FocusedPane);
        SetFocusedPane(panes[((i + delta) % panes.Count + panes.Count) % panes.Count], focusContent: true);
    }

    private void OpenPreview()
    {
        if (ActiveTab is not { } tab) return;
        var doc = tab.Doc;
        if (doc.PreviewMode is not { } preview)
        {
            _status.ShowNotice("Markdown 또는 HTML 문서를 선택하세요.");
            return;
        }
        var mode = tab.Mode == TabMode.Edit ? preview : TabMode.Edit;
        foreach (var p in Ws.Panes())
        {
            if (p == FocusedPane) continue;
            int i = p.Tabs.FindIndex(t => t.Doc == doc && t.Mode == mode);
            if (i < 0) continue;
            p.ActiveIndex = i;
            _area.HostFor(p)?.ShowActive();
            SetFocusedPane(p, focusContent: true);
            RefreshAll();
            return;
        }
        var pane = FocusedPane;
        var added = new Pane();
        added.Tabs.Add(new TabEntry(doc, mode) { View = tab.AlternateView?.Clone() ?? new() });
        added.ActiveIndex = 0;
        Ws.Split(pane, SplitOrientation.Horizontal, added);
        _area.Bind(Ws);
        _recovery.MarkSessionChanged();
        SetFocusedPane(mode == TabMode.Edit ? added : pane, focusContent: true);
        RefreshAll();
    }

    private void ToggleExplorer()
    {
        _settings.ExplorerVisible = !_settings.ExplorerVisible;
        PerformLayout();
    }

    private void ShowSettings()
    {
        using var dlg = new SettingsDialog(_settings);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        dlg.ApplyTo(_settings);
        Theme.Current = Palette.For(_settings.Theme);
        foreach (var h in _area.Hosts) h.ApplySettings();
        _findBar?.ApplyTheme();
        foreach (Control c in Controls) c.Invalidate(true);
        RefreshAll();
        try { SettingsStore.Save(_paths.SettingsFile, _settings); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ workspaces

    private void SwitchWorkspace(int index)
    {
        if (index == _active || index < 0 || index >= _workspaces.Count) return;
        _area.SaveStates();
        _active = index;
        BindWorkspace();
        _recovery.MarkViewChanged();
        _area.HostFor(FocusedPane)?.FocusContent();
    }

    private void AddWorkspace()
    {
        using var dlg = new TextPromptDialog("새 작업 탭", "작업 탭 이름", "새 작업");
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Value.Length == 0) return;
        var pane = new Pane();
        if (ActiveTab is { } t)
        {
            pane.Tabs.Add(new TabEntry(t.Doc, t.Mode) { View = t.View.Clone() });
            pane.ActiveIndex = 0;
        }
        _area.SaveStates();
        _workspaces.Add(new Workspace(dlg.Value, pane));
        _active = _workspaces.Count - 1;
        BindWorkspace();
        _recovery.MarkSessionChanged();
    }

    private void RenameWorkspace(int index)
    {
        if (index < 0 || index >= _workspaces.Count) return;
        using var dlg = new TextPromptDialog("작업 탭 이름 변경", "작업 탭 이름", _workspaces[index].Name);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Value.Length == 0) return;
        _workspaces[index].Name = dlg.Value;
        _recovery.MarkSessionChanged();
        RefreshAll();
    }

    private bool CloseWorkspace(int index)
    {
        if (index < 0 || index >= _workspaces.Count) return false;
        if (_workspaces.Count == 1)
        {
            _status.ShowNotice("마지막 작업 탭은 닫을 수 없습니다.");
            return false;
        }
        if (index != _active) SwitchWorkspace(index);
        var ws = Ws;
        foreach (var pane in ws.Panes())
        {
            while (pane.Tabs.Count > 0)
            {
                if (!ws.Contains(pane)) break;
                if (!CloseTab(pane, pane.Tabs[^1])) return false;
            }
        }
        _area.SaveStates();
        _workspaces.Remove(ws);
        _active = Math.Clamp(index, 0, _workspaces.Count - 1);
        BindWorkspace();
        _recovery.MarkSessionChanged();
        return true;
    }

    // ------------------------------------------------------------------ menus

    private static ContextMenuStrip NewMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        menu.Closed += (_, _) => menu.BeginInvoke(menu.Dispose);
        return menu;
    }

    private static ToolStripMenuItem Item(string text, Action onClick, bool enabled = true, string? shortcut = null)
    {
        var item = new ToolStripMenuItem(text) { Enabled = enabled, ShortcutKeyDisplayString = shortcut };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void ShowOpenMenu(Point screen)
    {
        var menu = NewMenu();
        menu.Items.Add(Item("로컬 파일 열기…", ShowOpenDialog, shortcut: "Ctrl+O"));
        menu.Items.Add(Item("새 창", NewWindow, shortcut: "Ctrl+Shift+N"));
        var recent = new ToolStripMenuItem("최근 파일");
        foreach (string path in _settings.RecentFiles)
        {
            string p = path;
            recent.DropDownItems.Add(Item(p, () => OpenPath(p)));
        }
        if (recent.DropDownItems.Count > 0)
        {
            recent.DropDownItems.Add(new ToolStripSeparator());
            recent.DropDownItems.Add(Item("최근 목록 지우기", () => { _settings.RecentFiles.Clear(); RefreshExplorer(); }));
        }
        recent.Enabled = recent.DropDownItems.Count > 0;
        menu.Items.Add(recent);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Google Drive에서 열기…", () => _ = OpenFromDriveAsync()));
        menu.Show(screen);
    }

    private void ShowSaveMenu(Point screen)
    {
        var menu = NewMenu();
        bool canSave = ActiveTab?.CanSave == true;
        menu.Items.Add(Item("저장", SaveActive, canSave, "Ctrl+S"));
        menu.Items.Add(Item("다른 이름으로 저장…", SaveActiveAs, canSave, "Ctrl+Shift+S"));
        menu.Items.Add(Item("모두 저장", () => _ = SaveAllDirtyAsync(), !_savingAll, "Ctrl+Alt+S"));
        menu.Show(screen);
    }

    private void ShowSplitMenu(Point screen)
    {
        var menu = NewMenu();
        var pane = FocusedPane;
        bool multi = Ws.PaneCount > 1;
        menu.Items.Add(Item("좌우로 분할", () => SplitFocused(SplitOrientation.Horizontal)));
        menu.Items.Add(Item("상하로 분할", () => SplitFocused(SplitOrientation.Vertical)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("탭을 다음 분할로 이동", () => { if (pane.Active is { } t) MoveTabToNextPane(pane, t); }, pane.Active is not null));
        menu.Items.Add(Item("다음 분할에 같은 문서 보기 추가", () => { if (pane.Active is { } t) AddViewToNextPane(pane, t); }, pane.Active is not null));
        menu.Items.Add(Item("다음 분할로 포커스 이동", () => CyclePane(+1), multi, "F6"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("현재 분할 닫기", () => ClosePane(pane), multi));
        menu.Show(screen);
    }

    public void OnTabContext(PaneHost host, int index, Point screen)
    {
        if (host.Pane is not { } pane || index < 0 || index >= pane.Tabs.Count) return;
        var tab = pane.Tabs[index];
        var menu = NewMenu();
        menu.Items.Add(Item("닫기", () => CloseTab(pane, tab), true, "Ctrl+W"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("다음 분할로 이동", () => MoveTabToNextPane(pane, tab)));
        menu.Items.Add(Item("다음 분할에 같은 문서 보기 추가", () => AddViewToNextPane(pane, tab)));
        if (tab.Doc.Path is { } path)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("전체 경로 복사", () => Clipboard.SetText(path)));
        }
        menu.Show(screen);
    }

    public void OnAddClicked(PaneHost host, Point screen)
    {
        if (host.Pane is not { } pane) return;
        SetFocusedPane(pane, focusContent: false);
        var menu = NewMenu();
        menu.Items.Add(Item("새 문서", NewDocument, true, "Ctrl+N"));
        menu.Items.Add(Item("파일 열기…", ShowOpenDialog, true, "Ctrl+O"));
        bool sep = false;
        foreach (var d in _docs.Documents)
        {
            if (pane.Tabs.Exists(t => t.Doc == d)) continue;
            if (!sep) { menu.Items.Add(new ToolStripSeparator()); sep = true; }
            var doc = d;
            menu.Items.Add(Item((d.Archived ? "초안 · " : "") + d.DisplayName, () => OpenInPane(pane, doc, null)));
        }
        menu.Show(screen);
    }

    private void ShowWorkspaceMenu(int index, Point screen)
    {
        var menu = NewMenu();
        menu.Items.Add(Item("이름 변경…", () => RenameWorkspace(index)));
        menu.Items.Add(Item("작업 탭 닫기", () => CloseWorkspace(index), _workspaces.Count > 1));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("새 작업 탭…", AddWorkspace));
        menu.Show(screen);
    }

    private void OnExplorerItem(ExplorerPanel.Row row)
    {
        switch (row.Tag)
        {
            case DocumentBuffer doc:
                ShowDocument(doc);
                break;
            case string path:
                OpenPath(path);
                break;
            case Core.Settings.DriveRecentEntry entry:
                _ = OpenDriveFileAsync(entry.Account, entry.FileId, entry.FolderPath);
                break;
        }
    }

    private void OnExplorerContext(ExplorerPanel.Row row, Point screen)
    {
        var menu = NewMenu();
        switch (row.Tag)
        {
            case string path:
                menu.Items.Add(Item("열기", () => OpenPath(path)));
                menu.Items.Add(Item("목록에서 제거", () => { _settings.RemoveRecent(path); RefreshExplorer(); }));
                break;
            case DocumentBuffer doc:
                menu.Items.Add(Item("현재 분할에서 열기", () => OpenInPane(FocusedPane, doc, null)));
                if (doc.Path is { } p) menu.Items.Add(Item("전체 경로 복사", () => Clipboard.SetText(p)));
                break;
        }
        menu.Show(screen);
    }

    public void OnEditorContextMenu(TextDocumentView view, Point screen)
    {
        var ed = view.Editor;
        var doc = ed.AttachedDocument;
        bool writable = doc is { IsReadOnly: false };
        bool hasSel = ed.Call(SCI_GETSELECTIONEMPTY) == 0;
        var menu = NewMenu();
        menu.Items.Add(Item("실행 취소", () => ed.Call(SCI_UNDO), ed.Call(SCI_CANUNDO) != 0, "Ctrl+Z"));
        menu.Items.Add(Item("다시 실행", () => ed.Call(SCI_REDO), ed.Call(SCI_CANREDO) != 0, "Ctrl+Y"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("잘라내기", () => ed.Call(SCI_CUT), hasSel && writable, "Ctrl+X"));
        menu.Items.Add(Item("복사", () => ed.Call(SCI_COPY), hasSel, "Ctrl+C"));
        menu.Items.Add(Item("붙여넣기", () => ed.Call(SCI_PASTE), writable && ed.Call(SCI_CANPASTE) != 0, "Ctrl+V"));
        menu.Items.Add(Item("삭제", () => ed.Call(SCI_CLEAR), hasSel && writable, "Del"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("모두 선택", () => ed.Call(SCI_SELECTALL), true, "Ctrl+A"));
        menu.Items.Add(Item("찾기…", () => ShowFind(FindBarMode.Find), true, "Ctrl+F"));
        menu.Items.Add(Item("바꾸기…", () => ShowFind(FindBarMode.Replace), writable, "Ctrl+H"));
        menu.Items.Add(Item("줄로 이동…", () => ShowFind(FindBarMode.GoTo), true, "Ctrl+G"));
        menu.Items.Add(new ToolStripSeparator());

        var lines = new ToolStripMenuItem("줄") { Enabled = writable };
        lines.DropDownItems.Add(Item("줄 복제", () => ed.Call(SCI_LINEDUPLICATE), true, "Ctrl+D"));
        lines.DropDownItems.Add(Item("줄 삭제", () => ed.Call(SCI_LINEDELETE), true, "Ctrl+Shift+K"));
        lines.DropDownItems.Add(Item("위로 이동", () => ed.Call(SCI_MOVESELECTEDLINESUP), true, "Alt+↑"));
        lines.DropDownItems.Add(Item("아래로 이동", () => ed.Call(SCI_MOVESELECTEDLINESDOWN), true, "Alt+↓"));
        menu.Items.Add(lines);

        if (doc?.IsMarkdown == true)
        {
            var md = new ToolStripMenuItem("Markdown") { Enabled = writable };
            md.DropDownItems.Add(Item("굵게", () => MarkdownFormat(s => MarkdownEdits.ToggleWrap(s, "**")), true, "Ctrl+B"));
            md.DropDownItems.Add(Item("기울임", () => MarkdownFormat(s => MarkdownEdits.ToggleWrap(s, "*")), true, "Ctrl+I"));
            md.DropDownItems.Add(Item("링크", () => MarkdownFormat(MarkdownEdits.Link), true, "Ctrl+K"));
            md.DropDownItems.Add(Item("코드", () => MarkdownCode(), true, "Ctrl+E"));
            md.DropDownItems.Add(new ToolStripSeparator());
            md.DropDownItems.Add(Item("목록 들여쓰기", () => MarkdownListIndent(false), true, "Tab"));
            md.DropDownItems.Add(Item("목록 내어쓰기", () => MarkdownListIndent(true), true, "Shift+Tab"));
            menu.Items.Add(md);
        }

        var viewMenu = new ToolStripMenuItem("보기");
        viewMenu.DropDownItems.Add(Check("자동 줄바꿈", _settings.WordWrap, () => ToggleSetting(s => s.WordWrap = !s.WordWrap)));
        viewMenu.DropDownItems.Add(Check("공백 기호 표시", _settings.ShowWhitespace, () => ToggleSetting(s => s.ShowWhitespace = !s.ShowWhitespace)));
        viewMenu.DropDownItems.Add(Check("줄 끝 기호 표시", _settings.ShowLineEndings, () => ToggleSetting(s => s.ShowLineEndings = !s.ShowLineEndings)));
        viewMenu.DropDownItems.Add(Check("자동 들여쓰기", _settings.AutoIndent, () => ToggleSetting(s => s.AutoIndent = !s.AutoIndent)));
        viewMenu.DropDownItems.Add(Check("탭 문자로 들여쓰기", _settings.UseTabs, () => ToggleSetting(s => s.UseTabs = !s.UseTabs)));
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        viewMenu.DropDownItems.Add(Item("확대", () => Zoom(+1), true, "Ctrl+="));
        viewMenu.DropDownItems.Add(Item("축소", () => Zoom(-1), true, "Ctrl+-"));
        viewMenu.DropDownItems.Add(Item("원래 크기", () => Zoom(0), true, "Ctrl+0"));
        menu.Items.Add(viewMenu);
        menu.Show(screen);
    }

    private static ToolStripMenuItem Check(string text, bool on, Action onClick)
    {
        var item = Item(text, onClick);
        item.Checked = on;
        return item;
    }
}
