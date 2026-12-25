using System.Text;
using FolioEdit.Core.IO;
using FolioEdit.Core.Preview;
using FolioEdit.Core.Session;
using FolioEdit.Core.Settings;
using FolioEdit.Core.Text;
using FolioEdit.Documents;
using FolioEdit.Preview;
using FolioEdit.UI;
using FolioEdit.Workspaces;

namespace FolioEdit.Views;

internal interface IWebViewHost
{
    DocumentManager Documents { get; }
    AppSettings Settings { get; }
    void OnWebViewActivated(WebDocumentView view);
    void OnWebViewStateChanged(WebDocumentView view);
    void OpenLinkedFile(string path);
    void OpenExternalLink(string uri, bool markdownPreview);
    void ShowViewNotice(string text);
}

/// <summary>
/// Markdown preview and read-only HTML viewer for one pane. The WebView2 control exists only while
/// a preview/HTML tab is visible; when hidden, only the tab's state (scroll, zoom) is kept and the
/// control is released after a one-shot grace period.
/// </summary>
internal sealed class WebDocumentView : IDocumentView
{
    private const int GraceMs = 30_000;

    private readonly IWebViewHost _host;
    private readonly Panel _panel = new() { Visible = false };
    private readonly Label _message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = PreviewRenderGate.DebounceMs };
    private readonly System.Windows.Forms.Timer _grace = new() { Interval = GraceMs };
    private readonly PreviewRenderGate _gate = new();
    private WebSurface? _surface;
    private DocumentBuffer? _pageDoc;
    private TabMode _pageMode;
    private bool _loading;
    private bool _restoreScroll;
    private int _showSerial;

    public Control Control => _panel;
    public TabEntry? Current { get; private set; }

    public WebDocumentView(IWebViewHost host)
    {
        _host = host;
        _panel.Controls.Add(_message);
        _panel.MouseDown += (_, _) => _host.OnWebViewActivated(this);
        _message.MouseDown += (_, _) => _host.OnWebViewActivated(this);
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = RenderAsync(); };
        _grace.Tick += (_, _) =>
        {
            _grace.Stop();
            if (Current is null) ReleaseSurface();
        };
    }

    public void ShowTab(TabEntry tab)
    {
        if (Current == tab && _pageDoc == tab.Doc && _pageMode == tab.Mode) return;
        _host.Documents.EnsureLoaded(tab.Doc);
        if (Current is { } old && old != tab) SaveScroll(old);
        Current = tab;
        _grace.Stop();
        _gate.Visible = true;
        _ = ShowAsync(tab);
    }

    public void HideTab()
    {
        if (Current is { } t) SaveScroll(t);
        ++_showSerial;
        if (_gate.NeedsRender) _gate.Invalidate();
        _loading = false;
        Current = null;
        _gate.Visible = false;
        _debounce.Stop();
        _surface?.StopFind();
        if (_surface is not null) _grace.Start();
    }

    public void SaveState()
    {
        if (Current is { } t) SaveScroll(t);
    }

    private async void SaveScroll(TabEntry tab)
    {
        if (_surface is not { Ready: true } s || _loading || _pageDoc != tab.Doc || _pageMode != tab.Mode) return;
        double y = await s.GetScrollYAsync();
        tab.View.FirstLine = (long)y;
    }

    // ------------------------------------------------------------------ page

    private async Task ShowAsync(TabEntry tab)
    {
        int serial = ++_showSerial;
        if (tab.Doc.Profile == LoadProfile.Large)
        {
            _pageDoc = null;
            _loading = false;
            ShowMessage("대용량 문서는 미리보기를 제공하지 않습니다. 원문 탭에서 보세요.");
            return;
        }
        try
        {
            if (_surface is null)
            {
                var s = new WebSurface();
                s.Control.Dock = DockStyle.Fill;
                s.NavigationRedirected += OnRedirected;
                s.ZoomChanged += OnZoomChanged;
                s.Control.GotFocus += (_, _) => _host.OnWebViewActivated(this);
                _surface = s;
                _panel.Controls.Add(s.Control);
                s.Control.BringToFront();
            }
            await _surface.InitAsync();
        }
        catch (Exception ex)
        {
            if (serial != _showSerial) return;
            ReleaseSurface();
            ShowMessage("미리보기를 표시하려면 Microsoft Edge WebView2 런타임이 필요합니다.\n" + ex.Message);
            return;
        }
        if (serial != _showSerial || Current != tab || _surface is null) return;
        _message.Visible = false;
        if (_pageDoc != tab.Doc || _pageMode != tab.Mode) await LoadPageAsync(tab, serial);
        else if (_gate.NeedsRender) await RenderAsync();
    }

    private async Task LoadPageAsync(TabEntry tab, int serial)
    {
        var s = _surface!;
        _loading = true;
        _gate.Reset();
        _pageDoc = null;
        try
        {
            string? folder = tab.Doc.Path is { } p ? Path.GetDirectoryName(p) : null;
            s.MapFolder(folder);
            s.Zoom = tab.View.Zoom > 0 ? tab.View.Zoom / 100.0 : 1.0;
            if (tab.Mode == TabMode.Preview)
            {
                await s.LoadStringAsync(PreviewPage.Shell("", _host.Settings.PreviewFontSize, _host.Settings.Theme == EditorTheme.Dark));
                if (serial != _showSerial) return;
            }
            _restoreScroll = true;
            _pageDoc = tab.Doc;
            _pageMode = tab.Mode;
        }
        finally
        {
            if (serial == _showSerial) _loading = false;
        }
        await RenderAsync();
    }

    private async Task RenderHtmlAsync(TabEntry tab, WebSurface s, long version)
    {
        int serial = _showSerial;
        _loading = true;
        try
        {
            double scroll = _restoreScroll ? tab.View.FirstLine : await s.GetScrollYAsync();
            if (serial != _showSerial) return;
            string html = ReadText(tab.Doc);
            bool loaded = await s.LoadHtmlAsync(tab.Doc.DisplayName, html);
            if (serial != _showSerial) return;
            if (!_gate.Complete(version)) return;
            if (!loaded)
            {
                ShowMessage("HTML을 표시할 수 없습니다.");
                return;
            }
            _message.Visible = false;
            if (_restoreScroll && html.Length <= 8 * 1024 * 1024 && tab.Doc.Path is { } path && Path.GetDirectoryName(path) is { } folder)
            {
                var missing = DocumentLinks.FindMissingAssets(html, folder);
                if (missing.Count > 0)
                    _host.ShowViewNotice("찾을 수 없는 파일: " + string.Join(", ", missing.Take(8)) + (missing.Count > 8 ? $" 외 {missing.Count - 8}개" : ""));
            }
            _restoreScroll = false;
            if (scroll > 0) await s.SetScrollYAsync(scroll);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (serial == _showSerial)
            {
                _gate.Complete(version);
                ShowMessage("HTML을 표시할 수 없습니다.\n" + ex.Message);
            }
        }
        finally
        {
            if (serial == _showSerial)
            {
                _loading = false;
                if (_gate.NeedsRender) _debounce.Start();
            }
        }
    }

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.BackColor = Theme.Current.Paper;
        _message.ForeColor = Theme.Current.PaperText;
        _message.Visible = true;
        _message.BringToFront();
    }

    // ------------------------------------------------------------------ live preview

    /// <summary>The document text changed (or an IME composition ended): render again after the debounce.</summary>
    public void OnContentChanged(DocumentBuffer doc)
    {
        if (_pageDoc != doc && Current?.Doc != doc) return;
        _gate.Invalidate();
        if (!_gate.Visible || Current?.Doc != doc) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task RenderAsync()
    {
        if (Current is not { } tab || _surface is not { Ready: true } s || _loading || _pageDoc != tab.Doc) return;
        if (tab.Doc.Profile == LoadProfile.Large) return;
        _gate.Composing = IsComposing(tab.Doc);
        if (!_gate.TryStart(out long version)) return;
        if (tab.Mode == TabMode.Html)
        {
            await RenderHtmlAsync(tab, s, version);
            return;
        }
        string text;
        try { text = ReadText(tab.Doc); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _gate.Abort(version);
            return;
        }
        string? folder = tab.Doc.Path is { } p ? Path.GetDirectoryName(p) : null;
        MarkdownRenderResult result;
        try { result = await Task.Run(() => MarkdownRenderer.Render(text, folder)); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new MarkdownRenderResult("<p>미리보기를 만들 수 없습니다: " + System.Net.WebUtility.HtmlEncode(ex.Message) + "</p>", [], []);
        }
        // Stale (newer text arrived, tab switched or control released): drop it; the newer request renders.
        if (Current != tab || _surface != s || _pageDoc != tab.Doc || !_gate.Complete(version))
        {
            if (_gate.Visible && _gate.NeedsRender) { _debounce.Stop(); _debounce.Start(); }
            return;
        }
        await s.RunAsync(PreviewPage.ReplaceBodyScript(PreviewPage.MissingBanner(result.MissingAssets) + result.BodyHtml));
        if (Current != tab || _surface != s || _gate.RequestedVersion != version) return;
        if (_restoreScroll)
        {
            _restoreScroll = false;
            if (tab.View.FirstLine > 0) await s.SetScrollYAsync(tab.View.FirstLine);
        }
    }

    private static bool IsComposing(DocumentBuffer doc)
    {
        foreach (var v in doc.Views) if (v.Composing) return true;
        return false;
    }

    private string ReadText(DocumentBuffer doc)
    {
        using var lease = _host.Documents.Read(doc);
        var c = lease.Content;
        var sb = new StringBuilder(checked((int)Math.Min(c.Length, int.MaxValue / 2)));
        for (int i = 0; i < c.SegmentCount; i++)
        {
            var seg = c.GetSegment(i);
            if (seg.IsEmpty) continue;
            sb.Append(Encoding.UTF8.GetString(seg));
        }
        return sb.ToString();
    }

    /// <summary>Source → preview scroll sync (line attributes written by the renderer).</summary>
    public void ScrollToSourceLine(long line)
    {
        if (Current is not { Mode: TabMode.Preview } || _surface is not { Ready: true } s || _loading) return;
        _ = s.RunAsync(PreviewPage.ScrollToLineScript((int)Math.Min(line, int.MaxValue)));
    }

    /// <summary>Reload after a path or settings change, keeping the scroll position.</summary>
    public async void Refresh()
    {
        if (Current is not { } tab)
        {
            _pageDoc = null;
            return;
        }
        if (_surface is { Ready: true } s && _pageDoc == tab.Doc && !_loading)
            tab.View.FirstLine = (long)await s.GetScrollYAsync();
        if (Current != tab) return;
        _pageDoc = null;
        await ShowAsync(tab);
    }

    // ------------------------------------------------------------------ find / zoom / links

    public Task<int> FindAsync(SearchQuery q, bool forward, bool restart)
        => _surface is { Ready: true } s ? s.FindAsync(q.Text, q.MatchCase, q.WholeWord, forward, restart) : Task.FromResult(0);

    public void StopFind() => _surface?.StopFind();

    public void ZoomBy(int delta)
    {
        if (_surface is not { Ready: true } s) return;
        s.Zoom = delta == 0 ? 1.0 : Math.Round(s.Zoom * 10 + delta) / 10.0;
    }

    private void OnZoomChanged()
    {
        if (Current is not { } tab || _surface is null || _loading) return;
        tab.View.Zoom = (int)Math.Round(_surface.Zoom * 100);
        _host.OnWebViewStateChanged(this);
    }

    private void OnRedirected(NavigationAction action, string uri)
    {
        if (Current is not { } tab || _pageDoc != tab.Doc || _pageMode != tab.Mode || _loading) return;
        switch (action)
        {
            case NavigationAction.ScrollToAnchor:
                if (DocumentLinks.AnchorOf(uri) is { } id) _ = _surface?.RunAsync(PreviewPage.ScrollToAnchorScript(id));
                break;
            case NavigationAction.OpenLocal:
                if (Current?.Doc.Path is { } p && Path.GetDirectoryName(p) is { } folder && DocumentLinks.ResolveLocal(folder, uri) is { } local)
                {
                    if (File.Exists(local)) _host.OpenLinkedFile(local);
                    else _host.ShowViewNotice("찾을 수 없는 파일: " + Path.GetFileName(local));
                }
                break;
            case NavigationAction.External:
                _host.OpenExternalLink(uri, markdownPreview: tab.Mode == TabMode.Preview);
                break;
            default:
                _host.ShowViewNotice("허용되지 않는 링크입니다.");
                break;
        }
    }

    private void ReleaseSurface()
    {
        if (_surface is null) return;
        _panel.Controls.Remove(_surface.Control);
        _surface.Dispose();
        _surface = null;
        _pageDoc = null;
        _gate.Reset();
    }

    public void Dispose()
    {
        ++_showSerial;
        _gate.Visible = false;
        Current = null;
        _debounce.Dispose();
        _grace.Dispose();
        ReleaseSurface();
    }
}
