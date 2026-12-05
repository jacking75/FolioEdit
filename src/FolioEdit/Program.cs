using FolioEdit.Core;
using FolioEdit.Native;

namespace FolioEdit;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var paths = DataPaths.FromEnvironment();
        string key = SingleInstance.KeyFor(paths.Root);
        using var mutex = new Mutex(initiallyOwned: true, @"Local\" + key, out bool createdNew);
        if (!createdNew && SingleInstance.TrySend(key, args))
            return 0;

        ApplicationConfiguration.Initialize();
        using var form = new MainForm(paths, key, args);
        Application.Run(form);
        return 0;
    }
}
