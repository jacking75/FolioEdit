using System.Runtime.InteropServices;

namespace FolioEdit.Core;

/// <summary>
/// Locations of per-user data. <c>FOLIOEDIT_DATA</c> overrides the root so tests and measurements
/// never touch the real profile.
/// </summary>
public sealed partial class DataPaths(string root, int instanceNumber = 1)
{
    public const string OverrideVariable = "FOLIOEDIT_DATA";

    public int InstanceNumber { get; } = instanceNumber;
    public string Root { get; } = instanceNumber == 1 ? Path.GetFullPath(root)
        : Path.Combine(Path.GetFullPath(root), "Instances", instanceNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public string Recovery => Path.Combine(Root, "Recovery");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    /// <summary>User data folder of the shared WebView2 environment (preview / HTML viewer).</summary>
    public string WebView2 => Path.Combine(Root, "WebView2");
    /// <summary>Google Drive: OAuth client settings written by the user.</summary>
    public string DriveClientFile { get; } = Path.Combine(Path.GetFullPath(root), "drive-client.json");
    /// <summary>Google Drive: DPAPI-protected refresh tokens and cached metadata.</summary>
    public string Drive => Path.Combine(Root, "Drive");

    public static DataPaths FromEnvironment()
    {
        string? overrideRoot = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return new DataPaths(overrideRoot);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new DataPaths(DefaultRoot(local, PackageFamilyName()));
    }

    /// <summary>
    /// A Store (MSIX) install uses the package's LocalState folder, which Windows removes with the app.
    /// Its writes to <c>%LOCALAPPDATA%\FolioEdit</c> would be redirected into the package and then
    /// mixed with the data of a standalone copy on the same PC.
    /// </summary>
    internal static string DefaultRoot(string localAppData, string? packageFamilyName) => packageFamilyName is null
        ? Path.Combine(localAppData, "FolioEdit")
        : Path.Combine(localAppData, "Packages", packageFamilyName, "LocalState");

    private static string? PackageFamilyName()
    {
        // An unpackaged process gets APPMODEL_ERROR_NO_PACKAGE. The returned length includes the terminator.
        Span<char> name = stackalloc char[256];
        uint length = (uint)name.Length;
        return GetCurrentPackageFamilyName(ref length, ref name[0]) == 0 ? new string(name[..(int)(length - 1)]) : null;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetCurrentPackageFamilyName(ref uint length, ref char name);
}
