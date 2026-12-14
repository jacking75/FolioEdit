using FolioEdit.Core;
using FolioEdit.Core.Recovery;
using FolioEdit.Core.Session;
using FolioEdit.Core.Settings;
using FolioEdit.Core.Text;
using FolioEdit.Documents;
using FolioEdit.Editor;
using FolioEdit.Native;
using FolioEdit.UI;
using FolioEdit.Views;
using FolioEdit.Workspaces;
using static FolioEdit.Editor.Sci;

namespace FolioEdit;

internal sealed partial class MainForm : Form, IPaneOwner
{
    private readonly DataPaths _paths;
    private readonly string _instanceKey;
    private readonly string[] _startupArgs;
    private readonly AppSettings _settings;
    private readonly RecoveryStore? _store;
    private readonly string? _storeProblem;
    private readonly DocumentManager _docs;
    private readonly RecoveryCoordinator _recovery;
    private readonly List<Workspace> _workspaces = [];
    private int _active;
    private int _untitledCounter;

    private readonly AppToolBar _toolbar;
    private readonly WorkTabStrip _workTabs;
    private readonly ExplorerPanel _explorer;
    private readonly SplitArea _area;
    private readonly AppStatusBar _status;
    private AppToolBar.Item _saveItem = null!;
    private SingleInstance? _ipc;
    private bool _exitConfirmed;
    private long _lastLine = -1, _lastCol = -1;
    private readonly List<string> _startupNotices = [];
    private readonly CaretBlink _caret;
    private readonly FileWatchHub _watch;

    public MainForm(DataPaths paths, string instanceKey, string[] args)
    {
        _paths = paths;
        _instanceKey = instanceKey;
        _startupArgs = args;
        _settings = SettingsStore.Load(paths.SettingsFile);
        Theme.Current = Palette.For(_settings.Theme);

        try
        {
            _store = OpenStoreWithRetry(paths.Recovery);
        }
        catch (RecoveryLockedException)
        {
            _storeProblem = "다른 FolioEdit 창이 복구 저장소를 사용 중입니다.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _storeProblem = "복구 저장소를 열 수 없습니다: " + ex.Message;
        }

        Text = "FolioEdit";
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("FolioEdit.app.ico"))
            if (iconStream is not null) Icon = new Icon(iconStream);
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        Size = new Size(LogicalToDeviceUnits(1200), LogicalToDeviceUnits(780));
        MinimumSize = new Size(LogicalToDeviceUnits(480), LogicalToDeviceUnits(320));

        _docs = new DocumentManager(this, _settings, _store);
        _docs.DocumentStateChanged += OnDocumentStateChanged;
        _recovery = new RecoveryCoordinator(_docs, _store, BuildSession, this);
        _recovery.HealthChanged += UpdateRecoveryFooter;
        _docs.BeforeRecoveryRead = _recovery.WaitIdle;
        _watch = new FileWatchHub(this);
        _watch.Changed += OnFilesChanged;
        _docs.WatchStateChanged += _watch.Update;
        _docs.DocumentReloaded += RefreshLanguageViews;
        _docs.ContentChanged += OnDocumentContentChanged;
        FolioEdit.Preview.PreviewServices.UserDataFolder = paths.WebView2;
        if (Diagnostics.Enabled) ScintillaView.LatencySamples = [];

        _caret = new CaretBlink(() => _area!.Hosts);
        _toolbar = BuildToolbar();
        _workTabs = new WorkTabStrip();
        _workTabs.Selected += SwitchWorkspace;
        _workTabs.AddRequested += AddWorkspace;
        _workTabs.RenameRequested += RenameWorkspace;
        _workTabs.CloseRequested += i => CloseWorkspace(i);
        _workTabs.ContextRequested += ShowWorkspaceMenu;
        _explorer = new ExplorerPanel();
        _explorer.ItemClicked += OnExplorerItem;
        _explorer.ItemContext += OnExplorerContext;
        _explorer.WidthDragged += px => SetExplorerWidth(px * 96 / DeviceDpi);
        _explorer.WidthReset += () => SetExplorerWidth(AppSettings.DefaultExplorerWidth);
        _area = new SplitArea(this);
        _area.LayoutChangedByUser += _recovery.MarkViewChanged;
        _status = new AppStatusBar();
        _status.SegmentClicked += OnStatusSegment;

