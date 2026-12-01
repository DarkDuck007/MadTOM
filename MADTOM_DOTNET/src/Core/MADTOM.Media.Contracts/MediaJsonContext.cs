using System.Text.Json;
using System.Text.Json.Serialization;

namespace MADTOM.Media.Contracts;

[JsonSerializable(typeof(AssetManifest), TypeInfoPropertyName = "Manifest")]
internal sealed partial class MediaJsonContext : JsonSerializerContext
{
    internal static readonly MediaJsonContext Wire = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    });
}
