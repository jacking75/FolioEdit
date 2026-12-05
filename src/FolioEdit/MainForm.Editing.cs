using System.Diagnostics;
using System.Text;
using FolioEdit.Core.IO;
using FolioEdit.Core.Languages;
using FolioEdit.Core.Session;
using FolioEdit.Core.Text;
using FolioEdit.Documents;
using FolioEdit.Editor;
using FolioEdit.UI;
using FolioEdit.Views;
using FolioEdit.Workspaces;
using static FolioEdit.Editor.Sci;

namespace FolioEdit;

/// <summary>Find/replace, go to line, line and Markdown commands, format menus, external changes, large files.</summary>
internal sealed partial class MainForm
{
    private FindBar? _findBar;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _loadCts;
    private bool _handlingExternal;

    private TextDocumentView? FocusedTextView => _area.HostFor(FocusedPane)?.TextView;

    private bool EditorHasFocus => FocusedTextView?.Editor.Focused == true;

    // ------------------------------------------------------------------ find bar

    private FindBar EnsureFindBar()
    {
        if (_findBar is not null) return _findBar;
        var fb = new FindBar { Visible = false };
        fb.FindRequested += forward => Find(forward);
        fb.QueryEdited += OnQueryEdited;
        fb.ReplaceRequested += ReplaceOne;
        fb.ReplaceAllRequested += ReplaceAll;
        fb.GoToRequested += GoTo;
        fb.CloseRequested += CloseFindBar;
        Controls.Add(fb);
        _findBar = fb;
        return fb;
    }

    private void ShowFind(FindBarMode mode)
    {
        string? initial = null;
        string? hint = null;
        var tv = FocusedTextView;
        if (mode == FindBarMode.GoTo)
        {
            if (tv is null) { _status.ShowNotice("편집 탭에서 사용할 수 있습니다."); return; }
            hint = $"줄 또는 줄:열 (1–{tv.Editor.Call(SCI_GETLINECOUNT)})";
        }
        else if (tv?.Editor.GetSelectedText(400) is { Length: > 0 } sel && sel.IndexOfAny(['\r', '\n']) < 0)
        {
            initial = sel;
        }
        var fb = EnsureFindBar();
        fb.Open(mode, initial, hint);
        PerformLayout();
        if (mode == FindBarMode.Replace && initial is not null) fb.FocusReplace();
    }

    private void CloseFindBar()
    {
        CancelSearch();
        _webFindStarted = false;
        foreach (var h in _area.Hosts) h.WebView?.StopFind();
        if (_findBar is null || !_findBar.Visible) return;
        _findBar.Visible = false;
        PerformLayout();
        _area.HostFor(FocusedPane)?.FocusContent();
    }

    private void CancelSearch() => _searchCts?.Cancel();

    private void FindMessage(string text, bool error = false) => _findBar?.SetMessage(text, error);

    private void FindFromKey(bool forward)
    {
        if (_findBar is null || _findBar.GetQuery().IsEmpty)
        {
            ShowFind(FindBarMode.Find);
            return;
        }
        Find(forward);
    }

    private CompiledSearch? CurrentSearch()
    {
        if (_findBar is not { } fb || fb.GetQuery().IsEmpty) return null;
        return new CompiledSearch(fb.GetQuery(), fb.Replacement);
    }

    /// <summary>Find-as-you-type in the current document only (cheap: native search from the selection start).</summary>
    private void OnQueryEdited()
    {
        CancelSearch();
        if (_findBar is not { } fb || fb.Mode == FindBarMode.GoTo) return;
        if (fb.GetQuery().IsEmpty) { FindMessage(""); return; }
        if (fb.Scope == SearchScope.CurrentDocument && FocusedWebView is { } web) { FindInWebView(web, true, restart: true); return; }
        if (fb.Scope != SearchScope.CurrentDocument || FocusedTextView is not { } tv) { FindMessage("Enter로 찾기"); return; }
        var ed = tv.Editor;
        try
        {
            var m = TextSearch.Find(ed, CurrentSearch()!, ed.Call(SCI_GETSELECTIONSTART), forward: true, wrap: true, out _);
            if (m is { } found) { TextSearch.Select(ed, found); FindMessage(""); }
            else FindMessage("일치 항목 없음", error: true);
        }
        catch (ArgumentException ex) { FindMessage(ex.Message, error: true); }
    }

