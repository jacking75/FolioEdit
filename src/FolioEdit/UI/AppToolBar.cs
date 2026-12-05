namespace FolioEdit.UI;

internal sealed class AppToolBar : OwnerDrawControl
{
    internal sealed class Item
    {
        public string Text = "";
        public string Glyph = "";
        public bool ShowText = true;
        public bool Enabled = true;
        public string? Tip;
        public Action<Item>? Click;
        public Action<Item>? DropDown;
        public bool Separator;
        public bool Spring;
        public Rectangle Bounds;
        public Rectangle DropBounds;
    }

    private readonly List<Item> _items = [];
    private int _hot = -1;
    private bool _hotDrop;

    public AppToolBar()
    {
        Height = S(46);
    }

    public Item Add(string text, string glyph, Action<Item> click, bool showText = true, string? tip = null)
    {
        var item = new Item { Text = text, Glyph = glyph, Click = click, ShowText = showText, Tip = tip ?? text };
        _items.Add(item);
        return item;
    }

    public void AddSeparator() => _items.Add(new Item { Separator = true });
    public void AddSpring() => _items.Add(new Item { Spring = true });

    public void SetEnabled(Item item, bool enabled)
    {
        if (item.Enabled == enabled) return;
        item.Enabled = enabled;
        Invalidate(item.Bounds);
    }

    /// <summary>Screen-space point below an item, for dropdown menus.</summary>
    public Point MenuPoint(Item item) => PointToScreen(new Point(item.Bounds.Left, item.Bounds.Bottom + S(2)));

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Height = S(46);
        int pad = S(9), glyph = S(17), gap = S(7), h = S(31), drop = S(16);
        int y = (Height - h) / 2;
        int springIndex = -1, widthSum = S(11) * 2;
        Span<int> widths = _items.Count <= 64 ? stackalloc int[_items.Count] : new int[_items.Count];
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            int w;
            if (it.Separator) w = S(11);
            else if (it.Spring) { w = 0; springIndex = i; }
            else
            {
                w = it.ShowText ? pad * 2 + glyph + gap + MeasureText(it.Text, F.Regular) : S(32);
                if (it.DropDown is not null) w += drop;
            }
            widths[i] = w;
            widthSum += w + S(3);
        }
        int spring = Math.Max(0, Width - widthSum);
        int x = S(11);
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            int w = i == springIndex ? spring : widths[i];
            it.Bounds = new Rectangle(x, y, w, h);
            it.DropBounds = it.DropDown is not null ? new Rectangle(x + w - drop, y, drop, h) : Rectangle.Empty;
            x += w + S(3);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = P;
        g.Clear(p.ToolbarBack);
        Line(g, p.ToolbarBorder, 0, Height - 1, Width, Height - 1);
        int glyph = S(17);
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Spring) continue;
            if (it.Separator)
            {
                int cx = it.Bounds.X + it.Bounds.Width / 2;
                Line(g, p.ToolbarBorder, cx, it.Bounds.Y + S(6), cx, it.Bounds.Bottom - S(6));
                continue;
            }
            if (i == _hot && it.Enabled)
            {
                FillRounded(g, it.Bounds, S(5), p.Hover);
                if (it.DropDown is not null)
                    Line(g, p.ToolbarBorder, it.DropBounds.X, it.Bounds.Y + S(6), it.DropBounds.X, it.Bounds.Bottom - S(6));
            }
            var color = it.Enabled ? p.Text : p.Disabled;
            if (it.ShowText)
            {
                var gr = new Rectangle(it.Bounds.X + S(9), it.Bounds.Y, glyph, it.Bounds.Height);
                DrawGlyph(g, it.Glyph, F.Glyph, gr, it.Glyph == Glyphs.Cloud && it.Enabled ? p.Accent : color);
                int tx = gr.Right + S(7);
                int tr = it.DropDown is not null ? it.DropBounds.X : it.Bounds.Right;
                DrawText(g, it.Text, F.Regular, new Rectangle(tx, it.Bounds.Y, tr - tx, it.Bounds.Height), color);
            }
            else
            {
                DrawGlyph(g, it.Glyph, F.Glyph, it.Bounds, color);
            }
            if (it.DropDown is not null)
                DrawGlyph(g, Glyphs.ChevronDown, F.GlyphSmall, it.DropBounds, color);
        }
    }

    private int HitTest(Point pt, out bool drop)
    {
        drop = false;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Separator || it.Spring || !it.Bounds.Contains(pt)) continue;
            drop = it.DropBounds.Contains(pt);
            return i;
        }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hot = HitTest(e.Location, out bool drop);
        if (hot == _hot && drop == _hotDrop) return;
        _hot = hot;
        _hotDrop = drop;
        Invalidate();
        SetTip(hot >= 0 ? _items[hot].Tip : null);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hot < 0) return;
        _hot = -1;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        int i = HitTest(e.Location, out bool drop);
        if (i < 0) return;
        var it = _items[i];
        if (!it.Enabled) return;
        if (drop && it.DropDown is not null) it.DropDown(it);
        else it.Click?.Invoke(it);
    }
}
