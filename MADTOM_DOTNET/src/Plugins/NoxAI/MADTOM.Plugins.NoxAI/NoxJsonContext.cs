using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using MADTOM.Plugins.NoxAI.Services;

namespace MADTOM.Plugins.NoxAI;

[JsonSerializable(typeof(List<NoxNodeModel>), TypeInfoPropertyName = "Nodes")]
[JsonSerializable(typeof(NoxCacheSettingsStore.Settings), TypeInfoPropertyName = "CacheSettings")]
[JsonSerializable(typeof(List<NoxChatExplorerCache.TraceRowDto>), TypeInfoPropertyName = "TraceRows")]
[JsonSerializable(typeof(List<NoxChatExplorerCache.CallSnapshotDto>), TypeInfoPropertyName = "Calls")]
[JsonSerializable(typeof(JsonDocument))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class NoxJsonContext : JsonSerializerContext
{
    internal static readonly NoxJsonContext Indented = new(new JsonSerializerOptions { WriteIndented = true });
    internal static readonly NoxJsonContext Display = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
}
