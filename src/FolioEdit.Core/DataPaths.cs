namespace FolioEdit.Core;

/// <summary>
/// Locations of per-user data. <c>FOLIOEDIT_DATA</c> overrides the root so tests and measurements
/// never touch the real profile.
/// </summary>
public sealed class DataPaths(string root, int instanceNumber = 1)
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
        return new DataPaths(Path.Combine(local, "FolioEdit"));
    }
}