    private void Find(bool forward)
    {
        if (CurrentSearch() is not { } cs) { ShowFind(FindBarMode.Find); return; }
        if (_findBar!.Scope == SearchScope.OpenDocuments)
        {
            _ = FindAcrossAsync(cs, forward);
            return;
        }
        if (FocusedWebView is { } web) { FindInWebView(web, forward, restart: false); return; }
        if (FocusedTextView is not { } tv) { FindMessage("편집 탭에서 찾을 수 있습니다.", true); return; }
        var ed = tv.Editor;
        try
        {
            long from = ed.Call(forward ? SCI_GETSELECTIONEND : SCI_GETSELECTIONSTART);
            var m = TextSearch.Find(ed, cs, from, forward, wrap: true, out bool wrapped);
            if (m is not { } found) { FindMessage("일치 항목 없음", true); return; }
            TextSearch.Select(ed, found);
            FindMessage(wrapped ? (forward ? "문서 처음부터 다시 찾았습니다." : "문서 끝에서부터 다시 찾았습니다.") : "");
        }
        catch (ArgumentException ex) { FindMessage(ex.Message, true); }
    }

    /// <summary>Documents with an edit tab, in workspace/pane/tab order, without duplicates.</summary>
    private List<DocumentBuffer> EditDocuments()
    {
        var list = new List<DocumentBuffer>();
        void Add(Workspace ws)
        {
            foreach (var p in ws.Panes())
                foreach (var t in p.Tabs)
                    if (t.Mode == TabMode.Edit && !t.Doc.IsHtml && !list.Contains(t.Doc)) list.Add(t.Doc);
        }
        Add(Ws);
        foreach (var ws in _workspaces) if (ws != Ws) Add(ws);
        return list;
    }

    private List<DocumentBuffer> SearchOrder(DocumentBuffer? current, bool forward)
    {
        var all = EditDocuments();
        int i = current is null ? -1 : all.IndexOf(current);
        var order = new List<DocumentBuffer>(all.Count);
        if (i < 0) order.AddRange(all);
        else
        {
            order.AddRange(all.GetRange(i + 1, all.Count - i - 1));
            order.AddRange(all.GetRange(0, i));
        }
        if (!forward) order.Reverse();
        return order;
    }

    private static bool IsLargeOnDisk(string path)
    {
        try { return LargeFilePolicy.IsLarge(new FileInfo(path).Length); }
        catch (IOException) { return false; }
    }

