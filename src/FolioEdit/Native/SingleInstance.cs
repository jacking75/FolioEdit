using System.Runtime.InteropServices;

namespace FolioEdit.Native;

/// <summary>
/// Single-instance handoff without ports or threads: the first instance owns a named mutex and a
/// message-only window; later instances send their file paths with WM_COPYDATA and exit.
/// </summary>
internal sealed class SingleInstance : NativeWindow, IDisposable
{
    private readonly Action<string[]> _onArguments;

    public SingleInstance(string key, Action<string[]> onArguments)
    {
        _onArguments = onArguments;
        CreateHandle(new CreateParams { Caption = key, Parent = Win32.HWND_MESSAGE });
    }

    public static string KeyFor(string dataRoot)
    {
        uint h = 2166136261;
        foreach (char c in dataRoot.ToUpperInvariant()) { h ^= c; h *= 16777619; }
        return "FolioEdit.Instance." + h.ToString("x8");
    }

    /// <summary>Sends arguments to the running instance. Returns false if it could not be reached.</summary>
    public static unsafe bool TrySend(string key, string[] args)
    {
        string payload = string.Join('\n', args.Select(a => Path.GetFullPath(a)));
        for (int attempt = 0; attempt < 40; attempt++)
        {
            nint hwnd = Win32.FindWindowEx(Win32.HWND_MESSAGE, 0, null, key);
            if (hwnd != 0)
            {
                Win32.GetWindowThreadProcessId(hwnd, out uint pid);
                Win32.AllowSetForegroundWindow(pid);
                fixed (char* p = payload)
                {
                    var cds = new Win32.COPYDATASTRUCT { dwData = 0x46454431, cbData = payload.Length * 2, lpData = (nint)p };
                    nint ok = Win32.SendMessageTimeout(hwnd, Win32.WM_COPYDATA, 0, (nint)(&cds), Win32.SMTO_ABORTIFHUNG, 5000, out nint result);
                    if (ok != 0 && result != 0) return true;
                }
            }
            Thread.Sleep(100);
        }
        return false;
    }

    protected override unsafe void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_COPYDATA)
        {
            var cds = (Win32.COPYDATASTRUCT*)m.LParam;
            if (cds->dwData == 0x46454431)
            {
                string payload = cds->cbData > 0 ? new string((char*)cds->lpData, 0, cds->cbData / 2) : "";
                string[] args = payload.Length == 0 ? [] : payload.Split('\n');
                _onArguments(args);
                m.Result = 1;
                return;
            }
        }
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}
