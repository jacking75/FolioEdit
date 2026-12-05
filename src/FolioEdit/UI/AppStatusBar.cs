namespace FolioEdit.UI;

internal enum StatusSegment { None, State, Language, Encoding, LineEnding, Wrap }

internal sealed class AppStatusBar : OwnerDrawControl
{
    private string _state = "";
    private bool _warn;
    private bool _stateClickable;
    private string? _notice;
    private string _location = "";
    private string _position = "";
    private string _language = "";
    private string _encoding = "";
    private bool _encodingWarn;
    private string _eol = "";
    private string _wrap = "";
    private readonly System.Windows.Forms.Timer _noticeTimer = new() { Interval = 4000 };
    private readonly (StatusSegment Kind, Rectangle Rect)[] _hits = new (StatusSegment, Rectangle)[5];
    private int _hitCount;
    private StatusSegment _hover;

    /// <summary>A clickable segment was clicked; the point is the segment's top-left in screen coordinates.</summary>
    public event Action<StatusSegment, Point>? SegmentClicked;

    public AppStatusBar()
    {
        Height = S(26);
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _notice = null;
            Invalidate();
        };
    }

    public void SetState(string text, bool warn, bool clickable = false)
    {
        if (_state == text && _warn == warn && _stateClickable == clickable) return;
        _state = text;
        _warn = warn;
        _stateClickable = clickable;
        Invalidate();
    }

    /// <summary>Shows a transient message in place of the save state (one-shot timer, no polling).</summary>
    public void ShowNotice(string text)
    {
        _notice = text;
        _noticeTimer.Stop();
        _noticeTimer.Start();
        Invalidate();
    }

    public void SetDocumentInfo(string location, string position, string language, string encoding, bool encodingWarn, string eol, string wrap)
    {
        if (_location == location && _position == position && _language == language && _encoding == encoding
            && _encodingWarn == encodingWarn && _eol == eol && _wrap == wrap) return;
        _location = location;
        _position = position;
        _language = language;
        _encoding = encoding;
        _encodingWarn = encodingWarn;
        _eol = eol;
        _wrap = wrap;
        Invalidate();
    }

    public void SetPosition(string position)
    {
        if (_position == position) return;
        _position = position;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Height = S(26);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = P;
        var font = F.Small;
        g.Clear(p.StatusBack);
        Line(g, p.StatusBorder, 0, 0, Width, 0);
        _hitCount = 0;
        int gap = S(14);
        int right = Width - S(12);
        right = Segment(g, StatusSegment.Wrap, _wrap, right, font, p.StatusText, gap);
        right = Segment(g, StatusSegment.LineEnding, _eol, right, font, p.StatusText, gap);
        right = Segment(g, StatusSegment.Encoding, _encoding, right, font, _encodingWarn ? p.StatusWarn : p.StatusText, gap);
        right = Segment(g, StatusSegment.Language, _language, right, font, p.StatusText, gap);
        right = Segment(g, StatusSegment.None, _position, right, font, p.StatusText, gap);
        int left = S(12);
        if (_location.Length > 0)
        {
            int max = Math.Max(0, Math.Min(MeasureText(_location, font), (int)(Width * 0.34)));
            int lx = Math.Max(left + Width / 4, right - max);
            DrawText(g, _location, font, new Rectangle(lx, 0, right - lx, Height), p.StatusText);
            right = lx - gap;
        }
        string state = _notice ?? _state;
        var color = _notice is not null ? p.Text : _warn ? p.StatusWarn : p.StatusLamp;
        var stateRect = new Rectangle(left, 0, Math.Max(0, right - left), Height);
        if (_notice is null && _stateClickable)
        {
            int w = Math.Min(stateRect.Width, MeasureText("●  " + state, font) + S(8));
            var r = new Rectangle(left - S(4), S(3), w, Height - S(6));
            if (_hover == StatusSegment.State) Fill(g, p.Hover, r);
            _hits[_hitCount++] = (StatusSegment.State, r);
        }
        DrawText(g, "●  " + state, font, stateRect, color);
    }

    private int Segment(Graphics g, StatusSegment kind, string text, int right, Font font, Color color, int gap)
    {
        if (text.Length == 0) return right;
        int w = MeasureText(text, font);
        if (kind != StatusSegment.None)
        {
            var r = new Rectangle(right - w - S(5), S(3), w + S(10), Height - S(6));
            if (_hover == kind) Fill(g, P.Hover, r);
            _hits[_hitCount++] = (kind, r);
        }
        DrawText(g, text, font, new Rectangle(right - w, 0, w + 2, Height), color);
        return right - w - gap;
    }

    private static void Fill(Graphics g, Color c, Rectangle r)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    private StatusSegment HitTest(Point pt)
    {
        for (int i = 0; i < _hitCount; i++)
            if (_hits[i].Rect.Contains(pt)) return _hits[i].Kind;
        return StatusSegment.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var h = HitTest(e.Location);
        Cursor = h == StatusSegment.None ? Cursors.Default : Cursors.Hand;
        if (h == _hover) return;
        _hover = h;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == StatusSegment.None) return;
        _hover = StatusSegment.None;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        for (int i = 0; i < _hitCount; i++)
        {
            if (!_hits[i].Rect.Contains(e.Location)) continue;
            SegmentClicked?.Invoke(_hits[i].Kind, PointToScreen(new Point(_hits[i].Rect.Left, 0)));
            return;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _noticeTimer.Dispose();
        base.Dispose(disposing);
    }
}