    private async Task FindAcrossAsync(CompiledSearch cs, bool forward)
    {
        CancelSearch();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var tv = FocusedTextView;
        var current = tv?.Editor.AttachedDocument;
        try
        {
            long from = 0;
            if (tv is not null && current is not null)
            {
                var ed = tv.Editor;
                from = ed.Call(forward ? SCI_GETSELECTIONEND : SCI_GETSELECTIONSTART);
                if (TextSearch.FindRange(ed, cs, from, forward ? ed.Call(SCI_GETLENGTH) : 0) is { } here)
                {
                    TextSearch.Select(ed, here);
                    FindMessage("");
                    return;
                }
            }
            var order = SearchOrder(current, forward);
            int skipped = 0;
            for (int i = 0; i < order.Count; i++)
            {
                var doc = order[i];
                FindMessage($"검색 중… {i + 1}/{order.Count} · Esc로 취소");
                await Task.Yield();
                if (cts.IsCancellationRequested) { FindMessage("검색을 취소했습니다."); return; }
                if (!_docs.Documents.Contains(doc)) continue;
                bool wasLoaded = doc.IsLoaded;
                if (!wasLoaded && doc.Path is not null && !doc.RecoveredUnsaved && IsLargeOnDisk(doc.Path)) { skipped++; continue; }
                Match? m;
                try
                {
                    m = _docs.WithDocument(doc, v =>
                    {
                        long len = v.Call(SCI_GETLENGTH);
                        return TextSearch.FindRange(v, cs, forward ? 0 : len, forward ? len : 0);
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; continue; }
                if (m is not { } found)
                {
                    if (!wasLoaded && !doc.IsDirty) _docs.Unload(doc);
                    continue;
                }
                ShowDocument(doc);
                if (FocusedTextView is { } shown && shown.Editor.AttachedDocument == doc) TextSearch.Select(shown.Editor, found);
                FindMessage($"'{doc.DisplayName}'에서 찾았습니다.");
                return;
            }
            if (tv is not null && current is not null && tv.Editor.AttachedDocument == current)
            {
                var ed = tv.Editor;
                if (TextSearch.FindRange(ed, cs, forward ? 0 : ed.Call(SCI_GETLENGTH), from) is { } wrapped)
                {
                    TextSearch.Select(ed, wrapped);
                    FindMessage("모든 열린 문서를 한 바퀴 돌았습니다.");
                    return;
                }
            }
            FindMessage(skipped > 0 ? $"일치 항목 없음 (불러오지 않은 대용량 문서 {skipped}개 제외)" : "열린 문서에 일치 항목이 없습니다.", true);
        }
        catch (ArgumentException ex) { FindMessage(ex.Message, true); }
        finally
        {
            if (_searchCts == cts) _searchCts = null;
            cts.Dispose();
        }
    }

    private void ReplaceOne()
    {
        if (FocusedWebView is not null) { FindMessage("읽기 전용 보기에서는 바꿀 수 없습니다.", true); return; }
        if (CurrentSearch() is not { } cs || FocusedTextView is not { } tv) return;
        if (tv.Editor.AttachedDocument is { IsReadOnly: true }) { FindMessage("읽기 전용 문서입니다.", true); return; }
        try
        {
            TextSearch.ReplaceSelection(tv.Editor, cs);
            var ed = tv.Editor;
            var m = TextSearch.Find(ed, cs, ed.Call(SCI_GETSELECTIONEND), forward: true, wrap: true, out _);
            if (m is { } next) { TextSearch.Select(ed, next); FindMessage(""); }
            else FindMessage("더 이상 일치 항목이 없습니다.");
        }
        catch (ArgumentException ex) { FindMessage(ex.Message, true); }
    }

    private void ReplaceAll()
    {
        if (FocusedWebView is not null && _findBar!.Scope == SearchScope.CurrentDocument) { FindMessage("읽기 전용 보기에서는 바꿀 수 없습니다.", true); return; }
        if (CurrentSearch() is not { } cs) return;
        if (_findBar!.Scope == SearchScope.OpenDocuments)
        {
            _ = ReplaceAllAcrossAsync(cs);
            return;
        }
        if (FocusedTextView is not { } tv) return;
        if (tv.Editor.AttachedDocument is { IsReadOnly: true }) { FindMessage("읽기 전용 문서입니다.", true); return; }
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            int n = TextSearch.ReplaceAll(tv.Editor, cs);
            Diagnostics.Write($"replace_all count={n} ms={Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F1}");
            FindMessage(n == 0 ? "일치 항목 없음" : $"{n}개를 바꿨습니다. (Ctrl+Z로 한 번에 되돌리기)", n == 0);
        }
        catch (ArgumentException ex) { FindMessage(ex.Message, true); }
    }

    private async Task ReplaceAllAcrossAsync(CompiledSearch cs)
    {
        CancelSearch();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        int total = 0, docsChanged = 0, readOnly = 0;
        try
        {
            var docs = EditDocuments();
            for (int i = 0; i < docs.Count; i++)
            {
                var doc = docs[i];
                FindMessage($"바꾸는 중… {i + 1}/{docs.Count} · Esc로 취소");
                await Task.Yield();
                if (cts.IsCancellationRequested) break;
                if (!_docs.Documents.Contains(doc)) continue;
                if (doc.IsReadOnly) { readOnly++; continue; }
                bool wasLoaded = doc.IsLoaded;
                if (!wasLoaded && doc.Path is not null && !doc.RecoveredUnsaved && IsLargeOnDisk(doc.Path)) { readOnly++; continue; }
                int n;
                try { n = _docs.EditDetached(doc, v => TextSearch.ReplaceAll(v, cs)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (n == 0)
                {
                    if (!wasLoaded && !doc.IsDirty) _docs.Unload(doc);
                    continue;
                }
                total += n;
                docsChanged++;
                _recovery.MarkDocumentChanged(doc);
            }
            string extra = readOnly > 0 ? $" (읽기 전용·대용량 {readOnly}개 제외)" : "";
            string done = cts.IsCancellationRequested ? "중단됨: " : "";
            FindMessage(total == 0 ? done + "일치 항목 없음" + extra : $"{done}{docsChanged}개 문서에서 {total}개를 바꿨습니다.{extra}", total == 0);
            RefreshAll();
        }
        catch (ArgumentException ex) { FindMessage(ex.Message, true); }
        finally
        {
            if (_searchCts == cts) _searchCts = null;
            cts.Dispose();
        }
    }

    private void GoTo(string text)
    {
        if (FocusedTextView is not { } tv) return;
        if (!GoToLine.TryParse(text, out long line, out long column)) { FindMessage("줄 번호를 숫자로 입력하세요. 예: 120 또는 120:8", true); return; }
        var ed = tv.Editor;
        long lines = ed.Call(SCI_GETLINECOUNT);
        line = Math.Min(line, lines - 1);
        long pos = ed.Call(SCI_FINDCOLUMN, (nint)line, (nint)column);
        ed.Call(SCI_ENSUREVISIBLEENFORCEPOLICY, (nint)line);
        ed.Call(SCI_GOTOPOS, (nint)pos);
        CloseFindBar();
    }

    // ------------------------------------------------------------------ line / view commands

    private bool EditorCommand(int msg, nint wParam = 0)
    {
        if (FocusedTextView is not { } tv) return false;
        tv.Editor.Call(msg, wParam);
        return true;
    }

    private void Zoom(int delta)
    {
        if (FocusedWebView is { } web) { web.ZoomBy(delta); return; }
        if (FocusedTextView is not { } tv) return;
        if (delta == 0) tv.Editor.Call(SCI_SETZOOM, 0);
        else tv.Editor.Call(delta > 0 ? SCI_ZOOMIN : SCI_ZOOMOUT);
        _recovery.MarkViewChanged();
    }

    private void ToggleSetting(Action<Core.Settings.AppSettings> change)
    {
        change(_settings);
        foreach (var h in _area.Hosts) h.ApplySettings();
        RefreshChrome();
    }

    // ------------------------------------------------------------------ Markdown

    private static bool IsMarkdown(DocumentBuffer doc)
        => doc.LanguageOverride is null ? doc.IsMarkdown : doc.LanguageOverride == "markdown";

    private TextDocumentView? MarkdownTarget()
    {
        if (FocusedTextView is not { } tv || tv.Editor.AttachedDocument is not { } doc) return null;
        return IsMarkdown(doc) && !doc.IsReadOnly ? tv : null;
    }

    private bool MarkdownFormat(Func<string, SelectionEdit> transform)
    {
        if (MarkdownTarget() is not { } tv) return false;
        var ed = tv.Editor;
        if (ed.GetSelectedText(1 << 20) is not { } selection) { _status.ShowNotice("선택 영역이 너무 큽니다."); return true; }
        var edit = transform(selection);
        long start = ed.Call(SCI_GETSELECTIONSTART);
        ed.Call(SCI_BEGINUNDOACTION);
        ed.ReplaceSelection(edit.Text);
        ed.Call(SCI_ENDUNDOACTION);
        long a = start + Encoding.UTF8.GetByteCount(edit.Text.AsSpan(0, edit.SelectStart));
        long b = start + Encoding.UTF8.GetByteCount(edit.Text.AsSpan(0, edit.SelectEnd));
        ed.Call(SCI_SETSEL, (nint)a, (nint)b);
        return true;
    }

    private static string NewLine(DocumentBuffer doc) => doc.Format.LineEnding switch
    {
        LineEnding.Lf => "\n",
        LineEnding.Cr => "\r",
        _ => "\r\n",
    };

    private bool MarkdownCode()
    {
        if (MarkdownTarget() is not { } tv) return false;
        string nl = NewLine(tv.Editor.AttachedDocument!);
        return MarkdownFormat(s => MarkdownEdits.Code(s, nl));
    }

    /// <summary>Tab / Shift+Tab on a list item without a selection indents or outdents the item.</summary>
    private bool MarkdownListIndent(bool outdent)
    {
        if (MarkdownTarget() is not { } tv) return false;
        var ed = tv.Editor;
        if (ed.Call(SCI_GETSELECTIONEMPTY) == 0) return false;
        long pos = ed.Call(SCI_GETCURRENTPOS);
        long line = ed.Call(SCI_LINEFROMPOSITION, (nint)pos);
        if (!MarkdownEdits.IsListItem(ed.GetLineText(line, 256))) return false;
        long indent = ed.Call(SCI_GETLINEINDENTATION, (nint)line);
        long unit = _settings.TabWidth;
        long next = outdent ? Math.Max(0, indent - unit) : indent + unit;
        if (next == indent) return true;
        long offset = pos - ed.Call(SCI_GETLINEINDENTPOSITION, (nint)line);
        ed.Call(SCI_SETLINEINDENTATION, (nint)line, (nint)next);
        ed.Call(SCI_GOTOPOS, (nint)(ed.Call(SCI_GETLINEINDENTPOSITION, (nint)line) + Math.Max(0, offset)));
        return true;
    }

    // ------------------------------------------------------------------ status bar menus

    private void OnStatusSegment(StatusSegment segment, Point screen)
    {
        if (ActiveTab is not { } tab) return;
        var doc = tab.Doc;
        var menu = NewMenu();
        switch (segment)
        {
            case StatusSegment.Encoding: BuildEncodingMenu(menu, doc); break;
            case StatusSegment.LineEnding: BuildLineEndingMenu(menu, doc); break;
            case StatusSegment.Language: BuildLanguageMenu(menu, doc); break;
            case StatusSegment.Wrap:
                ToggleSetting(s => s.WordWrap = !s.WordWrap);
                return;
            case StatusSegment.State:
                if (doc.IsReadOnly) UnlockLarge(doc);
                else if (doc.IsDrive) _ = SaveDriveAsync(doc, interactive: true);
                return;
            default:
                return;
        }
        menu.Show(screen, ToolStripDropDownDirection.AboveRight);
    }

    private static readonly (string Label, TextEncodingKind Kind)[] ReopenEncodings =
    [
        ("UTF-8", TextEncodingKind.Utf8), ("UTF-16 LE", TextEncodingKind.Utf16LE), ("UTF-16 BE", TextEncodingKind.Utf16BE), ("한국어 (CP949)", TextEncodingKind.Cp949),
    ];

    private static readonly (string Label, TextEncodingKind Kind, bool Bom)[] SaveEncodings =
    [
        ("UTF-8", TextEncodingKind.Utf8, false), ("UTF-8 (BOM)", TextEncodingKind.Utf8, true),
        ("UTF-16 LE", TextEncodingKind.Utf16LE, true), ("UTF-16 BE", TextEncodingKind.Utf16BE, true), ("한국어 (CP949)", TextEncodingKind.Cp949, false),
    ];

    private void BuildEncodingMenu(ContextMenuStrip menu, DocumentBuffer doc)
    {
        if (doc.EncodingAmbiguous)
            menu.Items.Add(new ToolStripMenuItem("인코딩을 추정했습니다. 글자가 깨져 보이면 다시 열어 보세요.") { Enabled = false });
        var reopen = new ToolStripMenuItem("다른 인코딩으로 다시 열기") { Enabled = doc.Path is not null && !doc.IsHtml };
        foreach (var (label, kind) in ReopenEncodings)
        {
            var k = kind;
            var item = Item(label, () => ReopenWithEncoding(doc, k));
            item.Checked = doc.Format.Encoding == kind;
            reopen.DropDownItems.Add(item);
        }
        menu.Items.Add(reopen);
        var convert = new ToolStripMenuItem("저장할 인코딩 변경") { Enabled = !doc.IsReadOnly && !doc.IsHtml };
        foreach (var (label, kind, bom) in SaveEncodings)
        {
            var (k, b) = (kind, bom);
            var item = Item(label, () => ConvertEncoding(doc, k, b));
            item.Checked = doc.Format.Encoding == kind && (kind == TextEncodingKind.Utf8 ? doc.Format.HasBom == bom : true);
            convert.DropDownItems.Add(item);
        }
        menu.Items.Add(convert);
    }

    private void BuildLineEndingMenu(ContextMenuStrip menu, DocumentBuffer doc)
    {
        menu.Items.Add(new ToolStripMenuItem("줄 끝 변환 (실행 취소 가능)") { Enabled = false });
        foreach (var (label, e) in new[] { ("CRLF (Windows)", LineEnding.CrLf), ("LF (Unix · macOS)", LineEnding.Lf), ("CR (구형 Mac)", LineEnding.Cr) })
        {
            var target = e;
            var item = Item(label, () => ConvertLineEndings(doc, target), enabled: !doc.IsReadOnly && !doc.IsHtml);
            item.Checked = doc.Format.LineEnding == e;
            menu.Items.Add(item);
        }
    }

    private void BuildLanguageMenu(ContextMenuStrip menu, DocumentBuffer doc)
    {
        if (doc.Profile != LoadProfile.Normal)
        {
            menu.Items.Add(new ToolStripMenuItem("대용량·긴 줄 문서는 구문 강조를 쓰지 않습니다.") { Enabled = false });
            return;
        }
        string auto = LanguageCatalog.ForPath(doc.Path)?.DisplayName ?? "일반 텍스트";
        var autoItem = Item($"자동 (확장자: {auto})", () => SetLanguage(doc, null));
        autoItem.Checked = doc.LanguageOverride is null;
        menu.Items.Add(autoItem);
        var plain = Item("일반 텍스트 (강조 끔)", () => SetLanguage(doc, LanguageCatalog.PlainText));
        plain.Checked = doc.LanguageOverride == LanguageCatalog.PlainText;
        menu.Items.Add(plain);
        menu.Items.Add(new ToolStripSeparator());
        foreach (var l in LanguageCatalog.All)
        {
            var id = l.Id;
            var item = Item(l.DisplayName, () => SetLanguage(doc, id));
            item.Checked = doc.LanguageOverride == l.Id;
            menu.Items.Add(item);
        }
    }

    private void SetLanguage(DocumentBuffer doc, string? id)
    {
        if (doc.LanguageOverride == id) return;
        doc.LanguageOverride = id;
        RefreshLanguageViews(doc);
        _recovery.MarkSessionChanged();
        RefreshChrome();
    }

    private void RefreshLanguageViews(DocumentBuffer doc)
    {
        foreach (var h in _area.Hosts)
            if (h.TextView is { } tv && tv.Editor.AttachedDocument == doc) tv.RefreshLanguage();
    }

    private static string LanguageLabel(DocumentBuffer doc)
    {
        if (doc.Profile != LoadProfile.Normal) return "일반 텍스트 (강조 끔)";
        return DocumentManager.EffectiveLanguage(doc)?.DisplayName ?? "일반 텍스트";
    }

    private bool ConfirmDiscard(DocumentBuffer doc, string action)
    {
        if (!doc.IsDirty) return true;
        var go = new TaskDialogButton(action);
        var cancel = new TaskDialogButton("취소");
        var page = new TaskDialogPage
        {
            Caption = "FolioEdit",
            Heading = $"'{doc.DisplayName}'의 저장하지 않은 변경 내용이 사라집니다.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { go, cancel },
        };
        return TaskDialog.ShowDialog(this, page) == go;
    }

    private void ReopenWithEncoding(DocumentBuffer doc, TextEncodingKind kind)
    {
        if (doc.Path is null || !ConfirmDiscard(doc, "다시 열기")) return;
        try
        {
            if (!doc.IsLoaded) _docs.EnsureLoaded(doc);
            _docs.Reload(doc, kind);
            _recovery.MarkDocumentChanged(doc);
            RefreshAll();
            _status.ShowNotice($"{doc.Format.EncodingLabel}(으)로 다시 열었습니다.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            _status.ShowNotice("다시 열지 못했습니다: " + ex.Message);
        }
    }

    private void ConvertEncoding(DocumentBuffer doc, TextEncodingKind kind, bool bom)
    {
        if (kind != TextEncodingKind.Utf8 && doc.IsLoaded)
        {
            var report = _docs.CheckEncodable(doc, kind);
            if (!report.IsEmpty)
            {
                var go = new TaskDialogButton("그래도 변경");
                var cancel = new TaskDialogButton("취소");
                var page = new TaskDialogPage
                {
                    Caption = "FolioEdit",
                    Heading = $"{report.Count}개의 글자는 이 인코딩으로 저장할 수 없습니다.",
                    Text = "예: " + string.Join(" ", report.Samples.Take(5).Select(s => s.Text)) + "\n저장할 때 해당 글자를 어떻게 할지 다시 묻습니다.",
                    Icon = TaskDialogIcon.Warning,
                    Buttons = { go, cancel },
                };
                if (TaskDialog.ShowDialog(this, page) != go) return;
            }
        }
        _docs.ChangeEncoding(doc, kind, bom);
        _recovery.MarkDocumentChanged(doc);
        RefreshChrome();
        _status.ShowNotice($"저장할 때 {doc.Format.EncodingLabel}(으)로 기록됩니다.");
    }

    private void ConvertLineEndings(DocumentBuffer doc, LineEnding target)
    {
        _docs.ConvertLineEndings(doc, target);
        _recovery.MarkDocumentChanged(doc);
        RefreshChrome();
        _status.ShowNotice($"줄 끝을 {doc.Format.LineEndingLabel}(으)로 바꿨습니다.");
    }

    private void UnlockLarge(DocumentBuffer doc)
    {
        long mib = Math.Max(1, _docs.Length(doc) / (1024 * 1024));
        var go = new TaskDialogButton("편집으로 전환");
        var cancel = new TaskDialogButton("취소");
        var page = new TaskDialogPage
        {
            Caption = "FolioEdit",
            Heading = "대용량 문서를 편집 가능으로 전환할까요?",
            Text = $"편집을 켜면 실행 취소 기록이 쌓이고, 첫 변경 후 복구용 사본(약 {mib} MiB)을 디스크에 기록합니다. " +
                   "그동안 메모리 사용이 문서 크기만큼 일시적으로 늘 수 있습니다. 구문 강조와 자동 줄바꿈은 계속 꺼져 있습니다.",
            Icon = TaskDialogIcon.Information,
            Buttons = { go, cancel },
        };
        if (TaskDialog.ShowDialog(this, page) != go) return;
        _docs.UnlockEditing(doc);
        RefreshChrome();
    }

    // ------------------------------------------------------------------ external changes

    private void OnFilesChanged(IReadOnlyCollection<string>? paths)
    {
        // Prompts wait until the user comes back to the app (WM_ACTIVATEAPP re-checks everything).
        if (!_appActive || _handlingExternal) return;
        CheckExternalChanges(paths);
    }

    private bool _appActive = true;

    protected override void WndProc(ref Message m)
    {
        const int WM_ACTIVATEAPP = 0x001C;
        base.WndProc(ref m);
        if (m.Msg != WM_ACTIVATEAPP) return;
        bool active = m.WParam != 0;
        if (active && !_appActive) BeginInvoke(() => CheckExternalChanges(null));
        _appActive = active;
    }

    private async void CheckExternalChanges(IReadOnlyCollection<string>? paths)
    {
        if (_handlingExternal || IsDisposed) return;
        _handlingExternal = true;
        try
        {
            foreach (var doc in _docs.Documents.ToArray())
            {
                if (doc.Path is not { } path || doc.Storage != "local") continue;
                if (paths is not null && !Contains(paths, path)) continue;
                if (doc.IsHtml)
                {
                    RefreshHtmlViews(doc);
                    continue;
                }
                if (!doc.IsLoaded || doc.Loading || doc.Saved is not { } saved) continue;
                var status = await ExternalChangePolicy.CheckSettledAsync(path, saved);
                if (IsDisposed) return;
                if (doc.IsClosed || !doc.IsLoaded || doc.Saved != saved) continue; // changed while waiting
                switch (ExternalChangePolicy.Decide(status, doc.HasEdits, doc.SourceMissing))
                {
                    case ExternalAction.Restored:
                        doc.SourceMissing = false;
                        _recovery.MarkDocumentChanged(doc);
                        _docs.NotifyChanged(doc);
                        break;
                    case ExternalAction.Reload:
                        ReloadFromDisk(doc);
                        break;
                    case ExternalAction.Ask:
                        AskExternalChange(doc, path);
                        break;
                    case ExternalAction.KeepAsUnsaved:
                        doc.SourceMissing = true;
                        _recovery.MarkDocumentChanged(doc);
                        _docs.NotifyChanged(doc);
                        _status.ShowNotice($"'{doc.DisplayName}' 파일이 삭제되었거나 이동되었습니다. 내용은 저장하지 않은 상태로 유지됩니다.");
                        break;
                }
            }
        }
        finally
        {
            _handlingExternal = false;
        }
    }

    private static bool Contains(IReadOnlyCollection<string> paths, string path)
    {
        foreach (var p in paths)
            if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void ReloadFromDisk(DocumentBuffer doc)
    {
        try
        {
            _docs.Reload(doc, doc.ForcedEncoding);
            _recovery.MarkDocumentChanged(doc);
            _status.ShowNotice($"'{doc.DisplayName}'이(가) 디스크에서 바뀌어 다시 불러왔습니다.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Usually still being written by the other program: look again shortly (one-shot).
            _ = RetryExternalCheck(doc.Path!);
        }
    }

    private async Task RetryExternalCheck(string path)
    {
        await Task.Delay(1000);
        if (!IsDisposed) OnFilesChanged([path]);
    }

    private void AskExternalChange(DocumentBuffer doc, string path)
    {
        long draft = _docs.Length(doc);
        var fi = new FileInfo(path);
        var disk = new TaskDialogButton("디스크 버전 불러오기");
        var keep = new TaskDialogButton("내 초안 유지");
        var page = new TaskDialogPage
        {
            Caption = "FolioEdit",
            Heading = $"'{doc.DisplayName}' 파일이 다른 프로그램에서 바뀌었습니다.",
            Text = $"디스크 버전: {FormatSize(fi.Length)} · {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss} 수정\n" +
                   $"내 초안: {FormatSize(draft)} · 저장하지 않은 변경 있음\n\n" +
                   "디스크 버전을 불러오면 저장하지 않은 변경은 사라집니다. 내 초안을 유지하면 다음 저장 때 디스크 버전을 덮어씁니다.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { disk, keep },
        };
        if (TaskDialog.ShowDialog(this, page) == disk)
        {
            ReloadFromDisk(doc);
            return;
        }
        try
        {
            if (FileStamp.Probe(path) is { } now)
                doc.Saved = new FileStamp(now.Length, now.LastWriteUtcTicks, SourceChange.HashFile(path));
            _recovery.MarkDocumentChanged(doc);
        }
        catch (IOException) { }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024):F1} MB",
    };

    // ------------------------------------------------------------------ large files

    private async void OpenLarge(string full)
    {
        if (_loadCts is not null) { _status.ShowNotice("다른 대용량 파일을 불러오는 중입니다."); return; }
        long size = new FileInfo(full).Length;
        var doc = new DocumentBuffer { Id = DocumentManager.NewId(), Path = full };
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        long t0 = Stopwatch.GetTimestamp();
        var progress = new Progress<long>(n => _status.SetState($"불러오는 중… {Math.Min(99, n * 100 / Math.Max(1, size))}% · Esc로 취소", true));
        _status.SetState("불러오는 중… · Esc로 취소", true);
        try
        {
            await _docs.LoadInBackgroundAsync(doc, null, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            _status.ShowNotice("불러오기를 취소했습니다.");
            RefreshChrome();
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            RefreshChrome();
            MessageBox.Show(this, $"파일을 열 수 없습니다.\n{full}\n\n{ex.Message}", "FolioEdit", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        finally
        {
            _loadCts = null;
            cts.Dispose();
        }
        double loadedMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _docs.Add(doc);
        _settings.AddRecent(full);
        PlaceDocument(doc);
        if (doc.IsReadOnly)
            _status.ShowNotice($"대용량 파일({size / (1024 * 1024)} MiB)을 읽기 전용으로 열었습니다. 구문 강조·자동 줄바꿈은 꺼져 있습니다. 편집하려면 상태 표시줄의 '읽기 전용'을 누르세요.");
        if (Diagnostics.Enabled)
        {
            void OnIdle(object? s, EventArgs a)
            {
                Application.Idle -= OnIdle;
                Diagnostics.Write($"large_open bytes={size} loaded_ms={loadedMs:F0} first_screen_ms={Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0}");
            }
            Application.Idle += OnIdle;
        }
    }

    private bool HandleEscape()
    {
        if (_loadCts is not null) { _loadCts.Cancel(); return true; }
        if (_searchCts is not null) { _searchCts.Cancel(); return true; }
        if (_findBar is { Visible: true } fb && fb.ContainsFocus) { CloseFindBar(); return true; }
        return false;
    }
}
