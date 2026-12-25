using FolioEdit.Core.Session;
using FolioEdit.Workspaces;

namespace FolioEdit.UI;

/// <summary>Document tabs of one pane plus the mode subheader, drawn in a single control.</summary>
internal sealed class DocTabStrip : OwnerDrawControl
{
    private Pane? _pane;
    private bool _focused;
    private readonly List<Rectangle> _bounds = [];
    private Rectangle _add, _close;
    private int _hot = -3; // -1 add, -2 close
    private int _scroll;

    public event Action<int>? TabClicked;
    public event Action<int>? TabCloseRequested;
    public event Action<int, Point>? TabContext;
    public event Action<Point>? AddClicked;
    public event Action? CloseClicked;
    public event Action? Activated;
    public event Action? TogglePreview;

    private Rectangle ModeButton => _pane?.Active?.Doc.PreviewMode is null ? Rectangle.Empty
        : new Rectangle(Width - S(85), TabsHeight + S(2), S(78), SubHeight - S(4));

    public int TabsHeight => S(34);
    public int SubHeight => S(25);

    public DocTabStrip()
    {
        Height = TabsHeight + SubHeight;
    }

    public Pane? Pane
    {
        get => _pane;
        set { _pane = value; _scroll = 0; UpdateTabs(); }
    }

    public bool PaneFocused
    {
        get => _focused;
        set { if (_focused == value) return; _focused = value; Invalidate(); }
    }

    public void UpdateTabs()
    {
        PerformLayout();
        Invalidate();
    }

