namespace FolioEdit.UI;

/// <summary>Document explorer: open local documents, recent files, and the (future) Drive section.</summary>
internal sealed class ExplorerPanel : OwnerDrawControl
{
    internal enum RowKind { Section, Item, Placeholder, Folder }

    internal sealed class Row
    {
        public RowKind Kind;
        public string Text = "";
        public string? Glyph;
        public string? Path;
        public object? Tag;
        public bool Active;
        public bool Dirty;
        public bool Draft;
        public int Indent;
        public string? Tip;
        public Rectangle Bounds;
    }

    private List<Row> _rows = [];
    private string _footer = "";
    private bool _footerWarn;
    private int _hot = -1;
    private int _scroll;

    public event Action<Row>? ItemClicked;
    public event Action<Row, Point>? ItemContext;
    /// <summary>The user is dragging the right edge: the requested width in device pixels.</summary>
    public event Action<int>? WidthDragged;
    /// <summary>The user double-clicked the right edge.</summary>
    public event Action? WidthReset;

    private bool _gripHot;
    private bool _resizing;

    private bool OnGrip(Point pt) => pt.X >= Width - S(5);

    public ExplorerPanel()
    {
        Width = S(224);
    }

    public void SetRows(List<Row> rows)
    {
        _rows = rows;
        _hot = -1;
        PerformLayout();
        Invalidate();
    }

    public void SetFooter(string text, bool warn)
    {
        if (_footer == text && _footerWarn == warn) return;
        _footer = text;
        _footerWarn = warn;
        Invalidate();
    }

