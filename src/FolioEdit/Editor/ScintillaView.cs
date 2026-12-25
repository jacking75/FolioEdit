using System.Runtime.InteropServices;
using System.Text;
using FolioEdit.Core.Preview;
using FolioEdit.Documents;
using FolioEdit.Native;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Editor;

internal interface IScintillaListener
{
    void OnSavePoint(ScintillaView view, bool modified);
    void OnModified(ScintillaView view, int type, long position, long length, ReadOnlySpan<byte> text);
    void OnUpdateUI(ScintillaView view, int updated);
    void OnCharAdded(ScintillaView view, int ch);
}

/// <summary>
/// Minimal host for the native Scintilla window. Messages go through the direct function pointer;
/// notifications arrive as reflected WM_NOTIFY. No managed shadow of the text is kept.
/// </summary>
internal sealed unsafe class ScintillaView : Control
{
    private static nint s_module;
    private delegate* unmanaged<nint, uint, nuint, nint, nint> _fn;
    private nint _ptr;

    public IScintillaListener? Listener { get; set; }

    /// <summary>The document currently shown by this view (managed by <see cref="DocumentManager"/>).</summary>
    public DocumentBuffer? AttachedDocument { get; set; }

    public event Action<ScintillaView, Point>? ContextMenuRequested;
    public event Action<string>? WebLinkClicked;
    private long _pressedPosition = -1;

    public bool UseDirectWrite { get; init; } = true;

    /// <summary>Keystroke-to-paint latency samples (ms), collected only when FOLIOEDIT_TRACE is set.</summary>
    public static List<double>? LatencySamples { get; set; }
    private long _probeStart;

    public static void EnsureLoaded()
    {
        if (s_module != 0) return;
        s_module = NativeLibrary.Load("Scintilla.dll", typeof(ScintillaView).Assembly, DllImportSearchPath.AssemblyDirectory);
    }

    public ScintillaView()
    {
        EnsureLoaded();
        SetStyle(ControlStyles.UserPaint | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassName = "Scintilla";
            return cp;
        }
    }

    protected override Size DefaultSize => new(200, 100);

    protected override void OnHandleCreated(EventArgs e)
    {
        _fn = (delegate* unmanaged<nint, uint, nuint, nint, nint>)Win32.SendMessage(Handle, SCI_GETDIRECTFUNCTION, 0, 0);
        _ptr = Win32.SendMessage(Handle, SCI_GETDIRECTPOINTER, 0, 0);
        Call(SCI_SETCOMMANDEVENTS, 0);
        Call(SCI_SETMODEVENTMASK, 0);
        Call(SCI_USEPOPUP, SC_POPUP_NEVER);
        Call(SCI_SETIMEINTERACTION, SC_IME_INLINE);
        SetTechnology(UseDirectWrite);
        Call(SCI_SETCARETPERIOD, 0); // blinking is enabled on input by CaretBlink
        Call(SCI_SETSCROLLWIDTH, 1);
        Call(SCI_SETSCROLLWIDTHTRACKING, 1);
        Call(SCI_SETWRAPINDENTMODE, SC_WRAPINDENT_SAME);
        Call(SCI_SETMARGINWIDTHN, 1, 0);
        Call(SCI_SETMARGINWIDTHN, 2, 0);
        Call(SCI_SETMARGINTYPEN, 0, SC_MARGIN_NUMBER);
        base.OnHandleCreated(e);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _fn = null;
        _ptr = 0;
        base.OnHandleDestroyed(e);
    }

    public void SetTechnology(bool directWrite)
    {
        Call(SCI_SETTECHNOLOGY, directWrite ? SC_TECHNOLOGY_DIRECTWRITE : SC_TECHNOLOGY_DEFAULT);
        Call(SCI_SETBUFFEREDDRAW, directWrite ? 0 : 1);
    }

    public nint Call(int msg, nint wParam = 0, nint lParam = 0)
    {
        if (_fn == null) _ = Handle; // force creation
        return _fn(_ptr, (uint)msg, (nuint)wParam, lParam);
    }

    public nint CallString(int msg, nint wParam, string text)
    {
        int max = Encoding.UTF8.GetMaxByteCount(text.Length) + 1;
        Span<byte> buffer = max <= 512 ? stackalloc byte[max] : new byte[max];
        int n = Encoding.UTF8.GetBytes(text, buffer);
        buffer[n] = 0;
        fixed (byte* p = buffer) return Call(msg, wParam, (nint)p);
    }

    /// <summary>The selected text, or null when it is longer than <paramref name="maxBytes"/> UTF-8 bytes.</summary>
    public string? GetSelectedText(int maxBytes)
    {
        long a = Call(SCI_GETSELECTIONSTART), b = Call(SCI_GETSELECTIONEND);
        if (b - a > maxBytes) return null;
        return b <= a ? "" : Encoding.UTF8.GetString(RangePointer(a, b - a));
    }

    /// <summary>Text of one line without its line ending (truncated to <paramref name="maxBytes"/>).</summary>
    public string GetLineText(long line, int maxBytes)
    {
        long start = Call(SCI_POSITIONFROMLINE, (nint)line);
        long end = Call(SCI_GETLINEENDPOSITION, (nint)line);
        if (start < 0 || end <= start) return "";
        return Encoding.UTF8.GetString(RangePointer(start, Math.Min(end - start, maxBytes)));
    }

