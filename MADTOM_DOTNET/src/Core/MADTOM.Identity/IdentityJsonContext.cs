using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MADTOM.Identity;

[JsonSerializable(typeof(List<TrustEntry>), TypeInfoPropertyName = "TrustEntries")]
internal sealed partial class IdentityJsonContext : JsonSerializerContext
{
    internal static readonly IdentityJsonContext Wire = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    });
}
