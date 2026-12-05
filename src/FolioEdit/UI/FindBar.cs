using FolioEdit.Core.Text;

namespace FolioEdit.UI;

internal enum FindBarMode { Find, Replace, GoTo }

/// <summary>
/// Non-modal find/replace/go-to bar docked above the status bar. Created on first use; holds no
/// state beyond its text boxes.
/// </summary>
internal sealed class FindBar : Control
{
    private readonly TextBox _find = new() { BorderStyle = BorderStyle.FixedSingle };
    private readonly TextBox _replace = new() { BorderStyle = BorderStyle.FixedSingle };
    private readonly CheckBox _case = Toggle("Aa", "대소문자 구분");
    private readonly CheckBox _word = Toggle("단어", "단어 단위");
    private readonly CheckBox _regex = Toggle(".*", "정규식");
    private readonly Button _prev = Flat("이전", "이전 찾기 (Shift+F3)");
    private readonly Button _next = Flat("다음", "다음 찾기 (F3)");
    private readonly ComboBox _scope = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
    private readonly Button _replaceOne = Flat("바꾸기", "바꾸기");
    private readonly Button _replaceAll = Flat("모두 바꾸기", "모두 바꾸기 (Ctrl+Alt+Enter, 한 번에 실행 취소)");
    private readonly Button _go = Flat("이동", "줄로 이동");
    private readonly Button _close = Flat("✕", "닫기 (Esc)");
    private readonly Label _caption = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _message = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private static readonly ToolTip s_tips = new();

    public FindBarMode Mode { get; private set; }

    public event Action<bool>? FindRequested;          // forward?
    public event Action? QueryEdited;
    public event Action? ReplaceRequested;
    public event Action? ReplaceAllRequested;
    public event Action<string>? GoToRequested;
    public event Action? CloseRequested;

