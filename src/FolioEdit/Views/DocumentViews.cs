using FolioEdit.Core.Session;
using FolioEdit.Core.Settings;
using FolioEdit.Documents;
using FolioEdit.Editor;
using FolioEdit.UI;
using FolioEdit.Workspaces;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Views;

/// <summary>
/// A pane shows either the Scintilla editor or a rendered document.
/// </summary>
internal interface IDocumentView
{
    Control Control { get; }
    TabEntry? Current { get; }
    void ShowTab(TabEntry tab);
    void HideTab();
    void SaveState();
}

internal interface ITextViewHost
{
    DocumentManager Documents { get; }
    RecoveryCoordinator Recovery { get; }
    AppSettings Settings { get; }
    void OnEditorFocused(TextDocumentView view);
    void OnEditorUpdateUI(TextDocumentView view, int updated);
    void OnEditorContextMenu(TextDocumentView view, Point screen);
    void OpenExternalLink(string uri, bool markdownPreview);
}

/// <summary>One Scintilla window per pane, reused for every edit tab by swapping document pointers.</summary>
internal sealed class TextDocumentView : IDocumentView, IScintillaListener
{
    private readonly ITextViewHost _host;
    private int _marginDigits;
    private const string StylesInvalid = "#";
    private string? _styledLanguage = StylesInvalid;

    public ScintillaView Editor { get; }
    public Control Control => Editor;
    public TabEntry? Current { get; private set; }

    public TextDocumentView(ITextViewHost host)
    {
        _host = host;
        Editor = new ScintillaView { Listener = this, UseDirectWrite = host.Settings.Rendering == EditorRendering.DirectWrite };
        Editor.GotFocus += (_, _) => _host.OnEditorFocused(this);
        Editor.ContextMenuRequested += (_, pt) => _host.OnEditorContextMenu(this, pt);
        Editor.WebLinkClicked += uri => _host.OpenExternalLink(uri, markdownPreview: false);
        Editor.HandleCreated += (_, _) => ApplySettings();
        Editor.CompositionEnded += v => { if (v.AttachedDocument is { } d) _host.Documents.NotifyContentChanged(d); };
        Editor.DpiChangedAfterParent += (_, _) => ApplySettings();
    }

    public void ApplySettings()
    {
        EditorStyler.Apply(Editor, _host.Settings, Theme.Current.Editor);
        _styledLanguage = StylesInvalid;
        _marginDigits = 0;
        UpdateMargin();
        if (Editor.AttachedDocument is { } d) _host.Documents.ApplyDocumentSettings(Editor, d);
        ApplyLanguageStyles();
    }

    /// <summary>Re-reads the document's language (after a per-document change, a reload or save-as).</summary>
    public void RefreshLanguage()
    {
        if (Editor.AttachedDocument is not { } d) return;
        _host.Documents.ApplyLanguage(Editor, d);
        ApplyLanguageStyles();
    }

    private void ApplyLanguageStyles()
    {
        var doc = Editor.AttachedDocument;
        var language = doc is null ? null : DocumentManager.EffectiveLanguage(doc);
        if (_styledLanguage != StylesInvalid && language?.Id == _styledLanguage) return;
        Lexers.ApplyStyles(Editor, language, Theme.Current.Editor);
        _styledLanguage = language?.Id;
    }

    public void ShowTab(TabEntry tab)
    {
        if (Current == tab) return;
        SaveState();
        _host.Documents.Attach(Editor, tab.Doc);
        ApplyLanguageStyles();
        Current = tab;
        RestoreState(tab.View);
        UpdateMargin();
    }

    public void HideTab()
    {
        SaveState();
        _host.Documents.Detach(Editor, clear: true);
        Current = null;
    }

    public void SaveState()
    {
        if (Current is null || Editor.AttachedDocument != Current.Doc) return;
        var v = Current.View;
        v.Anchor = Editor.Call(SCI_GETANCHOR);
        v.Caret = Editor.Call(SCI_GETCURRENTPOS);
        v.FirstLine = Editor.Call(SCI_DOCLINEFROMVISIBLE, Editor.Call(SCI_GETFIRSTVISIBLELINE));
        v.XOffset = (int)Editor.Call(SCI_GETXOFFSET);
        v.Zoom = (int)Editor.Call(SCI_GETZOOM);
    }

    private void RestoreState(ViewState v)
    {
        long len = Editor.Call(SCI_GETLENGTH);
        Editor.Call(SCI_SETZOOM, Math.Clamp(v.Zoom, -10, 20));
        Editor.Call(SCI_SETSEL, (nint)Math.Clamp(v.Anchor, 0, len), (nint)Math.Clamp(v.Caret, 0, len));
        Editor.Call(SCI_SETFIRSTVISIBLELINE, Editor.Call(SCI_VISIBLEFROMDOCLINE, (nint)Math.Max(0, v.FirstLine)));
        Editor.Call(SCI_SETXOFFSET, Math.Max(0, v.XOffset));
    }