    public void ReplaceSelection(string text) => CallString(SCI_REPLACESEL, 0, text);

    /// <summary>Returns a span over the editor's own buffer. Valid only until the next modification.</summary>
    public ReadOnlySpan<byte> RangePointer(long start, long length)
    {
        if (length <= 0) return [];
        nint p = Call(SCI_GETRANGEPOINTER, (nint)start, (nint)length);
        return p == 0 ? [] : new ReadOnlySpan<byte>((void*)p, checked((int)length));
    }

    protected override bool IsInputKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Tab && (keyData & Keys.Control) != 0) return false;
        if (key is Keys.Tab or Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown
            or Keys.Home or Keys.End or Keys.Enter or Keys.Escape)
            return true;
        return base.IsInputKey(keyData);
    }

    protected override bool IsInputChar(char charCode) => true;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _pressedPosition = e.Button == MouseButtons.Left && e.Clicks == 1 && ModifierKeys == Keys.None
            ? Call(SCI_CHARPOSITIONFROMPOINTCLOSE, e.X, e.Y) : -1;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        long pos = _pressedPosition;
        _pressedPosition = -1;
        if (pos < 0 || e.Button != MouseButtons.Left || ModifierKeys != Keys.None || Composing ||
            AttachedDocument is null || Call(SCI_GETSELECTIONEMPTY) == 0 ||
            pos != Call(SCI_CHARPOSITIONFROMPOINTCLOSE, e.X, e.Y)) return;

        // Bound the work even on single-line logs. Never launch a truncated URL.
        const int radius = 8192;
        nint line = Call(SCI_LINEFROMPOSITION, (nint)pos);
        long first = Call(SCI_POSITIONFROMLINE, line), last = Call(SCI_GETLINEENDPOSITION, line);
        long start = Math.Max(first, pos - radius), end = Math.Min(last, pos + radius);
        if (DocumentLinks.WebLinkAt(RangePointer(start, end - start), (int)(pos - start), start > first, end < last) is { } url)
            WebLinkClicked?.Invoke(url);
    }

    /// <summary>An IME composition is in progress (previews wait for it to finish).</summary>
    public bool Composing { get; private set; }
    public event Action<ScintillaView>? CompositionEnded;

    protected override void WndProc(ref Message m)
    {
        if (LatencySamples is { } samples)
        {
            if (m.Msg is 0x0102 or 0x0100 && _probeStart == 0) _probeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            else if (m.Msg == 0x000F && _probeStart != 0)
            {
                base.WndProc(ref m);
                if (samples.Count < 100_000) samples.Add(System.Diagnostics.Stopwatch.GetElapsedTime(_probeStart).TotalMilliseconds);
                _probeStart = 0;
                return;
            }
        }
        switch (m.Msg)
        {
            case Win32.WM_REFLECT + Win32.WM_NOTIFY:
                HandleNotify((SCNotification*)m.LParam);
                return;
            case Win32.WM_IME_STARTCOMPOSITION:
            case Win32.WM_IME_ENDCOMPOSITION:
            case Win32.WM_IME_COMPOSITION:
            case Win32.WM_IME_SETCONTEXT:
            case Win32.WM_IME_NOTIFY:
            case Win32.WM_IME_CHAR:
            case Win32.WM_IME_REQUEST:
            case Win32.WM_SETCURSOR:
                if (m.Msg == Win32.WM_IME_STARTCOMPOSITION) Composing = true;
                else if (m.Msg == Win32.WM_IME_ENDCOMPOSITION)
                {
                    Composing = false;
                    DefWndProc(ref m);
                    CompositionEnded?.Invoke(this);
                    return;
                }
                // Let Scintilla handle IME (inline composition) and cursors without WinForms interference.
                DefWndProc(ref m);
                return;
            case Win32.WM_CONTEXTMENU:
                OnContextMenu(m.LParam);
                return;
        }
        base.WndProc(ref m);
    }

    private void OnContextMenu(nint lParam)
    {
        Point screen;
        if (lParam == -1)
        {
            nint pos = Call(SCI_GETCURRENTPOS);
            int x = (int)Call(SCI_POINTXFROMPOSITION, 0, pos);
            int y = (int)Call(SCI_POINTYFROMPOSITION, 0, pos);
            screen = PointToScreen(new Point(x, y + 16));
        }
        else
        {
            screen = new Point((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
        }
        ContextMenuRequested?.Invoke(this, screen);
    }

    private void HandleNotify(SCNotification* n)
    {
        var listener = Listener;
        if (listener is null) return;
        switch ((int)n->code)
        {
            case SCN_MODIFIED:
                if ((n->modificationType & (SC_MOD_INSERTTEXT | SC_MOD_DELETETEXT)) != 0)
                {
                    var text = (n->modificationType & SC_MOD_INSERTTEXT) != 0 && n->text != 0
                        ? new ReadOnlySpan<byte>((void*)n->text, (int)n->length)
                        : default;
                    listener.OnModified(this, n->modificationType, n->position, n->length, text);
                }
                break;
            case SCN_SAVEPOINTREACHED:
                listener.OnSavePoint(this, false);
                break;
            case SCN_SAVEPOINTLEFT:
                listener.OnSavePoint(this, true);
                break;
            case SCN_UPDATEUI:
                listener.OnUpdateUI(this, n->updated);
                break;
            case SCN_CHARADDED:
                listener.OnCharAdded(this, n->ch);
                break;
        }
    }
}
