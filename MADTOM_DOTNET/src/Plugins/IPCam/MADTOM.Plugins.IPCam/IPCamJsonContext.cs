using System.Text.Json;
using System.Text.Json.Serialization;

namespace MADTOM.Plugins.IPCam;

[JsonSerializable(typeof(IPCamConfig), TypeInfoPropertyName = "Config")]
internal sealed partial class IPCamJsonContext : JsonSerializerContext
{
    internal static readonly IPCamJsonContext Indented = new(new JsonSerializerOptions { WriteIndented = true });
}
