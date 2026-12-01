using System.Text.Json;
using System.Text.Json.Serialization;
using SQUEEZE.Models;

namespace SQUEEZE;

[JsonSerializable(typeof(ServerConnectionSettings), TypeInfoPropertyName = "Connection")]
internal sealed partial class SqueezeJsonContext : JsonSerializerContext
{
    internal static readonly SqueezeJsonContext Indented = new(new JsonSerializerOptions { WriteIndented = true });
}
