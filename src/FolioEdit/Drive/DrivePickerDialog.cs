using FolioEdit.Core.Drive;

namespace FolioEdit.Drive;

internal enum DrivePickerMode
{
    Open,
    Save,
}

/// <summary>
/// In-app Drive browser (files.list). With the drive.file scope only files and folders this app
/// created or opened before are visible; lists are fetched only while this dialog is open.
/// </summary>
internal sealed class DrivePickerDialog : Form
{
    private readonly DriveService _drive;
    private readonly DrivePickerMode _mode;
    private readonly ComboBox _account = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly Button _addAccount = new() { Text = "계정 추가…", AutoSize = true };
    private readonly Label _path = new() { AutoSize = false, Height = 22, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill };
    private readonly Button _up = new() { Text = "상위 폴더", AutoSize = true };
    private readonly Button _newFolder = new() { Text = "새 폴더…", AutoSize = true };
    private readonly Button _refresh = new() { Text = "새로 고침", AutoSize = true };
    private readonly TextBox _name = new() { Width = 320 };
    private readonly Button _ok = new() { AutoSize = true };
    private readonly Button _cancel = new() { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
    private readonly Label _message = new() { AutoSize = true, ForeColor = Color.Firebrick };
    private readonly List<(string Id, string Name)> _trail = [];
    private CancellationTokenSource? _loading;

    public string? Account { get; private set; }
    public DriveFile? SelectedFile { get; private set; }
    public string FolderId => _trail.Count > 0 ? _trail[^1].Id : "root";
    public string FolderPath => string.Join("/", _trail.Select(t => t.Name));
    public string FileName => _name.Text.Trim();

    public DrivePickerDialog(DriveService drive, DrivePickerMode mode, string? account, string? startFolderId, string? startFolderPath, string? fileName)
    {
        _drive = drive;
        _mode = mode;
        Text = mode == DrivePickerMode.Open ? "Google Drive에서 열기" : "Google Drive에 저장 — 폴더 지정";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(LogicalToDeviceUnits(640), LogicalToDeviceUnits(520));
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = SystemFonts.MessageBoxFont ?? Font;
        _ok.Text = mode == DrivePickerMode.Open ? "열기" : "이 폴더에 저장";
        AcceptButton = _ok;
        CancelButton = _cancel;

        _list.Columns.Add("이름", LogicalToDeviceUnits(330));
        _list.Columns.Add("종류", LogicalToDeviceUnits(110));
        _list.Columns.Add("수정한 날짜", LogicalToDeviceUnits(140));

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 0) };
        top.Controls.Add(new Label { Text = "계정", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        top.Controls.Add(_account);
        top.Controls.Add(_addAccount);
        var nav = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 4, 8, 0) };
        nav.Controls.AddRange([_up, _refresh, _newFolder]);
        _newFolder.Visible = mode == DrivePickerMode.Save;
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        bottom.Controls.AddRange([_cancel, _ok]);
        var nameRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 4, 8, 0), Visible = mode == DrivePickerMode.Save };
        nameRow.Controls.Add(new Label { Text = "파일 이름", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        nameRow.Controls.Add(_name);
        var messageRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 2, 8, 0) };
        messageRow.Controls.Add(_message);
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 0) };
        center.Controls.Add(_list);
        center.Controls.Add(_path);

        Controls.Add(center);
        Controls.Add(messageRow);
        Controls.Add(nameRow);
        Controls.Add(bottom);
        Controls.Add(nav);
        Controls.Add(top);

        _name.Text = fileName ?? "";
        foreach (string a in drive.Accounts) _account.Items.Add(a);
        Account = account is not null && drive.Accounts.Contains(account, StringComparer.OrdinalIgnoreCase) ? account : drive.Accounts.FirstOrDefault();
        if (Account is not null) _account.SelectedItem = drive.Accounts.First(a => string.Equals(a, Account, StringComparison.OrdinalIgnoreCase));

        _trail.Add(("root", "내 드라이브"));
        if (startFolderId is not null && startFolderId != "root")
            _trail.Add((startFolderId, startFolderPath?.Split('/').LastOrDefault() ?? "폴더"));
        if (startFolderPath is { } sp && _trail.Count == 2)
        {
            // Keep the remembered display path (ids of intermediate folders are not needed to save).
            _trail[1] = (startFolderId!, sp.Contains('/') ? sp[(sp.IndexOf('/') + 1)..] : _trail[1].Name);
        }

        _account.SelectedIndexChanged += (_, _) =>
        {
            Account = _account.SelectedItem as string;
            _trail.RemoveRange(1, _trail.Count - 1);
            _ = LoadAsync();
        };
        _addAccount.Click += async (_, _) => await AddAccountAsync();
        _up.Click += (_, _) =>
        {
            if (_trail.Count <= 1) return;
            _trail.RemoveAt(_trail.Count - 1);
            _ = LoadAsync();
        };
        _refresh.Click += (_, _) => _ = LoadAsync();
        _newFolder.Click += async (_, _) => await NewFolderAsync();
        _list.ItemActivate += (_, _) => Activate(_list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as DriveFile : null);
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_mode == DrivePickerMode.Save && _list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is DriveFile { IsFolder: false } f)
                _name.Text = f.Name;
        };
        _ok.Click += (_, _) => Confirm();
        Shown += (_, _) =>
        {
            // No account yet: go straight to the browser sign-in (no extra setup step for the user).
            if (Account is null) _ = AddAccountAsync();
            else _ = LoadAsync();
        };
        FormClosed += (_, _) => _loading?.Cancel();
    }

    private async Task AddAccountAsync()
    {
        _addAccount.Enabled = false;
        _message.Text = "브라우저에서 로그인을 마치세요…";
        try
        {
            string account = await _drive.SignInAsync(null, CancellationToken.None);
            if (!_account.Items.Contains(account)) _account.Items.Add(account);
            _account.SelectedItem = account;
            _message.Text = "";
        }
        catch (Exception ex) when (ex is DriveAuthException or HttpRequestException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            _message.Text = "로그인하지 못했습니다: " + ex.Message;
        }
        finally
        {
            if (!IsDisposed) _addAccount.Enabled = true;
        }
    }

    private async Task LoadAsync()
    {
        if (Account is null) return;
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        _path.Text = FolderPath;
        _list.Items.Clear();
        _message.Text = "불러오는 중…";
        try
        {
            var items = await _drive.For(Account).Client.ListChildrenAsync(FolderId, cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            _list.BeginUpdate();
            foreach (var f in items)
            {
                if (f.IsGoogleApps && !f.IsFolder && !f.IsGoogleDocument) continue;
                var it = new ListViewItem(f.IsFolder ? "📁 " + f.Name : f.Name) { Tag = f };
                it.SubItems.Add(f.IsFolder ? "폴더" : f.IsGoogleDocument ? "Google 문서" : f.MimeType);
                it.SubItems.Add(f.ModifiedTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "");
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            _message.Text = items.Count == 0
                ? "표시할 항목이 없습니다. (drive.file 권한에서는 이 앱으로 만들거나 연 파일만 보입니다.)"
                : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is DriveAuthException or DriveApiException or HttpRequestException)
        {
            if (!IsDisposed) _message.Text = DriveDocuments.IsOffline(ex) ? "Drive에 연결할 수 없습니다." : ex.Message;
        }
    }

    private void Activate(DriveFile? f)
    {
        if (f is null) return;
        if (f.IsFolder)
        {
            _trail.Add((f.Id, f.Name));
            _ = LoadAsync();
            return;
        }
        if (_mode == DrivePickerMode.Open) Confirm();
    }

    private async Task NewFolderAsync()
    {
        if (Account is null) return;
        string? name = Prompt("새 폴더 이름", "새 폴더");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var docs = _drive.For(Account);
            if (await docs.CheckFolderAsync(FolderId, CancellationToken.None) is { } problem) { _message.Text = problem; return; }
            var folder = await docs.Client.CreateFolderAsync(name.Trim(), FolderId, CancellationToken.None);
            _trail.Add((folder.Id, folder.Name));
            await LoadAsync();
        }
        catch (Exception ex) when (ex is DriveAuthException or DriveApiException or HttpRequestException)
        {
            _message.Text = "폴더를 만들지 못했습니다: " + ex.Message;
        }
    }

    private void Confirm()
    {
        if (Account is null) { _message.Text = "계정을 고르세요."; return; }
        if (_mode == DrivePickerMode.Open)
        {
            if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not DriveFile { IsFolder: false } f)
            {
                _message.Text = "열 파일을 고르세요.";
                return;
            }
            SelectedFile = f;
        }
        else if (FileName.Length == 0 || FileName.IndexOfAny(['/', '\\']) >= 0)
        {
            _message.Text = "파일 이름을 입력하세요.";
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    private string? Prompt(string title, string initial)
    {
        using var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(LogicalToDeviceUnits(320), LogicalToDeviceUnits(90)), Font = Font };
        var box = new TextBox { Text = initial, Left = LogicalToDeviceUnits(12), Top = LogicalToDeviceUnits(12), Width = LogicalToDeviceUnits(296) };
        var ok = new Button { Text = "만들기", DialogResult = DialogResult.OK, Left = LogicalToDeviceUnits(140), Top = LogicalToDeviceUnits(50), AutoSize = true };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, Left = LogicalToDeviceUnits(228), Top = LogicalToDeviceUnits(50), AutoSize = true };
        f.Controls.AddRange([box, ok, cancel]);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _loading?.Dispose();
        base.Dispose(disposing);
    }
}
