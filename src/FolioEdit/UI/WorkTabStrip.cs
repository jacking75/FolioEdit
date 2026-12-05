using FolioEdit.Workspaces;

namespace FolioEdit.UI;

/// <summary>Top-level work tabs ("문서 작업실", "리뷰 메모", ...) with pane-count badges.</summary>
internal sealed class WorkTabStrip : OwnerDrawControl
{
    private IReadOnlyList<Workspace> _items = [];
    private int _active;
    private readonly List<Rectangle> _bounds = [];
    private Rectangle _add;
    private int _hot = -2; // -1 = add button
    private int _scroll;

    public event Action<int>? Selected;
    public event Action? AddRequested;
    public event Action<int>? RenameRequested;
    public event Action<int>? CloseRequested;
    public event Action<int, Point>? ContextRequested;

    public WorkTabStrip()
    {
        Height = S(40);
    }

    public void SetItems(IReadOnlyList<Workspace> items, int active)
    {
        _items = items;
        _active = active;
        PerformLayout();
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Height = S(40);
        _bounds.Clear();
        int x = -_scroll;
        for (int i = 0; i < _items.Count; i++)
        {
            int w = S(16) + S(15) + S(8) + MeasureText(_items[i].Name, F.Regular) + S(8) + BadgeWidth(i) + S(16);
            _bounds.Add(new Rectangle(x, 0, w, Height - 1));
            x += w;
        }
        int size = S(30);
        _add = new Rectangle(x + S(4), (Height - size) / 2, size, size);
        int total = x + _scroll + S(40);
        if (total <= Width && _scroll != 0) { _scroll = 0; PerformLayout(); }
    }

    private int BadgeWidth(int i) => MeasureText(_items[i].PaneCount.ToString(), F.Mono) + S(10);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = P;
        g.Clear(p.WorkBack);
        Line(g, p.WorkBorder, 0, Height - 1, Width, Height - 1);
        for (int i = 0; i < _bounds.Count; i++)
        {
            var r = _bounds[i];
            if (r.Right < 0 || r.Left > Width) continue;
            bool chosen = i == _active;
            if (chosen)
            {
                Fill(g, new Rectangle(r.X, 0, r.Width, Height), p.WorkTabChosenBack);
                Fill(g, new Rectangle(r.X, 0, r.Width, S(3)), p.WorkTabBar);
            }
            else if (i == _hot)
            {
                Fill(g, r, p.Hover);
            }
            Line(g, p.WorkTabBorder, r.Right - 1, 0, r.Right - 1, Height - 1);
            var color = chosen ? p.WorkTabChosenText : p.WorkTabText;
            int x = r.X + S(16);
            DrawGlyph(g, Glyphs.Grid, F.GlyphSmall, new Rectangle(x, 0, S(15), Height), color);
            x += S(15) + S(8);
            int tw = MeasureText(_items[i].Name, F.Regular);
            DrawText(g, _items[i].Name, chosen ? F.Bold : F.Regular, new Rectangle(x, 0, tw + S(4), Height), color);
            x += tw + S(8);
            int bw = BadgeWidth(i), bh = S(17);
            var badge = new Rectangle(x, (Height - bh) / 2, bw, bh);
            FillRounded(g, badge, S(4), p.TagBorder);
            FillRounded(g, Rectangle.Inflate(badge, -1, -1), S(3), p.TagBack);
            TextRenderer.DrawText(g, _items[i].PaneCount.ToString(), F.Mono, badge, p.TagText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        if (_hot == -1) FillRounded(g, _add, S(5), p.Hover);
        DrawGlyph(g, Glyphs.Add, F.GlyphSmall, _add, p.Text);
    }

    private int HitTest(Point pt)
    {
        if (_add.Contains(pt)) return -1;
        for (int i = 0; i < _bounds.Count; i++) if (_bounds[i].Contains(pt)) return i;
        return -2;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hot = HitTest(e.Location);
        if (hot == _hot) return;
        _hot = hot;
        Invalidate();
        SetTip(hot == -1 ? "새 작업 탭" : hot >= 0 ? _items[hot].Name + " · 두 번 클릭해 이름 변경" : null);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hot = -2;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int i = HitTest(e.Location);
        if (e.Button == MouseButtons.Left)
        {
            if (i == -1) AddRequested?.Invoke();
            else if (i >= 0) Selected?.Invoke(i);
        }
        else if (e.Button == MouseButtons.Middle && i >= 0) CloseRequested?.Invoke(i);
        else if (e.Button == MouseButtons.Right && i >= 0) ContextRequested?.Invoke(i, PointToScreen(e.Location));
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int i = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0) RenameRequested?.Invoke(i);
        else if (e.Button == MouseButtons.Left && i == -2) AddRequested?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int total = _add.Right + _scroll + S(8);
        int max = Math.Max(0, total - Width);
        _scroll = Math.Clamp(_scroll - e.Delta / 2, 0, max);
        PerformLayout();
        Invalidate();
    }
}
