using System.Drawing.Drawing2D;

namespace FolioEdit.UI;

/// <summary>Base for the light owner-drawn chrome: one window per strip, no child controls per item.</summary>
internal abstract class OwnerDrawControl : Control
{
    private static ToolTip? s_tip;
    private string? _tipText;

    protected OwnerDrawControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected static Palette P => Theme.Current;
    protected UiFonts F => UiFonts.For(DeviceDpi);
    protected int S(int logical) => LogicalToDeviceUnits(logical);

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        PerformLayout();
        Invalidate();
    }

    protected void SetTip(string? text)
    {
        if (_tipText == text) return;
        _tipText = text;
        if (text is null && s_tip is null) return;
        s_tip ??= new ToolTip { InitialDelay = 600, ReshowDelay = 200, ShowAlways = false };
        s_tip.SetToolTip(this, text);
    }

    protected static int MeasureText(string text, Font font)
        => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

    protected static void DrawText(Graphics g, string text, Font font, Rectangle r, Color color,
        TextFormatFlags extra = TextFormatFlags.Left)
        => TextRenderer.DrawText(g, text, font, r, color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | extra);

    protected static void DrawGlyph(Graphics g, string glyph, Font font, Rectangle r, Color color)
        => TextRenderer.DrawText(g, glyph, font, r, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

    protected static void FillRounded(Graphics g, Rectangle r, int radius, Color color)
    {
        if (radius <= 0) { using var b0 = new SolidBrush(color); g.FillRectangle(b0, r); return; }
        using var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(color);
        g.FillPath(b, path);
        g.SmoothingMode = old;
    }

    protected static void Fill(Graphics g, Rectangle r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    protected static void Line(Graphics g, Color c, int x1, int y1, int x2, int y2)
    {
        using var p = new Pen(c);
        g.DrawLine(p, x1, y1, x2, y2);
    }

    /// <summary>File kind badge ("M↓", "&lt;&gt;", "Tt") as in the mockup.</summary>
    protected static void DrawKindBadge(Graphics g, Rectangle r, string? path, Font font)
    {
        var p = P;
        string label; Color back, fore;
        string ext = path is null ? "" : Path.GetExtension(path);
        if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
        { label = "M↓"; back = p.KindMdBack; fore = p.KindMdText; }
        else if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        { label = "<>"; back = p.KindHtmlBack; fore = p.KindHtmlText; }
        else
        { label = "Tt"; back = p.KindTxtBack; fore = p.KindTxtText; }
        FillRounded(g, r, 3, back);
        TextRenderer.DrawText(g, label, font, r, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
}
