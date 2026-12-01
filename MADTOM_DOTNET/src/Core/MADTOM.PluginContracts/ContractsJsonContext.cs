using System.Text.Json;
using System.Text.Json.Serialization;

namespace MADTOM.PluginContracts;

[JsonSerializable(typeof(AppSettings), TypeInfoPropertyName = "Settings")]
[JsonSerializable(typeof(MadTOM.Theming.ThemePaletteModel), TypeInfoPropertyName = "Palette")]
internal sealed partial class ContractsJsonContext : JsonSerializerContext
{
    internal static readonly ContractsJsonContext CaseInsensitive = new(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

    internal static readonly ContractsJsonContext SettingsFile = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    });
}
