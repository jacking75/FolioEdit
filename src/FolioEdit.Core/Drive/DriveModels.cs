using System.Text.Json.Serialization;

namespace FolioEdit.Core.Drive;

public static class DriveMime
{
    public const string Folder = "application/vnd.google-apps.folder";
    public const string GoogleDocument = "application/vnd.google-apps.document";
    public const string GoogleAppsPrefix = "application/vnd.google-apps.";
    public const string Markdown = "text/markdown";
    public const string PlainText = "text/plain";
    public const string Html = "text/html";

    /// <summary>MIME type for a new text file by name (Drive shows it with the right icon/preview).</summary>
    public static string ForName(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".md" or ".markdown" or ".mdown" or ".mkd" => Markdown,
            ".html" or ".htm" => Html,
            ".json" => "application/json",
            ".xml" => "text/xml",
            ".csv" => "text/csv",
            ".css" => "text/css",
            ".js" => "text/javascript",
            _ => PlainText,
        };
    }
}

public sealed class DriveCapabilities
{
    public bool CanEdit { get; set; }
    public bool CanAddChildren { get; set; }
    public bool CanDownload { get; set; } = true;
}

public sealed class DriveFile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "";
    public List<string>? Parents { get; set; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public long Version { get; set; }
    public DateTimeOffset? ModifiedTime { get; set; }
    public bool Trashed { get; set; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public long? Size { get; set; }
    public string? Md5Checksum { get; set; }
    public DriveCapabilities? Capabilities { get; set; }
    public Dictionary<string, string>? AppProperties { get; set; }

    [JsonIgnore] public bool IsFolder => MimeType == DriveMime.Folder;
    [JsonIgnore] public bool IsGoogleDocument => MimeType == DriveMime.GoogleDocument;
    [JsonIgnore] public bool IsGoogleApps => MimeType.StartsWith(DriveMime.GoogleAppsPrefix, StringComparison.Ordinal);
}

public sealed class DriveFileList
{
    public List<DriveFile> Files { get; set; } = [];
    public string? NextPageToken { get; set; }
}

public sealed class DriveUser
{
    public string? EmailAddress { get; set; }
    public string? DisplayName { get; set; }
}

public sealed class DriveAbout
{
    public DriveUser? User { get; set; }
}

/// <summary>Metadata body for files.create / folder creation.</summary>
public sealed class DriveCreateRequest
{
    public string Name { get; set; } = "";
    public string? MimeType { get; set; }
    public List<string>? Parents { get; set; }
    public Dictionary<string, string>? AppProperties { get; set; }
}

public sealed class DriveErrorBody
{
    public DriveError? Error { get; set; }
}

public sealed class DriveError
{
    public int Code { get; set; }
    public string? Message { get; set; }
}

public sealed class OAuthTokenResponse
{
    [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("scope")] public string? Scope { get; set; }
    [JsonPropertyName("token_type")] public string? TokenType { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("error_description")] public string? ErrorDescription { get; set; }
}

/// <summary>
/// OAuth client of the user's own Google Cloud project ("Desktop app" type), read from
/// <c>drive-client.json</c> in the data folder.
/// </summary>
public sealed class DriveClientConfig
{
    public string ClientId { get; set; } = "";
    /// <summary>Desktop clients get a (non-confidential) secret that Google's token endpoint still expects.</summary>
    public string? ClientSecret { get; set; }
    /// <summary>Optional, only needed for a future Google Picker flow.</summary>
    public string? ApiKey { get; set; }

    public bool IsValid => !string.IsNullOrWhiteSpace(ClientId);
}

/// <summary>Saved account list (refresh tokens themselves are stored separately with DPAPI).</summary>
public sealed class DriveAccountList
{
    public List<string> Accounts { get; set; } = [];
}

/// <summary>Metadata of a cached Drive download (offline opening).</summary>
public sealed class DriveCacheEntry
{
    public string FileId { get; set; } = "";
    public string Name { get; set; } = "";
    public long Version { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(DriveFile))]
[JsonSerializable(typeof(DriveFileList))]
[JsonSerializable(typeof(DriveAbout))]
[JsonSerializable(typeof(DriveCreateRequest))]
[JsonSerializable(typeof(DriveErrorBody))]
[JsonSerializable(typeof(OAuthTokenResponse))]
[JsonSerializable(typeof(DriveClientConfig))]
[JsonSerializable(typeof(DriveAccountList))]
[JsonSerializable(typeof(DriveCacheEntry))]
public sealed partial class DriveJsonContext : JsonSerializerContext;
