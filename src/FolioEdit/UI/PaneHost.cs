using FolioEdit.Core.Session;
using FolioEdit.Views;
using FolioEdit.Workspaces;

namespace FolioEdit.UI;

internal interface IPaneOwner : ITextViewHost, IWebViewHost
{
    void OnPaneActivated(PaneHost host);
    void TogglePreview();
    void OnTabClicked(PaneHost host, int index);
    void OnTabCloseRequested(PaneHost host, int index);
    void OnTabContext(PaneHost host, int index, Point screen);
    void OnAddClicked(PaneHost host, Point screen);
    void OnShowFailed(PaneHost host, TabEntry tab, Exception error);
}

/// <summary>
/// Visual host of one pane: tab strip + the content view for the active tab. The views are created
/// lazily and reused across tabs and workspaces; hidden tabs have no controls of their own.
/// </summary>
internal sealed class PaneHost : Control
{
    private readonly IPaneOwner _owner;
    private TextDocumentView? _text;
    private WebDocumentView? _web;
    private IDocumentView? _current;

    public DocTabStrip Strip { get; }
    public Pane? Pane { get; private set; }
    public TextDocumentView? TextView => _current == _text ? _text : null;
    public WebDocumentView? WebView => _current == _web ? _web : null;
    /// <summary>The pane's web view whether or not it is showing (for refreshes of hidden pages).</summary>
    public WebDocumentView? WebViewAny => _web;

    public PaneHost(IPaneOwner owner)
    {
        _owner = owner;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Strip = new DocTabStrip();
        Strip.TabClicked += i => _owner.OnTabClicked(this, i);
        Strip.TabCloseRequested += i => _owner.OnTabCloseRequested(this, i);
        Strip.TabContext += (i, pt) => _owner.OnTabContext(this, i, pt);
        Strip.AddClicked += pt => _owner.OnAddClicked(this, pt);
        Strip.CloseClicked += () =>
        {
            if (Pane?.Active is not null) _owner.OnTabCloseRequested(this, Pane.ActiveIndex);
        };
        Strip.Activated += () => _owner.OnPaneActivated(this);
        Strip.TogglePreview += _owner.TogglePreview;
        Controls.Add(Strip);
    }

    public void Bind(Pane pane)
    {
        if (Pane == pane)
        {
            ShowActive();
            return;
        }
        SaveState();
        Pane = pane;
        Strip.Pane = pane;
        ShowActive();
    }

    public void SetFocused(bool focused) => Strip.PaneFocused = focused;

    public void ShowActive()
    {
        var tab = Pane?.Active;
        IDocumentView? view = tab is null ? null : tab.Mode == TabMode.Edit ? EnsureText() : EnsureWeb();
        if (_current is not null && _current != view)
        {
            _current.HideTab();
            _current.Control.Visible = false;
        }
        _current = view;
        if (view is not null && tab is not null)
        {
            try
            {
                view.ShowTab(tab);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
            {
                _current = null;
                view.Control.Visible = false;
                _owner.OnShowFailed(this, tab, ex);
                Strip.UpdateTabs();
                Invalidate();
                return;
            }
            LayoutContent();
            view.Control.Visible = true;
        }
        Strip.UpdateTabs();
        Invalidate();
    }

    public void SaveState() => _current?.SaveState();

    /// <summary>Detaches documents from this host's views (before the host is reused or disposed).</summary>
    public void Unbind()
    {
        if (_current is not null)
        {
            _current.HideTab();
            _current.Control.Visible = false;
            _current = null;
        }
        Pane = null;
        Strip.Pane = null;
    }

    public void ApplySettings()
    {
        _text?.ApplySettings();
        _web?.Refresh();
        Strip.UpdateTabs();
        Invalidate();
    }

    public void FocusContent()
    {
        if (_current is not null) _current.Control.Focus();
        else Focus();
    }

    private TextDocumentView EnsureText()
    {
        if (_text is not null) return _text;
        _text = new TextDocumentView(_owner);
        _text.Control.Visible = false;
        Controls.Add(_text.Control);
        return _text;
    }

    private WebDocumentView EnsureWeb()
    {
        if (_web is not null) return _web;
        _web = new WebDocumentView(_owner);
        Controls.Add(_web.Control);
        return _web;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _web?.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Strip.SetBounds(0, 0, Width, Strip.TabsHeight + Strip.SubHeight);
        LayoutContent();
    }

    private void LayoutContent()
    {
        int top = Strip.TabsHeight + Strip.SubHeight;
        var r = new Rectangle(0, top, Width, Math.Max(0, Height - top));
        if (_text is not null) _text.Control.Bounds = r;
        if (_web is not null) _web.Control.Bounds = r;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _owner.OnPaneActivated(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        e.Graphics.Clear(p.Paper);
        if (_current is not null) return;
        int top = Strip.TabsHeight + Strip.SubHeight;
        var r = new Rectangle(0, top, Width, Height - top);
        var fonts = UiFonts.For(DeviceDpi);
        TextRenderer.DrawText(e.Graphics, "문서를 열거나 새 문서를 만드세요", fonts.Bold, new Rectangle(r.X, r.Y + r.Height / 2 - LogicalToDeviceUnits(20), r.Width, LogicalToDeviceUnits(20)), p.PaperText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(e.Graphics, "새 문서 Ctrl+N  ·  열기 Ctrl+O", fonts.Small, new Rectangle(r.X, r.Y + r.Height / 2 + LogicalToDeviceUnits(4), r.Width, LogicalToDeviceUnits(18)), p.TextMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}
