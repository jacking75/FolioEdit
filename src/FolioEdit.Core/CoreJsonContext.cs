using System.Text.Json.Serialization;
using FolioEdit.Core.Session;
using FolioEdit.Core.Settings;

namespace FolioEdit.Core;

[JsonSourceGenerationOptions(
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(SessionState))]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class CoreJsonContext : JsonSerializerContext;