    private int HeaderHeight => S(46);
    private int FooterHeight => S(40);

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int y = HeaderHeight - _scroll;
        foreach (var r in _rows)
        {
            int h = r.Kind == RowKind.Section ? S(32) : S(32);
            r.Bounds = r.Kind == RowKind.Section
                ? new Rectangle(0, y, Width - 1, h)
                : new Rectangle(S(8) + r.Indent * S(14), y + S(1), Width - 1 - S(16) - r.Indent * S(14), h - S(2));
            y += h;
        }
    }

    private int ContentHeight
    {
        get
        {
            int h = 0;
            foreach (var _ in _rows) h += S(32);
            return h;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = P;
        g.Clear(p.SideBack);

        var clip = new Rectangle(0, HeaderHeight, Width, Math.Max(0, Height - HeaderHeight - FooterHeight));
        g.SetClip(clip);
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            var b = r.Bounds;
            if (b.Bottom < clip.Top || b.Top > clip.Bottom) continue;
            if (r.Kind == RowKind.Section)
            {
                int x = S(14);
                if (r.Glyph is not null)
                {
                    DrawGlyph(g, r.Glyph, F.GlyphSmall, new Rectangle(x, b.Y + S(6), S(16), b.Height - S(6)), p.SideSection);
                    x += S(22);
                }
                DrawText(g, r.Text, F.Bold, new Rectangle(x, b.Y + S(6), b.Right - x - S(8), b.Height - S(6)), p.SideSection);
                continue;
            }
            if (r.Active) FillRounded(g, b, S(5), p.SideActiveBack);
            else if (i == _hot && r.Kind == RowKind.Item) FillRounded(g, b, S(5), p.Hover);
            var color = r.Kind == RowKind.Placeholder ? p.Disabled : r.Active ? p.SideActiveText : p.Text;
            int ix = b.X + S(10);
            if (r.Kind == RowKind.Item)
            {
                DrawKindBadge(g, new Rectangle(ix, b.Y + (b.Height - S(19)) / 2, S(24), S(19)), r.Path ?? r.Text, F.Mono);
                ix += S(24) + S(9);
            }
            else if (r.Kind == RowKind.Folder && r.Glyph is not null)
            {
                DrawGlyph(g, r.Glyph, F.GlyphSmall, new Rectangle(ix, b.Y, S(16), b.Height), p.SideSection);
                ix += S(22);
            }
            int right = b.Right - S(8);
            if (r.Dirty)
            {
                DrawText(g, "●", F.Small, new Rectangle(right - S(10), b.Y, S(12), b.Height), p.Dirty);
                right -= S(14);
            }
            if (r.Draft)
            {
                int w = MeasureText("초안", F.Small) + S(8);
                var tag = new Rectangle(right - w, b.Y + (b.Height - S(17)) / 2, w, S(17));
                FillRounded(g, tag, S(4), p.TagBack);
                TextRenderer.DrawText(g, "초안", F.Small, tag, p.TagText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                right = tag.Left - S(6);
            }
            DrawText(g, r.Text, r.Active ? F.Bold : F.Regular, new Rectangle(ix, b.Y, Math.Max(0, right - ix), b.Height), color);
        }
        g.ResetClip();

        Fill(g, new Rectangle(0, 0, Width, HeaderHeight), p.SideBack);
        DrawText(g, "문서 탐색기", F.Bold, new Rectangle(S(16), 0, Width - S(50), HeaderHeight), p.Text);
        DrawGlyph(g, Glyphs.Document, F.GlyphSmall, new Rectangle(Width - S(36), 0, S(20), HeaderHeight), p.TextMuted);

        int fy = Height - FooterHeight;
        Fill(g, new Rectangle(0, fy, Width, FooterHeight), p.SideBack);
        Line(g, p.ToolbarBorder, 0, fy, Width, fy);
        var fc = _footerWarn ? p.StatusWarn : p.SideFootText;
        DrawGlyph(g, Glyphs.History, F.GlyphSmall, new Rectangle(S(14), fy, S(16), FooterHeight), fc);
        DrawText(g, _footer, F.Small, new Rectangle(S(36), fy, Width - S(44), FooterHeight), fc);

        if (_gripHot || _resizing)
            Fill(g, new Rectangle(Width - S(3), 0, S(3), Height), p.DividerHover);
        else
            Line(g, p.SideBorder, Width - 1, 0, Width - 1, Height);
    }

    private int HitTest(Point pt)
    {
        if (pt.Y < HeaderHeight || pt.Y > Height - FooterHeight) return -1;
        for (int i = 0; i < _rows.Count; i++)
            if (_rows[i].Kind != RowKind.Section && _rows[i].Bounds.Contains(pt)) return i;
        return -1;
    }

    private void SetGripHot(bool hot)
    {
        if (_gripHot == hot) return;
        _gripHot = hot;
        Cursor = hot ? Cursors.SizeWE : Cursors.Default;
        Invalidate(new Rectangle(Width - S(4), 0, S(4), Height));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !OnGrip(e.Location)) return;
        _resizing = true;
        Capture = true;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && OnGrip(e.Location)) WidthReset?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_resizing)
        {
            WidthDragged?.Invoke(e.X + 1);
            return;
        }
        SetGripHot(OnGrip(e.Location));
        int hot = _gripHot ? -1 : HitTest(e.Location);
        if (hot == _hot) return;
        _hot = hot;
        Invalidate();
        SetTip(hot >= 0 ? _rows[hot].Tip ?? _rows[hot].Path ?? _rows[hot].Text : null);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_resizing) SetGripHot(false);
        if (_hot < 0) return;
        _hot = -1;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_resizing)
        {
            _resizing = false;
            Capture = false;
            SetGripHot(OnGrip(e.Location));
            Invalidate();
            return;
        }
        if (OnGrip(e.Location)) return;
        int i = HitTest(e.Location);
        if (i < 0 || _rows[i].Kind != RowKind.Item) return;
        if (e.Button == MouseButtons.Left) ItemClicked?.Invoke(_rows[i]);
        else if (e.Button == MouseButtons.Right) ItemContext?.Invoke(_rows[i], PointToScreen(e.Location));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int max = Math.Max(0, ContentHeight - (Height - HeaderHeight - FooterHeight));
        int next = Math.Clamp(_scroll - e.Delta / 3, 0, max);
        if (next == _scroll) return;
        _scroll = next;
        PerformLayout();
        Invalidate();
    }
}
