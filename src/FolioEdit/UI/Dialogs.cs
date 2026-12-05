using FolioEdit.Core.Settings;

namespace FolioEdit.UI;

/// <summary>Editor settings ("편집기 설정"). Built on demand; standard controls only.</summary>
internal sealed class SettingsDialog : Form
{
    private readonly ComboBox _font = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 200 };
    private readonly NumericUpDown _size = new() { Minimum = 6, Maximum = 72, DecimalPlaces = 1, Increment = 0.5m, Width = 80 };
    private readonly ComboBox _theme = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly NumericUpDown _tab = new() { Minimum = 1, Maximum = 16, Width = 80 };
    private readonly CheckBox _useTabs = new() { Text = "탭 문자로 들여쓰기", AutoSize = true };
    private readonly CheckBox _wrap = new() { Text = "화면 폭에 맞춰 줄바꿈 (표시만 변경)", AutoSize = true };
    private readonly CheckBox _numbers = new() { Text = "줄 번호 표시", AutoSize = true };
    private readonly CheckBox _caretLine = new() { Text = "현재 줄 강조", AutoSize = true };
    private readonly CheckBox _autoIndent = new() { Text = "자동 들여쓰기", AutoSize = true };
    private readonly CheckBox _whitespace = new() { Text = "공백 기호 표시", AutoSize = true };
    private readonly CheckBox _eol = new() { Text = "줄 끝 기호 표시", AutoSize = true };
    private readonly ComboBox _rendering = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };

    public SettingsDialog(AppSettings s)
    {
        Text = "편집기 설정";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _font.Items.AddRange(["Consolas", "Cascadia Mono", "Cascadia Code", "D2Coding", "맑은 고딕", "Courier New"]);
        _font.Text = s.FontName;
        _size.Value = (decimal)Math.Clamp(s.FontSize, 6, 72);
        _theme.Items.AddRange(["기본 (밝은 화면 · 어두운 편집기)", "밝은 테마", "어두운 테마"]);
        _theme.SelectedIndex = (int)s.Theme;
        _tab.Value = Math.Clamp(s.TabWidth, 1, 16);
        _useTabs.Checked = s.UseTabs;
        _wrap.Checked = s.WordWrap;
        _numbers.Checked = s.LineNumbers;
        _caretLine.Checked = s.HighlightCurrentLine;
        _autoIndent.Checked = s.AutoIndent;
        _whitespace.Checked = s.ShowWhitespace;
        _eol.Checked = s.ShowLineEndings;
        _rendering.Items.AddRange(["GDI (가벼움)", "DirectWrite"]);
        _rendering.SelectedIndex = s.Rendering == EditorRendering.DirectWrite ? 1 : 0;

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 3) });
            c.Margin = new Padding(3, 4, 3, 4);
            grid.Controls.Add(c);
        }
        void Full(Control c)
        {
            c.Margin = new Padding(3, 4, 3, 4);
            grid.Controls.Add(c);
            grid.SetColumnSpan(c, 2);
        }
        Row("편집 글꼴", _font);
        Row("글자 크기 (pt)", _size);
        Row("테마", _theme);
        Row("탭 너비", _tab);
        Row("글자 렌더링", _rendering);
        Full(_useTabs);
        Full(_wrap);
        Full(_numbers);
        Full(_caretLine);
        Full(_autoIndent);
        Full(_whitespace);
        Full(_eol);

        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        Full(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(grid);
    }

    public void ApplyTo(AppSettings s)
    {
        s.FontName = string.IsNullOrWhiteSpace(_font.Text) ? "Consolas" : _font.Text.Trim();
        s.FontSize = (double)_size.Value;
        s.Theme = (EditorTheme)Math.Max(0, _theme.SelectedIndex);
        s.TabWidth = (int)_tab.Value;
        s.UseTabs = _useTabs.Checked;
        s.WordWrap = _wrap.Checked;
        s.AutoIndent = _autoIndent.Checked;
        s.ShowWhitespace = _whitespace.Checked;
        s.ShowLineEndings = _eol.Checked;
        s.Rendering = _rendering.SelectedIndex == 1 ? EditorRendering.DirectWrite : EditorRendering.Gdi;
        s.LineNumbers = _numbers.Checked;
        s.HighlightCurrentLine = _caretLine.Checked;
    }
}

internal sealed class TextPromptDialog : Form
{
    private readonly TextBox _box = new() { Width = 280 };

    public string Value => _box.Text.Trim();

    public TextPromptDialog(string title, string label, string value)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        _box.Text = value;
        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        panel.Controls.Add(new Label { Text = label, AutoSize = true });
        panel.Controls.Add(_box);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        panel.Controls.Add(buttons);
        Controls.Add(panel);
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }
}
