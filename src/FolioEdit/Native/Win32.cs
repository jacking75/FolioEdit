using System.Runtime.InteropServices;

namespace FolioEdit.Native;

internal static partial class Win32
{
    public const int WM_NOTIFY = 0x004E;
    public const int WM_REFLECT = 0x2000;
    public const int WM_CONTEXTMENU = 0x007B;
    public const int WM_SETCURSOR = 0x0020;
    public const int WM_IME_STARTCOMPOSITION = 0x010D;
    public const int WM_IME_ENDCOMPOSITION = 0x010E;
    public const int WM_IME_COMPOSITION = 0x010F;
    public const int WM_IME_SETCONTEXT = 0x0281;
    public const int WM_IME_NOTIFY = 0x0282;
    public const int WM_IME_CHAR = 0x0286;
    public const int WM_IME_REQUEST = 0x0288;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    public static partial nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);
}
