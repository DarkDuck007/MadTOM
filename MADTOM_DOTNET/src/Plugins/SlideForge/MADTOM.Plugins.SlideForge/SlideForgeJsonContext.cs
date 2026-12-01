using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using MADTOM.Plugins.SlideForge.Services;

namespace MADTOM.Plugins.SlideForge;

[JsonSerializable(typeof(SfSettingsStore.Settings), TypeInfoPropertyName = "Settings")]
[JsonSerializable(typeof(Dictionary<string, string>), TypeInfoPropertyName = "StringMap")]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(Dictionary<string, object>), TypeInfoPropertyName = "RpcPayload")]
[JsonSerializable(typeof(List<long>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(JsonObject))]
internal sealed partial class SlideForgeJsonContext : JsonSerializerContext
{
    internal static readonly SlideForgeJsonContext Indented = new(new JsonSerializerOptions { WriteIndented = true });
    internal static readonly SlideForgeJsonContext Display = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
}
