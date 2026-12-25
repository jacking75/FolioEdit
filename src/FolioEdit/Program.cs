using FolioEdit.Core;

namespace FolioEdit;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var form = new MainForm(DataPaths.FromEnvironment(), args);
        Application.Run(form);
        return 0;
    }
}