    private int TabWidth(TabEntry t)
    {
        int w = S(10) + S(13) + S(6) + Math.Min(MeasureText(t.Doc.DisplayName, F.Small), S(130)) + S(10);
        if (t.Doc.IsDirty) w += S(12);
        return w;
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Height = TabsHeight + SubHeight;
        int btn = S(26);
        _close = new Rectangle(Width - btn - S(4), (TabsHeight - btn) / 2, btn, btn);
        _add = new Rectangle(_close.X - btn - S(2), _close.Y, btn, btn);
        _bounds.Clear();
        if (_pane is null) return;
        int area = Math.Max(0, _add.X - S(4));
        int total = 0;
        foreach (var t in _pane.Tabs) total += TabWidth(t);
        // Keep the active tab visible.
        int x = 0, activeLeft = 0, activeRight = 0;
        for (int i = 0; i < _pane.Tabs.Count; i++)
        {
            int w = TabWidth(_pane.Tabs[i]);
            if (i == _pane.ActiveIndex) { activeLeft = x; activeRight = x + w; }
            x += w;
        }
        if (activeRight - _scroll > area) _scroll = activeRight - area;
        if (activeLeft < _scroll) _scroll = activeLeft;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, total - area));
        x = -_scroll;
        foreach (var t in _pane.Tabs)
        {
            int w = TabWidth(t);
            _bounds.Add(new Rectangle(x, 0, w, TabsHeight));
            x += w;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = P;
        Fill(g, new Rectangle(0, 0, Width, TabsHeight), p.PaneHeadBack);
        Line(g, p.PaneHeadBorder, 0, TabsHeight - 1, Width, TabsHeight - 1);
        var active = _pane?.Active;

        if (_pane is not null)
        {
            g.SetClip(new Rectangle(0, 0, Math.Max(0, _add.X - S(4)), TabsHeight));
            for (int i = 0; i < _bounds.Count; i++)
            {
                var r = _bounds[i];
                var t = _pane.Tabs[i];
                bool sel = i == _pane.ActiveIndex;
                if (sel)
                {
                    Fill(g, new Rectangle(r.X, 0, r.Width, TabsHeight), p.PaneTabSelBack);
                    Fill(g, new Rectangle(r.X, TabsHeight - S(2), r.Width, S(2)), _focused ? p.PaneTabUnderlineFocused : p.PaneTabUnderline);
                }
                else if (i == _hot)
                {
                    Fill(g, new Rectangle(r.X, 0, r.Width, TabsHeight - 1), p.Hover);
                }
                Line(g, p.PaneTabBorder, r.Right - 1, 0, r.Right - 1, TabsHeight - 1);
                var color = sel ? p.PaneTabSelText : p.PaneTabText;
                int x = r.X + S(10);
                DrawGlyph(g, t.Mode == TabMode.Edit ? Glyphs.Document : Glyphs.Preview, F.GlyphSmall, new Rectangle(x, 0, S(13), TabsHeight), color);
                x += S(13) + S(6);
                int right = r.Right - S(10) - (t.Doc.IsDirty ? S(12) : 0);
                DrawText(g, t.Doc.DisplayName, F.Small, new Rectangle(x, 0, Math.Max(0, right - x), TabsHeight), color);
                if (t.Doc.IsDirty)
                    DrawText(g, "●", F.Small, new Rectangle(r.Right - S(10) - S(10), 0, S(12), TabsHeight), p.Dirty);
            }
            g.ResetClip();
        }

        if (_hot == -1) FillRounded(g, _add, S(5), p.Hover);
        if (_hot == -2) FillRounded(g, _close, S(5), p.Hover);
        DrawGlyph(g, Glyphs.Add, F.GlyphSmall, _add, p.Text);
        DrawGlyph(g, Glyphs.Close, F.GlyphSmall, _close, active is null ? p.Disabled : p.Text);

        // Mode subheader
        var sub = new Rectangle(0, TabsHeight, Width, SubHeight);
        bool raw = active is { Mode: TabMode.Edit };
        Fill(g, sub, raw ? p.SubRawBack : p.SubBack);
        Line(g, raw ? p.SubRawBorder : p.SubBorder, 0, sub.Bottom - 1, Width, sub.Bottom - 1);
        if (active is null) return;
        var sc = raw ? p.SubRawText : p.SubText;
        string mode = active.Mode switch
        {
            TabMode.Preview => "Markdown 미리보기",
            TabMode.Html => "HTML 뷰어",
            _ => active.Doc.IsHtml ? "HTML 원문" : active.Doc.IsMarkdown ? "Markdown 원문" : "텍스트 편집",
        };
        string tail = active.Mode == TabMode.Edit
            ? active.Doc.Format.EncodingLabel + (active.Doc.EncodingAmbiguous ? " (추정)" : "")
            : "읽기 전용";
        int sx = S(13);
        DrawGlyph(g, active.Mode == TabMode.Edit ? Glyphs.Edit : Glyphs.Preview, F.GlyphSmall, new Rectangle(sx, sub.Y, S(13), sub.Height), sc);
        sx += S(20);
        var button = ModeButton;
        int textRight = button.IsEmpty ? Width : button.Left;
        int tw = MeasureText(tail, F.Mono);
        if (textRight > sx + tw + S(124))
        {
            DrawText(g, tail, F.Mono, new Rectangle(textRight - tw - S(13), sub.Y, tw + S(2), sub.Height), sc);
            textRight -= tw + S(13);
        }
        DrawText(g, mode, F.Small, new Rectangle(sx, sub.Y, Math.Max(0, textRight - sx - S(8)), sub.Height), sc);
        if (!button.IsEmpty)
        {
            FillRounded(g, button, S(4), _hot == -4 ? p.Hover : p.PaneTabSelBack);
            DrawText(g, raw ? "미리보기" : "원문 편집", F.Small, button, p.PaneTabSelText, TextFormatFlags.HorizontalCenter);
        }
    }

    private int HitTest(Point pt)
    {
        if (pt.Y >= TabsHeight) return ModeButton.Contains(pt) ? -4 : -3;
        if (_add.Contains(pt)) return -1;
        if (_close.Contains(pt)) return -2;
        if (pt.X >= _add.X - S(4)) return -3;
        for (int i = 0; i < _bounds.Count; i++) if (_bounds[i].Contains(pt)) return i;
        return -3;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hot = HitTest(e.Location);
        if (hot == _hot) return;
        _hot = hot;
        Invalidate();
        SetTip(hot switch
        {
            -1 => "이 분할에 문서 추가",
            -2 => "현재 문서 탭 닫기 (Ctrl+W)",
            >= 0 when _pane is not null && hot < _pane.Tabs.Count => _pane.Tabs[hot].Doc.Path ?? _pane.Tabs[hot].Doc.DisplayName,
            _ => null,
        });
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hot == -3) return;
        _hot = -3;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Activated?.Invoke();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int i = HitTest(e.Location);
        switch (e.Button)
        {
            case MouseButtons.Left when i == -4:
                TogglePreview?.Invoke();
                break;
            case MouseButtons.Left when i == -1:
                AddClicked?.Invoke(PointToScreen(new Point(_add.Left, _add.Bottom + S(2))));
                break;
            case MouseButtons.Left when i == -2:
                CloseClicked?.Invoke();
                break;
            case MouseButtons.Left when i >= 0:
                TabClicked?.Invoke(i);
                break;
            case MouseButtons.Middle when i >= 0:
                TabCloseRequested?.Invoke(i);
                break;
            case MouseButtons.Right when i >= 0:
                TabContext?.Invoke(i, PointToScreen(e.Location));
                break;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scroll = Math.Max(0, _scroll - e.Delta / 2);
        // Layout clamps the offset; the active tab is kept visible only on structural changes.
        int keep = _scroll;
        _bounds.Clear();
        if (_pane is null) return;
        int total = 0;
        foreach (var t in _pane.Tabs) total += TabWidth(t);
        _scroll = Math.Clamp(keep, 0, Math.Max(0, total - Math.Max(0, _add.X - S(4))));
        int x = -_scroll;
        foreach (var t in _pane.Tabs)
        {
            int w = TabWidth(t);
            _bounds.Add(new Rectangle(x, 0, w, TabsHeight));
            x += w;
        }
        Invalidate();
    }
}
