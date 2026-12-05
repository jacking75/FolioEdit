using System.Diagnostics;
using FolioEdit.Core.Session;
using FolioEdit.Documents;
using FolioEdit.UI;
using FolioEdit.Views;
using FolioEdit.Workspaces;
using static FolioEdit.Editor.Sci;

namespace FolioEdit;

internal enum MarkdownViewMode
{
    SourceOnly,
    PreviewOnly,
    SideBySide,
}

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

    public void OpenExternalLink(string uri)
    {
        BeginInvoke(() =>
        {
            string shown = uri.Length > 300 ? uri[..300] + "…" : uri;
            if (MessageBox.Show(this, $"기본 브라우저에서 다음 링크를 열까요?\n\n{shown}", "FolioEdit", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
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
            if (h.WebViewAny is { } w && w.Current?.Doc == doc) w.OnContentChanged();
    }

    /// <summary>HTML file changed on disk: reload visible viewers (hidden ones reload when shown).</summary>
    private void RefreshHtmlViews(DocumentBuffer doc)
    {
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

    // ------------------------------------------------------------------ markdown modes

    private void SetMarkdownMode(MarkdownViewMode mode)
    {
        if (ActiveTab is not { } tab) return;
        var doc = tab.Doc;
        if (!doc.IsMarkdown)
        {
            if (doc.IsHtml && mode != MarkdownViewMode.SourceOnly) OpenPreview();
            else if (doc.IsHtml) SetTabMode(FocusedPane, tab, TabMode.Edit);
            else _status.ShowNotice("Markdown 문서에서 사용할 수 있습니다.");
            return;
        }
        switch (mode)
        {
            case MarkdownViewMode.SourceOnly:
                ClosePreviewTabs(doc, except: null);
                if (tab.Mode != TabMode.Edit) SetTabMode(FocusedPane, tab, TabMode.Edit);
                break;
            case MarkdownViewMode.PreviewOnly:
                ClosePreviewTabs(doc, except: tab);
                if (tab.Mode != TabMode.Preview) SetTabMode(FocusedPane, tab, TabMode.Preview);
                break;
            case MarkdownViewMode.SideBySide:
                if (tab.Mode != TabMode.Edit) SetTabMode(FocusedPane, tab, TabMode.Edit);
                OpenPreview();
                break;
        }
    }

    private void SetTabMode(Pane pane, TabEntry tab, TabMode mode)
    {
        _area.HostFor(pane)?.SaveState();
        int dup = pane.Tabs.FindIndex(t => t != tab && t.Doc == tab.Doc && t.Mode == mode);
        if (dup >= 0)
        {
            pane.ActiveIndex = dup;
        }
        else
        {
            int i = pane.Tabs.IndexOf(tab);
            pane.Tabs[i] = new TabEntry(tab.Doc, mode);
            pane.ActiveIndex = i;
        }
        _area.HostFor(pane)?.ShowActive();
        _recovery.MarkSessionChanged();
        RefreshAll();
    }

    private void ClosePreviewTabs(DocumentBuffer doc, TabEntry? except)
    {
        foreach (var p in Ws.Panes().ToArray())
        {
            for (int i = p.Tabs.Count - 1; i >= 0; i--)
            {
                var t = p.Tabs[i];
                if (t == except || t.Doc != doc || t.Mode != TabMode.Preview) continue;
                var host = _area.HostFor(p);
                if (host is not null) OnTabCloseRequested(host, i);
            }
        }
    }

    private void ShowPreviewMenu(Point screen)
    {
        var menu = new ContextMenuStrip();
        var doc = ActiveTab?.Doc;
        bool md = doc?.IsMarkdown == true;
        menu.Items.Add(new ToolStripMenuItem("원문만", null, (_, _) => SetMarkdownMode(MarkdownViewMode.SourceOnly)) { Enabled = md });
        menu.Items.Add(new ToolStripMenuItem("미리보기만", null, (_, _) => SetMarkdownMode(MarkdownViewMode.PreviewOnly)) { Enabled = md });
        menu.Items.Add(new ToolStripMenuItem("원문과 미리보기 나란히", null, (_, _) => SetMarkdownMode(MarkdownViewMode.SideBySide)) { Enabled = md || doc?.IsHtml == true });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("원문과 미리보기 스크롤 맞춤", null, (_, _) =>
        {
            _settings.PreviewScrollSync = !_settings.PreviewScrollSync;
        }) { Checked = _settings.PreviewScrollSync });
        var size = new ToolStripMenuItem("미리보기 글자 크기");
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
