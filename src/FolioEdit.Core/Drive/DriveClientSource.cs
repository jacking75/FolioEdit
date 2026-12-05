using System.Text.Json;

namespace FolioEdit.Core.Drive;

public enum DriveClientOrigin
{
    None,
    /// <summary><c>drive-client.json</c> in the data folder (override).</summary>
    DataFolder,
    /// <summary>Client registered once by the developer and embedded in the build (shared by all users).</summary>
    Embedded,
}

public sealed record DriveClientResolution(DriveClientConfig? Config, DriveClientOrigin Origin, string? Problem)
{
    public bool IsAvailable => Config is not null;
}

/// <summary>Parses OAuth client JSON and decides which client the app uses.</summary>
public static class DriveClientSource
{
    public const string NotIncludedMessage = "이 빌드에는 Google Drive 연결 정보가 포함되어 있지 않습니다.";

    /// <summary>Accepts Google's download (<c>{"installed": {...}}</c> or <c>"web"</c>) or <c>{"clientId","clientSecret"}</c>. Null when unusable.</summary>
    public static DriveClientConfig? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            DriveClientConfig? config;
            if (root.TryGetProperty("installed", out var section) || root.TryGetProperty("web", out section))
            {
                config = new DriveClientConfig
                {
                    ClientId = Str(section, "client_id") ?? "",
                    ClientSecret = Str(section, "client_secret"),
                };
            }
            else
            {
                config = JsonSerializer.Deserialize(json, DriveJsonContext.Default.DriveClientConfig);
            }
            return config is { IsValid: true } ? config : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// Order: data-folder override → embedded client → none. Readers are called lazily (the
    /// embedded resource is only read when no override exists) and return null when absent.
    /// </summary>
    public static DriveClientResolution Resolve(Func<string?> readOverride, Func<string?> readEmbedded)
    {
        string? overrideJson = readOverride();
        if (overrideJson is not null)
        {
            if (Parse(overrideJson) is { } c) return new DriveClientResolution(c, DriveClientOrigin.DataFolder, null);
            // A broken override must not silently hide the embedded client; fall through but remember why.
            if (Parse(readEmbedded()) is { } e) return new DriveClientResolution(e, DriveClientOrigin.Embedded, null);
            return new DriveClientResolution(null, DriveClientOrigin.None, "데이터 폴더의 drive-client.json을 읽을 수 없습니다 (clientId 없음 또는 JSON 오류).");
        }
        if (Parse(readEmbedded()) is { } embedded) return new DriveClientResolution(embedded, DriveClientOrigin.Embedded, null);
        return new DriveClientResolution(null, DriveClientOrigin.None, NotIncludedMessage);
    }
}
