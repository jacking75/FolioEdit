using System.Text.Json;
using FolioEdit.Core.IO;

namespace FolioEdit.Core.Settings;

public static class SettingsStore
{
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var bytes = File.ReadAllBytes(path);
                var s = JsonSerializer.Deserialize(bytes, CoreJsonContext.Default.AppSettings);
                if (s is not null)
                {
                    s.Normalize();
                    return s;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, CoreJsonContext.Default.AppSettings);
        AtomicFileWriter.Write(path, s => s.Write(bytes));
    }
}
