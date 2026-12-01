using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using MadTOM.Services;
using MadTOM.Controls.Radar;
using MadTOM.ViewModels.Topology;

namespace MadTOM;

[JsonSerializable(typeof(Dictionary<string, string>), TypeInfoPropertyName = "StringMap")]
[JsonSerializable(typeof(TelemetryCacheSettingsStore.Settings), TypeInfoPropertyName = "CacheSettings")]
[JsonSerializable(typeof(Dictionary<string, List<GraphGroupConfig>>), TypeInfoPropertyName = "GraphGroups")]
[JsonSerializable(typeof(Dictionary<string, List<GraphItemConfig>>), TypeInfoPropertyName = "GraphItemsByHost")]
[JsonSerializable(typeof(List<GraphItemConfig>), TypeInfoPropertyName = "GraphItems")]
[JsonSerializable(typeof(string[]), TypeInfoPropertyName = "Strings")]
[JsonSerializable(typeof(HistoryTiming.Entry), TypeInfoPropertyName = "HistoryEntry")]
[JsonSerializable(typeof(List<GraphPreset>), TypeInfoPropertyName = "GraphPresets")]
[JsonSerializable(typeof(GraphPerformanceSettings.Settings), TypeInfoPropertyName = "GraphPerformance")]
[JsonSerializable(typeof(List<CollectorEndpointConfig>), TypeInfoPropertyName = "CollectorEndpoints")]
[JsonSerializable(typeof(List<GlobalMetricConfigItem>), TypeInfoPropertyName = "GlobalMetrics")]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, NetworkTopologyViewModel.PointD>>), TypeInfoPropertyName = "Topology")]
[JsonSerializable(typeof(List<WorldRadarMapControl.CountryData>), TypeInfoPropertyName = "Countries")]
[JsonSerializable(typeof(UiPerformanceDiagnostics.Interval), TypeInfoPropertyName = "UiInterval")]
[JsonSerializable(typeof(UiRefreshSummaryCollector.Summary), TypeInfoPropertyName = "UiRefresh")]
[JsonSerializable(typeof(DeepDiveTransitionTracker.TransitionRecord), TypeInfoPropertyName = "Transition")]
internal sealed partial class TelemetryJsonContext : JsonSerializerContext
{
    internal static readonly TelemetryJsonContext Indented = new(new JsonSerializerOptions { WriteIndented = true });
    internal static readonly TelemetryJsonContext CaseInsensitive = new(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
}
