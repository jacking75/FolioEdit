using FolioEdit.Core.Session;
using FolioEdit.Workspaces;

namespace FolioEdit.UI;

/// <summary>
/// Lays out the split tree of the active workspace. Dividers are not controls: they are the gaps
/// between pane hosts, painted and hit-tested here. Pane hosts are pooled and reused.
/// </summary>
internal sealed class SplitArea : Control
{
    private readonly IPaneOwner _owner;
    private Workspace? _ws;
    private readonly List<PaneHost> _hosts = [];
    private readonly List<Pane> _panes = [];
    private readonly List<(SplitBranch Branch, Rectangle Divider, Rectangle Area)> _dividers = [];
    private int _hot = -1;
    private int _drag = -1;

    public event Action? LayoutChangedByUser;

    public SplitArea(IPaneOwner owner)
    {
        _owner = owner;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public IReadOnlyList<PaneHost> Hosts => _hosts;

    public PaneHost? HostFor(Pane pane)
    {
        foreach (var h in _hosts) if (h.Pane == pane) return h;
        return null;
    }

    public void Bind(Workspace ws)
    {
        _ws = ws;
        ws.CollectPanes(_panes);
        var assigned = new PaneHost?[_panes.Count];
        var free = new List<PaneHost>();
        foreach (var h in _hosts)
        {
            int i = h.Pane is null ? -1 : _panes.IndexOf(h.Pane);
            if (i >= 0 && assigned[i] is null) assigned[i] = h; else free.Add(h);
        }
        _hosts.Clear();
        for (int i = 0; i < _panes.Count; i++)
        {
            var host = assigned[i];
            if (host is null)
            {
                if (free.Count > 0) { host = free[^1]; free.RemoveAt(free.Count - 1); }
                else { host = new PaneHost(_owner); Controls.Add(host); }
            }
            _hosts.Add(host);
        }
        foreach (var h in free)
        {
            h.Unbind();
            Controls.Remove(h);
            h.Dispose();
        }
        LayoutPanes();
        for (int i = 0; i < _panes.Count; i++)
        {
            _hosts[i].Bind(_panes[i]);
            _hosts[i].SetFocused(_panes[i] == ws.Focused);
        }
        Invalidate();
    }

    public void SaveStates()
    {
        foreach (var h in _hosts) h.SaveState();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        LayoutPanes();
    }

    private void LayoutPanes()
    {
        _dividers.Clear();
        if (_ws is null) return;
        LayoutNode(_ws.Root, ClientRectangle);
        Invalidate();
    }

    private void LayoutNode(SplitNode node, Rectangle r)
    {
        if (node is Pane p)
        {
            var host = HostFor(p) ?? (_hosts.Count == _panes.Count ? _hosts[_panes.IndexOf(p)] : null);
            host?.SetBounds(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));
            return;
        }
        var b = (SplitBranch)node;
        int d = LogicalToDeviceUnits(4);
        int min = LogicalToDeviceUnits(80);
        if (b.Orientation == SplitOrientation.Horizontal)
        {
            int avail = Math.Max(0, r.Width - d);
            int w1 = Clamp((int)Math.Round(avail * b.Ratio), min, avail - min, avail);
            var div = new Rectangle(r.X + w1, r.Y, d, r.Height);
            _dividers.Add((b, div, r));
            LayoutNode(b.First, new Rectangle(r.X, r.Y, w1, r.Height));
            LayoutNode(b.Second, new Rectangle(div.Right, r.Y, r.Right - div.Right, r.Height));
        }
        else
        {
            int avail = Math.Max(0, r.Height - d);
            int h1 = Clamp((int)Math.Round(avail * b.Ratio), min, avail - min, avail);
            var div = new Rectangle(r.X, r.Y + h1, r.Width, d);
            _dividers.Add((b, div, r));
            LayoutNode(b.First, new Rectangle(r.X, r.Y, r.Width, h1));
            LayoutNode(b.Second, new Rectangle(r.X, div.Bottom, r.Width, r.Bottom - div.Bottom));
        }
    }

    private static int Clamp(int v, int lo, int hi, int avail)
    {
        if (hi < lo) return avail / 2;
        return Math.Clamp(v, lo, hi);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        e.Graphics.Clear(p.Divider);
        int active = _drag >= 0 ? _drag : _hot;
        if (active >= 0 && active < _dividers.Count)
        {
            using var b = new SolidBrush(p.DividerHover);
            e.Graphics.FillRectangle(b, _dividers[active].Divider);
        }
    }

    private int HitDivider(Point pt)
    {
        int slack = LogicalToDeviceUnits(2);
        for (int i = _dividers.Count - 1; i >= 0; i--)
            if (Rectangle.Inflate(_dividers[i].Divider, slack, slack).Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag >= 0)
        {
            var (branch, div, area) = _dividers[_drag];
            double ratio = branch.Orientation == SplitOrientation.Horizontal
                ? (e.X - area.X - div.Width / 2.0) / Math.Max(1, area.Width - div.Width)
                : (e.Y - area.Y - div.Height / 2.0) / Math.Max(1, area.Height - div.Height);
            branch.Ratio = Math.Clamp(ratio, 0.05, 0.95);
            LayoutPanes();
            Update();
            return;
        }
        int hot = HitDivider(e.Location);
        if (hot != _hot)
        {
            _hot = hot;
            Invalidate();
        }
        Cursor = hot < 0 ? Cursors.Default
            : _dividers[hot].Branch.Orientation == SplitOrientation.Horizontal ? Cursors.SizeWE : Cursors.SizeNS;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _drag = HitDivider(e.Location);
        if (_drag >= 0) Capture = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag < 0) return;
        _drag = -1;
        Capture = false;
        Invalidate();
        LayoutChangedByUser?.Invoke();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_drag >= 0 || _hot < 0) return;
        _hot = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }
}
