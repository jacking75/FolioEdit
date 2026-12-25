using System.Diagnostics;
using FolioEdit.Core.Preview;
using FolioEdit.Core.Session;
using FolioEdit.Documents;
using FolioEdit.UI;
using FolioEdit.Views;
using FolioEdit.Workspaces;
using static FolioEdit.Editor.Sci;

namespace FolioEdit;

/// <summary>Markdown preview / HTML viewer wiring (WebView2 itself is touched only inside <see cref="WebDocumentView"/>).</summary>
internal sealed partial class MainForm
{
    private WebDocumentView? FocusedWebView => _area.HostFor(FocusedPane)?.WebView;

    // ------------------------------------------------------------------ IWebViewHost

    public void OnWebViewActivated(WebDocumentView view)
    {
        foreach (var h in _area.Hosts)
            if (h.WebView == view) { OnPaneActivated(h); return; }
    }

    public void OnWebViewStateChanged(WebDocumentView view) => _recovery.MarkViewChanged();

    public void OpenLinkedFile(string path) => BeginInvoke(() => OpenPath(path));

    public void OpenExternalLink(string uri, bool markdownPreview)
    {
        var action = DocumentLinks.ExternalAction(uri, markdownPreview);
        if (action == ExternalLinkAction.Block) return;
        BeginInvoke(() =>
        {
            if (action == ExternalLinkAction.Confirm)
            {
                string shown = uri.Length > 300 ? uri[..300] + "…" : uri;
                string app = DocumentLinks.Classify(uri) == LinkKind.Mail ? "메일 앱" : "기본 웹 브라우저";
                if (MessageBox.Show(this, $"{app}에서 다음 링크를 열까요?\n\n{shown}", "FolioEdit", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _status.ShowNotice("링크를 열 수 없습니다: " + ex.Message);
            }
        });
    }

    public void ShowViewNotice(string text) => _status.ShowNotice(text);

    // ------------------------------------------------------------------ change propagation

    private void OnDocumentContentChanged(DocumentBuffer doc)
    {
        doc.DriveSync?.OnEdited();
        foreach (var h in _area.Hosts)
            h.WebViewAny?.OnContentChanged(doc);
    }

    private void RefreshPreviewPaths(DocumentBuffer doc)
    {
        foreach (var ws in _workspaces)
        foreach (var pane in ws.Panes())
        {
            foreach (var t in pane.Tabs.Where(t => t.Doc == doc && t.Mode != TabMode.Edit).ToArray())
            {
                if (doc.PreviewMode is { } mode) t.Mode = mode;
                else if (pane.Tabs.Any(other => other.Doc == doc && other.Mode == TabMode.Edit)) RemoveTab(pane, t);
                else { t.Mode = TabMode.Edit; t.View = t.AlternateView ?? new(); }
            }
            if (pane.Active?.Doc == doc) _area.HostFor(pane)?.ShowActive();
        }
        foreach (var h in _area.Hosts)
            if (h.WebViewAny is { } w && (w.Current is null || w.Current.Doc == doc)) w.Refresh();
    }

    private void SyncPreviewScroll(TextDocumentView view)
    {
        if (!_settings.PreviewScrollSync || view.Editor.AttachedDocument is not { IsMarkdown: true } doc) return;
        var ed = view.Editor;
        long line = ed.Call(SCI_DOCLINEFROMVISIBLE, ed.Call(SCI_GETFIRSTVISIBLELINE));
        foreach (var h in _area.Hosts)
            if (h.WebView is { Current: { Mode: TabMode.Preview } t } w && t.Doc == doc) w.ScrollToSourceLine(line);
    }

    // ------------------------------------------------------------------ preview modes

    public void TogglePreview()
    {
        if (ActiveTab is not { } tab) return;
        if (tab.Mode != TabMode.Edit) SetTabMode(FocusedPane, tab, TabMode.Edit);
        else if (tab.Doc.PreviewMode is { } mode) SetTabMode(FocusedPane, tab, mode);
    }

    private void SetTabMode(Pane pane, TabEntry tab, TabMode mode)
    {
        if (tab.Mode == mode) return;
        var host = _area.HostFor(pane);
        host?.SaveState();
        int dup = pane.Tabs.FindIndex(t => t.Doc == tab.Doc && t.Mode == mode);
        if (dup >= 0) pane.ActiveIndex = dup;
        else
        {
            pane.Tabs[pane.ActiveIndex] = new TabEntry(tab.Doc, mode)
            {
                View = tab.AlternateView ?? new(),
                AlternateView = tab.View,
            };
        }
        host?.ShowActive();
        host?.FocusContent();
        _recovery.MarkSessionChanged();
        RefreshAll();
    }

    private void ShowOnly(TabMode mode)
    {
        if (ActiveTab is not { } tab) return;
        // Reuse the requested side of a split so it keeps its caret or scroll position.
        var pane = Ws.Panes().FirstOrDefault(p => p.Active?.Doc == tab.Doc && p.Active.Mode == mode);
        if (pane is null)
        {
            pane = FocusedPane;
            SetTabMode(pane, tab, mode);
        }
        foreach (var p in Ws.Panes().ToArray())
            foreach (var other in p.Tabs.Where(t => t.Doc == tab.Doc && t != pane.Active).ToArray())
                RemoveTab(p, other);
        SetFocusedPane(pane, focusContent: true);
        _recovery.MarkSessionChanged();
        RefreshAll();
    }

    private void ShowPreviewMenu(Point screen)
    {
        var menu = new ContextMenuStrip();
        var doc = ActiveTab?.Doc;
        var preview = doc?.PreviewMode;
        menu.Items.Add(Item("원문만", () => ShowOnly(TabMode.Edit), preview.HasValue));
        menu.Items.Add(Item("미리보기만", () => { if (preview is { } mode) ShowOnly(mode); }, preview.HasValue));
        menu.Items.Add(Item("원문과 미리보기 나란히", OpenPreview, preview.HasValue));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("원문과 미리보기 스크롤 맞춤", null, (_, _) =>
        {
            _settings.PreviewScrollSync = !_settings.PreviewScrollSync;
        }) { Checked = _settings.PreviewScrollSync, Enabled = doc?.IsMarkdown == true });
        var size = new ToolStripMenuItem("미리보기 글자 크기") { Enabled = doc?.IsMarkdown == true };
        foreach (int px in new[] { 13, 14, 15, 16, 18, 20, 24 })
        {
            int v = px;
            size.DropDownItems.Add(new ToolStripMenuItem($"{px}px", null, (_, _) =>
            {
                _settings.PreviewFontSize = v;
                foreach (var h in _area.Hosts) h.WebViewAny?.Refresh();
            }) { Checked = _settings.PreviewFontSize == px });
        }
        menu.Items.Add(size);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(screen);
    }

    // ------------------------------------------------------------------ find / zoom in web views

    private bool _webFindStarted;

    private async void FindInWebView(WebDocumentView web, bool forward, bool restart)
    {
        if (_findBar is not { } fb || fb.GetQuery().IsEmpty) return;
        int count = await web.FindAsync(fb.GetQuery(), forward, restart || !_webFindStarted);
        _webFindStarted = true;
        if (count < 0) FindMessage("이 WebView2 런타임은 문서 내 찾기를 지원하지 않습니다.", true);
        else if (count == 0) FindMessage("일치 항목 없음", true);
        else FindMessage($"{count}개 일치");
    }
}
