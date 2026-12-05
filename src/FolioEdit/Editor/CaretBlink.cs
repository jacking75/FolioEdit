using System.Runtime.InteropServices;
using FolioEdit.UI;
using static FolioEdit.Editor.Sci;

namespace FolioEdit.Editor;

/// <summary>
/// Stops the caret from blinking after the system caret timeout (default 5 s) without input, and
/// while the window is inactive, so an idle editor causes no periodic repaints.
/// </summary>
internal sealed partial class CaretBlink : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Func<IReadOnlyList<PaneHost>> _hosts;
    private ScintillaView? _blinking;

    public CaretBlink(Func<IReadOnlyList<PaneHost>> hosts)
    {
        _hosts = hosts;
        _timer.Interval = Math.Clamp(CaretTimeout(), 1000, 60000);
        _timer.Tick += (_, _) => StopAll(_hosts());
    }

    public void OnInput(ScintillaView editor)
    {
        if (_blinking != editor)
        {
            if (_blinking is { IsDisposed: false, IsHandleCreated: true }) _blinking.Call(SCI_SETCARETPERIOD, 0);
            int blink = SystemInformation.CaretBlinkTime;
            editor.Call(SCI_SETCARETPERIOD, blink > 0 ? blink : 0);
            _blinking = editor;
        }
        _timer.Stop();
        _timer.Start();
    }

    public void StopAll(IReadOnlyList<PaneHost> hosts)
    {
        _timer.Stop();
        _blinking = null;
        foreach (var h in hosts)
            if (h.TextView?.Editor is { IsHandleCreated: true } ed) ed.Call(SCI_SETCARETPERIOD, 0);
    }

    private static int CaretTimeout()
    {
        const uint SPI_GETCARETTIMEOUT = 0x2022;
        return SystemParametersInfo(SPI_GETCARETTIMEOUT, 0, out int value, 0) && value > 0 ? value : 5000;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    public void Dispose() => _timer.Dispose();
}