    private void UpdateMargin()
    {
        if (!_host.Settings.LineNumbers)
        {
            if (_marginDigits != -1) Editor.Call(SCI_SETMARGINWIDTHN, 0, 0);
            _marginDigits = -1;
            return;
        }
        long lines = Editor.Call(SCI_GETLINECOUNT);
        int digits = Math.Max(3, lines.ToString().Length);
        if (digits == _marginDigits) return;
        _marginDigits = digits;
        int width = (int)Editor.CallString(SCI_TEXTWIDTH, STYLE_LINENUMBER, "_" + new string('9', digits));
        Editor.Call(SCI_SETMARGINWIDTHN, 0, width + Editor.LogicalToDeviceUnits(6));
    }

    void IScintillaListener.OnSavePoint(ScintillaView view, bool modified)
    {
        if (view.AttachedDocument is { } doc) _host.Documents.OnSavePoint(doc, modified);
    }

    void IScintillaListener.OnModified(ScintillaView view, int type, long position, long length, ReadOnlySpan<byte> text)
    {
        if (view.AttachedDocument is not { } doc) return;
        _host.Recovery.OnModified(doc, type, position, length, text);
        if ((type & (SC_MOD_INSERTTEXT | SC_MOD_DELETETEXT)) != 0) _host.Documents.NotifyContentChanged(doc);
    }

    void IScintillaListener.OnCharAdded(ScintillaView view, int ch)
    {
        if (!_host.Settings.AutoIndent || view.AttachedDocument is not { } doc) return;
        bool newline = doc.Format.LineEnding == Core.Text.LineEnding.Cr ? ch == '\r' : ch == '\n';
        if (!newline) return;
        long line = view.Call(SCI_LINEFROMPOSITION, view.Call(SCI_GETCURRENTPOS));
        if (line <= 0) return;
        nint indent = view.Call(SCI_GETLINEINDENTATION, (nint)(line - 1));
        if (indent <= 0) return;
        view.Call(SCI_SETLINEINDENTATION, (nint)line, indent);
        view.Call(SCI_GOTOPOS, view.Call(SCI_GETLINEINDENTPOSITION, (nint)line));
    }

    void IScintillaListener.OnUpdateUI(ScintillaView view, int updated)
    {
        if ((updated & SC_UPDATE_CONTENT) != 0) UpdateMargin();
        _host.OnEditorUpdateUI(this, updated);
    }
}

internal static class EditorStyler
{
    public static void Apply(ScintillaView v, AppSettings s, EditorColors c)
    {
        v.CallString(SCI_STYLESETFONT, STYLE_DEFAULT, s.FontName);
        v.Call(SCI_STYLESETSIZEFRACTIONAL, STYLE_DEFAULT, (nint)Math.Round(s.FontSize * 100));
        v.Call(SCI_STYLESETFORE, STYLE_DEFAULT, Rgb(c.Fore));
        v.Call(SCI_STYLESETBACK, STYLE_DEFAULT, Rgb(c.Back));
        v.Call(SCI_STYLECLEARALL);
        v.Call(SCI_STYLESETFORE, STYLE_LINENUMBER, Rgb(c.GutterFore));
        v.Call(SCI_STYLESETBACK, STYLE_LINENUMBER, Rgb(c.GutterBack));
        v.SetTechnology(s.Rendering == EditorRendering.DirectWrite);
        v.Call(SCI_SETVIEWWS, s.ShowWhitespace ? 1 : 0);
        v.Call(SCI_SETVIEWEOL, s.ShowLineEndings ? 1 : 0);
        v.Call(SCI_SETELEMENTCOLOUR, SC_ELEMENT_WHITE_SPACE, Rgba(c.GutterFore));
        v.Call(SCI_SETELEMENTCOLOUR, SC_ELEMENT_CARET, Rgba(c.Caret));
        v.Call(SCI_SETELEMENTCOLOUR, SC_ELEMENT_SELECTION_BACK, Rgba(c.Selection));
        v.Call(SCI_SETELEMENTCOLOUR, SC_ELEMENT_SELECTION_INACTIVE_BACK, Rgba(c.InactiveSelection));
        v.Call(SCI_SETELEMENTCOLOUR, SC_ELEMENT_CARET_LINE_BACK, Rgba(c.CaretLine));
        v.Call(SCI_SETCARETLINEVISIBLE, s.HighlightCurrentLine ? 1 : 0);
        v.Call(SCI_SETCARETLINEVISIBLEALWAYS, 1);
        v.Call(SCI_SETCARETWIDTH, Math.Max(1, v.LogicalToDeviceUnits(2)));
        v.Call(SCI_SETWRAPMODE, s.WordWrap ? SC_WRAP_WORD : SC_WRAP_NONE);
        v.Call(SCI_SETMARGINLEFT, 0, v.LogicalToDeviceUnits(6));
        v.Call(SCI_SETEXTRAASCENT, v.LogicalToDeviceUnits(2));
        v.Call(SCI_SETEXTRADESCENT, v.LogicalToDeviceUnits(2));
    }
}