        SuspendLayout();
        Controls.Add(_area);
        Controls.Add(_workTabs);
        Controls.Add(_explorer);
        Controls.Add(_status);
        Controls.Add(_toolbar);
        ResumeLayout(false);

        RestoreSession();
        if (_workspaces.Count == 0) CreateDefaultWorkspace();
        BindWorkspace();
        UpdateRecoveryFooter();
    }

    // ------------------------------------------------------------------ IPaneOwner / ITextViewHost

    public DocumentManager Documents => _docs;
    public RecoveryCoordinator Recovery => _recovery;
    public AppSettings Settings => _settings;

    private Workspace Ws => _workspaces[_active];
    private Pane FocusedPane => Ws.Focused;
    private TabEntry? ActiveTab => FocusedPane.Active;

    public void OnPaneActivated(PaneHost host)
    {
        if (host.Pane is { } p && p != FocusedPane) SetFocusedPane(p, focusContent: false);
    }

    public void OnEditorFocused(TextDocumentView view)
    {
        if (ContainsFocus && Form.ActiveForm == this) _caret.OnInput(view.Editor);
        foreach (var h in _area.Hosts)
            if (h.TextView == view) { OnPaneActivated(h); return; }
    }

    public void OnEditorUpdateUI(TextDocumentView view, int updated)
    {
        if ((updated & (SC_UPDATE_SELECTION | SC_UPDATE_CONTENT)) != 0) _caret.OnInput(view.Editor);
        if ((updated & SC_UPDATE_V_SCROLL) != 0) SyncPreviewScroll(view);
        if ((updated & (SC_UPDATE_SELECTION | SC_UPDATE_CONTENT)) == 0) return;
        var host = _area.HostFor(FocusedPane);
        if (host?.TextView == view) UpdatePosition(view);
    }

    public void OnTabClicked(PaneHost host, int index)
    {
        if (host.Pane is not { } pane || index < 0 || index >= pane.Tabs.Count) return;
        if (pane.ActiveIndex != index)
        {
            pane.ActiveIndex = index;
            host.ShowActive();
            _recovery.MarkViewChanged();
        }
        SetFocusedPane(pane, focusContent: true);
    }

    public void OnTabCloseRequested(PaneHost host, int index)
    {
        if (host.Pane is { } pane && index >= 0 && index < pane.Tabs.Count) CloseTab(pane, pane.Tabs[index]);
    }

    public void OnShowFailed(PaneHost host, TabEntry tab, Exception error)
    {
        BeginInvoke(() =>
        {
            if (host.Pane is { } pane && pane.Tabs.Contains(tab))
            {
                RemoveTab(pane, tab);
                if (CountTabs(tab.Doc) == 0 && !tab.Doc.Archived) _docs.Close(tab.Doc);
                RefreshAll();
            }
            _status.ShowNotice("파일을 열 수 없습니다: " + error.Message);
        });
    }

    // ------------------------------------------------------------------ layout

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_toolbar is null) return;
        var r = ClientRectangle;
        int tb = LogicalToDeviceUnits(46), sb = LogicalToDeviceUnits(26), wt = LogicalToDeviceUnits(40);
        _toolbar.SetBounds(0, 0, r.Width, tb);
        _status.SetBounds(0, r.Height - sb, r.Width, sb);
        int left = 0;
        _explorer.Visible = _settings.ExplorerVisible;
        if (_settings.ExplorerVisible)
        {
            int maxLeft = Math.Max(LogicalToDeviceUnits(AppSettings.MinExplorerWidth), r.Width - LogicalToDeviceUnits(240));
            left = Math.Min(LogicalToDeviceUnits(_settings.ExplorerWidth), maxLeft);
            _explorer.SetBounds(0, tb, left, Math.Max(0, r.Height - tb - sb));
        }
        _workTabs.SetBounds(left, tb, Math.Max(0, r.Width - left), wt);
        int fb = 0;
        if (_findBar is { Visible: true } bar)
        {
            fb = bar.PreferredHeight;
            bar.SetBounds(left, r.Height - sb - fb, Math.Max(0, r.Width - left), fb);
        }
        _area.SetBounds(left, tb + wt, Math.Max(0, r.Width - left), Math.Max(0, r.Height - tb - wt - sb - fb));
    }

    private void SetExplorerWidth(int logical)
    {
        logical = Math.Clamp(logical, AppSettings.MinExplorerWidth, AppSettings.MaxExplorerWidth);
        if (logical == _settings.ExplorerWidth) return;
        _settings.ExplorerWidth = logical;
        PerformLayout();
        Update();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_area.HostFor(FocusedPane)?.TextView is { } tv) _caret.OnInput(tv.Editor);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        _caret.StopAll(_area.Hosts);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        PerformLayout();
    }

    // ------------------------------------------------------------------ startup / session

    private void CreateDefaultWorkspace()
    {
        var pane = new Pane();
        var doc = _docs.CreateUntitled(NextUntitledName());
        pane.Tabs.Add(new TabEntry(doc, TabMode.Edit));
        pane.ActiveIndex = 0;
        _workspaces.Add(new Workspace("문서 작업실", pane));
        _active = 0;
    }

    private string NextUntitledName() => "제목 없음 " + (++_untitledCounter);

    private void RestoreSession()
    {
        if (_store is null)
        {
            if (_storeProblem is not null) _startupNotices.Add(_storeProblem + " 이번 실행에서는 세션 복구가 꺼집니다.");
            return;
        }
        SessionLoadResult load;
        try { load = _store.LoadSession(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _startupNotices.Add("세션 기록을 읽지 못했습니다: " + ex.Message); return; }
        if (load.SkippedDamaged > 0 && load.State is not null)
            _startupNotices.Add("최신 세션 기록이 손상되어 직전 정상 기록으로 복원했습니다.");
        if (load.State is not { } state) return;

        foreach (var rec in state.Documents)
            if (!string.IsNullOrEmpty(rec.Id) && _docs.FindById(rec.Id) is null)
                _docs.Add(DocumentBuffer.FromRecord(rec));
        foreach (var ws in state.Workspaces)
            if (Workspace.FromState(ws, _docs.FindById) is { } w) _workspaces.Add(w);
        if (_workspaces.Count == 0) return;
        _active = Math.Clamp(state.ActiveWorkspace, 0, _workspaces.Count - 1);
        _untitledCounter = Math.Max(0, state.UntitledCounter);

        foreach (var d in _docs.Documents.ToArray())
            if (CountTabs(d) == 0 && !d.Archived) _docs.Close(d);

        bool drafts = false;
        foreach (var d in _docs.Documents) drafts |= d.RecoveredUnsaved;
        if (drafts) _startupNotices.Add("이전 작업 탭과 초안을 복원했습니다.");

        if (state.Window is { Width: > 100, Height: > 100 } w0)
        {
            var rect = new Rectangle(w0.X, w0.Y, w0.Width, w0.Height);
            foreach (var screen in Screen.AllScreens)
            {
                if (!screen.WorkingArea.IntersectsWith(rect)) continue;
                StartPosition = FormStartPosition.Manual;
                Bounds = rect;
                if (w0.Maximized) WindowState = FormWindowState.Maximized;
                break;
            }
        }
    }

    private SessionState BuildSession()
    {
        _area.SaveStates();
        var state = new SessionState
        {
            ActiveWorkspace = _active,
            UntitledCounter = _untitledCounter,
        };
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        state.Window = new WindowPlacement
        {
            X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
            Maximized = WindowState == FormWindowState.Maximized,
        };
        foreach (var ws in _workspaces) state.Workspaces.Add(ws.ToState());
        foreach (var d in _docs.Documents) state.Documents.Add(d.ToRecord());
        return state;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        foreach (string arg in _startupArgs)
            if (!arg.StartsWith('-')) OpenPath(arg);
        if (_startupNotices.Count > 0) _status.ShowNotice(string.Join("  ", _startupNotices));
        _area.HostFor(FocusedPane)?.FocusContent();
        _ipc = new SingleInstance(_instanceKey, a => BeginInvoke(() => ActivateAndOpen(a)));
        if (Environment.GetEnvironmentVariable("FOLIOEDIT_TRACE") is { Length: > 0 } trace)
        {
            void OnIdle(object? s, EventArgs a)
            {
                Application.Idle -= OnIdle;
                var started = System.Diagnostics.Process.GetCurrentProcess().StartTime;
                File.AppendAllText(trace, $"startup_to_idle_ms={(DateTime.Now - started).TotalMilliseconds:F0}\n");
            }
            Application.Idle += OnIdle;
        }
    }

    private void ActivateAndOpen(string[] args)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        Win32.SetForegroundWindow(Handle);
        foreach (string a in args)
            if (a.Length > 0) OpenPath(a);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_exitConfirmed || e.Cancel) return;
        _area.SaveStates();

        if (!_recovery.Enabled)
        {
            if (!ConfirmExitWithoutRecovery()) { e.Cancel = true; return; }
        }
        else
        {
            while (_recovery.FlushForExit() is { } error)
            {
                if (e.CloseReason == CloseReason.WindowsShutDown) break;
                var retry = new TaskDialogButton("다시 시도");
                var elsewhere = new TaskDialogButton("다른 위치에 저장");
                var quit = new TaskDialogButton("저장하지 않고 종료");
                var cancel = new TaskDialogButton("취소");
                var page = new TaskDialogPage
                {
                    Caption = "FolioEdit",
                    Heading = "미저장 문서를 복구 저장소에 기록하지 못했습니다.",
                    Text = error.Message,
                    Icon = TaskDialogIcon.Error,
                    Buttons = { retry, elsewhere, quit, cancel },
                };
                var r = TaskDialog.ShowDialog(this, page);
                if (r == retry) continue;
                if (r == elsewhere)
                {
                    if (!SaveAllDirty(forceSaveAs: true)) { e.Cancel = true; return; }
                    break;
                }
                if (r == quit) break;
                e.Cancel = true;
                return;
            }
        }
        _exitConfirmed = true;
        // Stop accepting forwarded launches: a new instance must not hand its files to a closing window.
        _ipc?.Dispose();
        _ipc = null;
        try { SettingsStore.Save(_paths.SettingsFile, _settings); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A previous instance that is still shutting down may hold the lock for a moment.</summary>
    private static RecoveryStore OpenStoreWithRetry(string dir)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return RecoveryStore.Open(dir); }
            catch (RecoveryLockedException) when (attempt < 30) { Thread.Sleep(100); }
        }
    }

    private bool ConfirmExitWithoutRecovery()
    {
        bool anyDirty = false;
        foreach (var d in _docs.Documents) anyDirty |= d.IsDirty;
        if (!anyDirty) return true;
        var saveAll = new TaskDialogButton("모두 저장");
        var quit = new TaskDialogButton("저장하지 않고 종료");
        var cancel = new TaskDialogButton("취소");
        var page = new TaskDialogPage
        {
            Caption = "FolioEdit",
            Heading = "세션 복구가 꺼져 있어 미저장 문서를 보관할 수 없습니다.",
            Text = _storeProblem ?? "",
            Icon = TaskDialogIcon.Warning,
            Buttons = { saveAll, quit, cancel },
        };
        var r = TaskDialog.ShowDialog(this, page);
        if (r == saveAll) return SaveAllDirty(forceSaveAs: false);
        return r == quit;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (ScintillaView.LatencySamples is { Count: > 0 } samples)
        {
            samples.Sort();
            Diagnostics.Write($"keystroke_to_paint_ms count={samples.Count} median={samples[samples.Count / 2]:F2} p95={samples[(int)(samples.Count * 0.95)]:F2} max={samples[^1]:F2}");
        }
        _watch.Dispose();
        _ipc?.Dispose();
        _recovery.Dispose();
        _caret.Dispose();
        _store?.Dispose();
        base.OnFormClosed(e);
    }

    // ------------------------------------------------------------------ chrome refresh

    private void BindWorkspace()
    {
        _area.Bind(Ws);
        _workTabs.SetItems(_workspaces, _active);
        RefreshAll();
    }

    private void SetFocusedPane(Pane pane, bool focusContent)
    {
        if (Ws.Focused != pane)
        {
            Ws.Focused = pane;
            _lastLine = _lastCol = -1;
            foreach (var h in _area.Hosts) h.SetFocused(h.Pane == pane);
            _recovery.MarkViewChanged();
            RefreshChrome();
            RefreshExplorer();
        }
        if (focusContent) _area.HostFor(pane)?.FocusContent();
    }

    private void RefreshAll()
    {
        foreach (var h in _area.Hosts)
        {
            h.SetFocused(h.Pane == FocusedPane);
            h.Strip.UpdateTabs();
        }
        _workTabs.SetItems(_workspaces, _active);
        RefreshChrome();
        RefreshExplorer();
    }

    private void OnDocumentStateChanged(DocumentBuffer doc)
    {
        foreach (var h in _area.Hosts) h.Strip.UpdateTabs();
        if (ActiveTab?.Doc == doc) RefreshChrome();
        RefreshExplorer();
    }

    private void RefreshChrome()
    {
        var tab = ActiveTab;
        var doc = tab?.Doc;
        string title = doc is null ? $"FolioEdit - {Ws.Name}" : $"{doc.DisplayName}{(doc.IsDirty ? " ●" : "")} - {Ws.Name} - FolioEdit";
        if (Text != title) Text = title;
        _toolbar.SetEnabled(_saveItem, tab is { Mode: TabMode.Edit });

        if (tab is null || doc is null)
        {
            _status.SetState("문서 없음", false);
            _status.SetDocumentInfo("", "", "", "", false, "", "");
            return;
        }
        if (doc.Loading)
            _status.SetState("불러오는 중…", true);
        else if (doc.DriveSync is { } sync)
            _status.SetState(sync.Label(), sync.Status != Core.Drive.DriveSaveStatus.Saved, clickable: sync.Status is Core.Drive.DriveSaveStatus.Pending or Core.Drive.DriveSaveStatus.Conflict);
        else if (doc.IsReadOnly && tab.Mode == TabMode.Edit)
            _status.SetState("읽기 전용 (대용량) · 눌러서 편집", true, clickable: true);
        else if (doc.IsDirty)
            _status.SetState(doc.SourceMissing ? "원본 없음 · 미저장"
                : doc.FormatChanged && !doc.SciModified ? "형식 변경 · 미저장"
                : doc.RecoveredUnsaved && !doc.SciModified ? "복구된 초안 · 미저장" : "미저장 변경", true);
        else
            _status.SetState(tab.Mode == TabMode.Edit ? "편집 가능" : "읽기 전용", false);

        string location = doc.IsDrive ? _docs.StoreFor(doc).DescribeLocation(doc)
            : doc.Path is not null ? "로컬 · " + _docs.StoreFor(doc).DescribeLocation(doc) : "새 문서 · 저장 위치 없음";
        string position = tab.Mode switch
        {
            TabMode.Preview => "미리보기",
            TabMode.Html => "HTML 보기",
            _ => "",
        };
        _lastLine = _lastCol = -1;
        bool edit = tab.Mode == TabMode.Edit;
        _status.SetDocumentInfo(location, position,
            edit ? LanguageLabel(doc) : "",
            doc.Format.EncodingLabel + (doc.EncodingAmbiguous ? " (추정)" : ""),
            doc.EncodingAmbiguous,
            doc.Format.LineEndingLabel,
            !edit ? "" : doc.Profile != Core.IO.LoadProfile.Normal ? "자동 줄바꿈 꺼짐 (대용량)" : _settings.WordWrap ? "자동 줄바꿈 켜짐" : "자동 줄바꿈 꺼짐");
        if (tab.Mode == TabMode.Edit && _area.HostFor(FocusedPane)?.TextView is { } tv) UpdatePosition(tv);

        if (doc.PendingNotice is { } notice)
        {
            doc.PendingNotice = null;
            _status.ShowNotice(notice);
        }
    }

    private void UpdatePosition(TextDocumentView view)
    {
        var ed = view.Editor;
        nint pos = ed.Call(SCI_GETCURRENTPOS);
        long line = ed.Call(SCI_LINEFROMPOSITION, pos);
        long col = ed.Call(SCI_GETCOLUMN, pos);
        if (line == _lastLine && col == _lastCol) return;
        _lastLine = line;
        _lastCol = col;
        _status.SetPosition($"줄 {line + 1}, 열 {col + 1}");
    }

    private void UpdateRecoveryFooter()
    {
        switch (_recovery.Health)
        {
            case RecoveryHealth.Ok: _explorer.SetFooter("세션 복구 켜짐", false); break;
            case RecoveryHealth.Failed: _explorer.SetFooter("세션 복구 기록 실패", true); break;
            default: _explorer.SetFooter("세션 복구 꺼짐", true); break;
        }
    }

    private void RefreshExplorer()
    {
        var rows = new List<ExplorerPanel.Row>();
        var activeDoc = ActiveTab?.Doc;
        rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Section, Text = "로컬 파일", Glyph = Glyphs.Disk });
        int count = 0;
        foreach (var d in _docs.Documents)
        {
            if (d.Storage != "local") continue;
            rows.Add(new ExplorerPanel.Row
            {
                Kind = ExplorerPanel.RowKind.Item,
                Text = d.DisplayName,
                Path = d.Path ?? d.DisplayName + ".txt",
                Tip = d.Path ?? d.DisplayName + " (저장되지 않음)",
                Tag = d,
                Active = d == activeDoc,
                Dirty = d.IsDirty,
                Draft = d.Archived,
            });
            count++;
        }
        if (count == 0) rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Placeholder, Text = "열린 문서가 없습니다" });

        bool recentHeader = false;
        int shown = 0;
        foreach (string path in _settings.RecentFiles)
        {
            if (_docs.FindByPath(path) is not null) continue;
            if (!recentHeader)
            {
                rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Section, Text = "최근 파일", Glyph = Glyphs.History });
                recentHeader = true;
            }
            rows.Add(new ExplorerPanel.Row { Kind = ExplorerPanel.RowKind.Item, Text = Path.GetFileName(path), Path = path, Tag = path });
            if (++shown >= 8) break;
        }

        AddDriveRows(rows, activeDoc);
        _explorer.SetRows(rows);
    }

    private int CountTabs(DocumentBuffer doc)
    {
        int n = 0;
        foreach (var ws in _workspaces)
            foreach (var p in ws.Panes())
                foreach (var t in p.Tabs)
                    if (t.Doc == doc) n++;
        return n;
    }

    // ------------------------------------------------------------------ keyboard

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.N: NewDocument(); return true;
            case Keys.Control | Keys.O: ShowOpenDialog(); return true;
            case Keys.Control | Keys.S: SaveActive(); return true;
            case Keys.Control | Keys.Shift | Keys.S: SaveActiveAs(); return true;
            case Keys.Control | Keys.Alt | Keys.S: SaveAllDirty(forceSaveAs: false); return true;
            case Keys.Control | Keys.W: if (ActiveTab is { } t) CloseTab(FocusedPane, t); return true;
            case Keys.Control | Keys.Tab: CycleTab(+1); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: CycleTab(-1); return true;
            case Keys.F6: CyclePane(+1); return true;
            case Keys.Shift | Keys.F6: CyclePane(-1); return true;
            case Keys.Control | Keys.F: ShowFind(FindBarMode.Find); return true;
            case Keys.Control | Keys.H: ShowFind(FindBarMode.Replace); return true;
            case Keys.Control | Keys.G: ShowFind(FindBarMode.GoTo); return true;
            case Keys.F3: FindFromKey(true); return true;
            case Keys.Shift | Keys.F3: FindFromKey(false); return true;
            case Keys.Escape: if (HandleEscape()) return true; break;
        }
        if (EditorHasFocus)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.Shift | Keys.K: return EditorCommand(SCI_LINEDELETE);
                case Keys.Alt | Keys.Up: return EditorCommand(SCI_MOVESELECTEDLINESUP);
                case Keys.Alt | Keys.Down: return EditorCommand(SCI_MOVESELECTEDLINESDOWN);
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Add: Zoom(+1); return true;
                case Keys.Control | Keys.OemMinus:
                case Keys.Control | Keys.Subtract: Zoom(-1); return true;
                case Keys.Control | Keys.D0:
                case Keys.Control | Keys.NumPad0: Zoom(0); return true;
                case Keys.Control | Keys.B: if (MarkdownFormat(s => MarkdownEdits.ToggleWrap(s, "**"))) return true; break;
                case Keys.Control | Keys.I: if (MarkdownFormat(s => MarkdownEdits.ToggleWrap(s, "*"))) return true; break;
                case Keys.Control | Keys.K: if (MarkdownFormat(MarkdownEdits.Link)) return true; break;
                case Keys.Control | Keys.E: if (MarkdownCode()) return true; break;
                case Keys.Tab: if (MarkdownListIndent(outdent: false)) return true; break;
                case Keys.Shift | Keys.Tab: if (MarkdownListIndent(outdent: true)) return true; break;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