    public FindBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        _scope.Items.AddRange(["현재 문서", "열린 문서"]);
        _scope.SelectedIndex = 0;
        Controls.AddRange([_caption, _find, _case, _word, _regex, _prev, _next, _scope, _replace, _replaceOne, _replaceAll, _go, _message, _close]);
        _find.KeyDown += OnFindKey;
        _replace.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (e.Control && e.Alt) ReplaceAllRequested?.Invoke();
            else ReplaceRequested?.Invoke();
        };
        _find.TextChanged += (_, _) => { if (Mode != FindBarMode.GoTo) QueryEdited?.Invoke(); };
        _case.CheckedChanged += (_, _) => QueryEdited?.Invoke();
        _word.CheckedChanged += (_, _) => QueryEdited?.Invoke();
        _regex.CheckedChanged += (_, _) => { _word.Enabled = !_regex.Checked; QueryEdited?.Invoke(); };
        _prev.Click += (_, _) => FindRequested?.Invoke(false);
        _next.Click += (_, _) => FindRequested?.Invoke(true);
        _replaceOne.Click += (_, _) => ReplaceRequested?.Invoke();
        _replaceAll.Click += (_, _) => ReplaceAllRequested?.Invoke();
        _go.Click += (_, _) => GoToRequested?.Invoke(_find.Text);
        _close.Click += (_, _) => CloseRequested?.Invoke();
        ApplyTheme();
    }

    private static CheckBox Toggle(string text, string tip)
    {
        var c = new CheckBox { Text = text, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false };
        s_tips.SetToolTip(c, tip);
        return c;
    }

    private static Button Flat(string text, string tip)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, AutoSize = false, UseVisualStyleBackColor = false };
        s_tips.SetToolTip(b, tip);
        return b;
    }

    public SearchQuery GetQuery() => new(_find.Text, _case.Checked, _word.Checked, _regex.Checked);
    public string Replacement => _replace.Text;
    public SearchScope Scope => _scope.SelectedIndex == 1 ? SearchScope.OpenDocuments : SearchScope.CurrentDocument;
    public bool FindHasFocus => _find.Focused;

    public int PreferredHeight => LogicalToDeviceUnits(Mode == FindBarMode.Replace ? 66 : 36);

    public void Open(FindBarMode mode, string? initial, string? hint = null)
    {
        bool modeChanged = Mode != mode;
        if (Mode == FindBarMode.GoTo && mode != FindBarMode.GoTo) _find.Text = _lastQuery;
        if (mode == FindBarMode.GoTo && Mode != FindBarMode.GoTo) { _lastQuery = _find.Text; _find.Text = ""; }
        Mode = mode;
        if (initial is not null && mode != FindBarMode.GoTo) _find.Text = initial;
        _caption.Text = mode == FindBarMode.GoTo ? "줄 이동" : "찾기";
        bool search = mode != FindBarMode.GoTo;
        foreach (Control c in new Control[] { _case, _word, _regex, _prev, _next, _scope }) c.Visible = search;
        _replace.Visible = _replaceOne.Visible = _replaceAll.Visible = mode == FindBarMode.Replace;
        _go.Visible = mode == FindBarMode.GoTo;
        SetMessage(hint ?? "", false);
        Visible = true;
        if (modeChanged) PerformLayout();
        _find.Focus();
        _find.SelectAll();
    }

    private string _lastQuery = "";

    public void FocusReplace() => _replace.Focus();

    public void SetMessage(string text, bool error)
    {
        _message.Text = text;
        _message.ForeColor = error ? Theme.Current.StatusWarn : Theme.Current.TextMuted;
    }

    private void OnFindKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter) return;
        e.SuppressKeyPress = true;
        if (Mode == FindBarMode.GoTo) GoToRequested?.Invoke(_find.Text);
        else FindRequested?.Invoke(!e.Shift);
    }

    public void ApplyTheme()
    {
        var p = Theme.Current;
        BackColor = p.ToolbarBack;
        foreach (Control c in Controls)
        {
            c.ForeColor = p.Text;
            switch (c)
            {
                case TextBox t: t.BackColor = p.Paper; t.ForeColor = p.PaperText; break;
                case ButtonBase b:
                    b.BackColor = p.ToolbarBack;
                    b.FlatAppearance.BorderColor = p.ToolbarBorder;
                    b.FlatAppearance.MouseOverBackColor = p.Hover;
                    b.FlatAppearance.CheckedBackColor = p.Pressed;
                    break;
                case ComboBox cb: cb.BackColor = p.Paper; cb.ForeColor = p.PaperText; break;
                default: c.BackColor = p.ToolbarBack; break;
            }
        }
        _message.ForeColor = p.TextMuted;
        var fonts = UiFonts.For(DeviceDpi);
        Font = fonts.Regular;
        Invalidate(true);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyTheme();
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int s(int v) => LogicalToDeviceUnits(v);
        int h = s(26), y = s(5), x = s(10), gap = s(4);
        void Place(Control c, int w) { if (!c.Visible) return; c.SetBounds(x, y, w, h); x += w + gap; }
        Place(_caption, s(48));
        int findWidth = Math.Clamp(Width / 4, s(160), s(300));
        _find.SetBounds(x, y + (h - _find.PreferredHeight) / 2, findWidth, _find.PreferredHeight);
        x += findWidth + gap;
        Place(_case, s(34));
        Place(_word, s(42));
        Place(_regex, s(32));
        Place(_prev, s(48));
        Place(_next, s(48));
        Place(_scope, s(92));
        Place(_go, s(56));
        int closeX = Width - s(10) - s(28);
        _close.SetBounds(closeX, y, s(28), h);
        _message.SetBounds(x + gap, y, Math.Max(0, closeX - x - 2 * gap), h);
        if (Mode == FindBarMode.Replace)
        {
            int y2 = y + h + s(5);
            int rx = s(10) + s(48) + gap;
            _replace.SetBounds(rx, y2 + (h - _replace.PreferredHeight) / 2, findWidth, _replace.PreferredHeight);
            rx += findWidth + gap;
            _replaceOne.SetBounds(rx, y2, s(64), h);
            rx += s(64) + gap;
            _replaceAll.SetBounds(rx, y2, s(92), h);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        e.Graphics.Clear(p.ToolbarBack);
        using var pen = new Pen(p.ToolbarBorder);
        e.Graphics.DrawLine(pen, 0, 0, Width, 0);
    }
}
