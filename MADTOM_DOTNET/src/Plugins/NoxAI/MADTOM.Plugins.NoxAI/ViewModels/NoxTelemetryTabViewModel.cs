using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Google.Protobuf;
using Grpc.Core;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MADTOM.Plugins.Telemetry.Proto.V1;
using MadTOM.Controls.Charts;
using MadTOM.Models;
using MadTOM.Services;

namespace MADTOM.Plugins.NoxAI.ViewModels;

public sealed partial class NoxTelemetryTabViewModel : ObservableObject
{
    private readonly NoxNodeManager _nodeManager;
    private readonly TelemetryHistoryCache _historyCache;

    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private string _selectedTimeRange = "15M";

    partial void OnSelectedTimeRangeChanged(string value)
    {
        UpdateTimeWindowAndFetchHistory();
    }

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        if (value != null)
        {
            UpdateTimeWindowAndFetchHistory();
        }
        else
        {
            TokenThroughputSummary = "No data";
            TokenWindowSummary = "";
            ProcessMemorySummary = "RSS: 0 MB · VMS: 0 MB";
            CpuSummary = "CPU: 0.0%";
            RuntimeSummary = "Loop Lag: 0.0ms · Tasks: 0";
            ClearSeries();
        }
    }

    private void ClearSeries()
    {
        foreach (var s in TokenSeries.Concat(RuntimeSeries))
        {
            s.Timestamps = Array.Empty<long>();
            s.Values = Array.Empty<double>();
            s.LatestValue = 0;
        }
        foreach (var c in _tokenCounters.Values)
        {
            c.Timestamps.Clear();
            c.Values.Clear();
        }
    }

    private long GetSelectedSpanSeconds() => SelectedTimeRange switch
    {
        "5M" => 300,
        "15M" => 900,
        "1H" => 3600,
        "6H" => 21600,
        "24H" => 86400,
        "7D" => 604800,
        _ => 900
    };

    private void UpdateTimeWindowAndFetchHistory()
    {
        long spanSec = GetSelectedSpanSeconds();
        long nowNano = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
        if (_latestSampleNano > 0 && _latestSampleNano > nowNano - 86400_000_000_000L)
        {
            nowNano = Math.Max(nowNano, _latestSampleNano);
        }

        WindowEnd = nowNano;
        WindowStart = Math.Max(0, nowNano - (spanSec * 1_000_000_000L));
        RebuildTokenSeries();

        if (SelectedNode != null)
        {
            _ = FetchHistoricalTelemetryAsync(SelectedNode, WindowStart, WindowEnd);
        }
    }

    internal static IReadOnlyList<string> HistoryMetrics { get; } = new[]
    {
        "llm.tokens.uncached", "llm.tokens.cached", "llm.tokens.out",
        "py.cpu.total_pct", "py.mem.rss_bytes", "py.runtime.event_loop_lag_ms"
    };

    internal static LODPoint ToHistoryPoint(TimeSeriesPoint point) =>
        new(point.TimestampUnixNano, point.Value, point.MinValue, point.MaxValue);

    private async Task FetchHistoricalTelemetryAsync(NoxNodeModel node, long startNano, long endNano)
    {
        try
        {
            var client = _nodeManager.GetClient(node);
            DateTime start = DateTime.UnixEpoch.AddTicks(startNano / 100);
            DateTime end = DateTime.UnixEpoch.AddTicks(endNano / 100);
            var tasks = HistoryMetrics.Select(async metric =>
            {
                int budget = metric.StartsWith("llm.tokens.", StringComparison.Ordinal) ? 0 : 1200;
                async Task<IReadOnlyList<LODPoint>> Fetch(DateTime from, DateTime through, CancellationToken token)
                {
                    var response = await client.QueryTelemetryRangeAsync(new RangeQueryRequest
                    {
                        NodeId = node.Id,
                        MetricName = metric,
                        StartTimeUnixNano = (from - DateTime.UnixEpoch).Ticks * 100L,
                        EndTimeUnixNano = (through - DateTime.UnixEpoch).Ticks * 100L,
                        TargetPoints = (uint)budget
                    }, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: token);
                    return response.Points.Select(ToHistoryPoint).ToArray();
                }
                var points = await _historyCache.QueryAsync("noxchat", node.Id, metric, start, end, false,
                    Fetch, targetPoints: budget == 0 ? int.MaxValue : budget);
                return (Metric: metric, Points: points);
            });

            var responses = await Task.WhenAll(tasks);

            Dispatcher.UIThread.Post(() =>
            {
                if (SelectedNode != node || WindowStart != startNano || WindowEnd != endNano) return;
                foreach (var resp in responses)
                {
                    if (_tokenCounters.TryGetValue(resp.Metric, out var counter))
                    {
                        // Keep live samples newer than the history reply
                        long lastHist = resp.Points.Count > 0 ? resp.Points[^1].TimestampUnixNano : long.MinValue;
                        var liveTs = new List<long>();
                        var liveVals = new List<double>();
                        for (int i = 0; i < counter.Timestamps.Count; i++)
                        {
                            if (counter.Timestamps[i] > lastHist)
                            {
                                liveTs.Add(counter.Timestamps[i]);
                                liveVals.Add(counter.Values[i]);
                            }
                        }
                        counter.Timestamps.Clear();
                        counter.Values.Clear();
                        foreach (var p in resp.Points)
                        {
                            counter.Timestamps.Add(p.TimestampUnixNano);
                            counter.Values.Add(p.Value);
                        }
                        counter.Timestamps.AddRange(liveTs);
                        counter.Values.AddRange(liveVals);
                        continue;
                    }
                    var (series, isRss) = resp.Metric switch
                    {
                        "py.cpu.total_pct" => (_cpuSeries, false),
                        "py.mem.rss_bytes" => (_rssSeries, true),
                        "py.runtime.event_loop_lag_ms" => (_lagSeries, false),
                        _ => ((ChartSeriesModel?)null, false)
                    };
                    if (series == null) continue;

                    if (resp.Points.Count > 0)
                    {
                        var ts = new long[resp.Points.Count];
                        var vals = new double[resp.Points.Count];
                        for (int i = 0; i < resp.Points.Count; i++)
                        {
                            ts[i] = resp.Points[i].TimestampUnixNano;
                            vals[i] = isRss ? (resp.Points[i].Value / 1048576.0) : resp.Points[i].Value;
                        }
                        series.Timestamps = ts;
                        series.Values = vals;
                        series.LatestValue = vals[^1];
                    }
                }
                RebuildTokenSeries();
            });
        }
        catch { }
    }
    [ObservableProperty] private string _tokenThroughputSummary = "No data";
    [ObservableProperty] private string _tokenWindowSummary = "";
    [ObservableProperty] private string _tokenChartTitle = "LLM tokens per 30 s (uncached input / cached input / output)";
    [ObservableProperty] private string _processMemorySummary = "RSS: 0 MB · VMS: 0 MB";
    [ObservableProperty] private string _cpuSummary = "CPU: 0.0%";
    [ObservableProperty] private string _runtimeSummary = "Loop Lag: 0.0ms · Tasks: 0";

    public ObservableCollection<string> TimeRanges { get; } = new()
    {
        "5M", "15M", "1H", "6H", "24H", "7D"
    };

    [ObservableProperty] private long _windowStart;
    [ObservableProperty] private long _windowEnd;

    public ObservableCollection<ChartSeriesModel> TokenSeries { get; } = new();
    public ObservableCollection<ChartSeriesModel> RuntimeSeries { get; } = new();

    // Charted per bucket from NoxChat's cumulative counters (see TokenBuckets).
    private readonly ChartSeriesModel _tokensUncachedSeries = new("llm.tokens.uncached", "Uncached input", "#06B6D4");
    private readonly ChartSeriesModel _tokensCachedSeries = new("llm.tokens.cached", "Cached input", "#A855F7");
    private readonly ChartSeriesModel _tokensOutSeries = new("llm.tokens.out", "Output", "#10B981");

    private sealed class CounterHistory
    {
        public List<long> Timestamps { get; } = new();
        public List<double> Values { get; } = new();
    }

    private const int MaxCounterPoints = 20000;
    private readonly Dictionary<string, CounterHistory> _tokenCounters = new()
    {
        ["llm.tokens.uncached"] = new CounterHistory(),
        ["llm.tokens.cached"] = new CounterHistory(),
        ["llm.tokens.out"] = new CounterHistory(),
    };
    private long _latestSampleNano;

    private readonly ChartSeriesModel _cpuSeries = new("py.cpu.total_pct", "Process CPU %", "#F59E0B");
    private readonly ChartSeriesModel _rssSeries = new("py.mem.rss_bytes", "RSS Memory (MiB)", "#3B82F6");
    private readonly ChartSeriesModel _lagSeries = new("py.runtime.event_loop_lag_ms", "Event Loop Lag (ms)", "#EF4444");

    public NoxTelemetryTabViewModel(NoxNodeManager nodeManager, TelemetryHistoryCache historyCache)
    {
        _nodeManager = nodeManager;
        _historyCache = historyCache;
        SelectedNode = _nodeManager.Nodes.FirstOrDefault();

        TokenSeries.Add(_tokensUncachedSeries);
        TokenSeries.Add(_tokensCachedSeries);
        TokenSeries.Add(_tokensOutSeries);

        RuntimeSeries.Add(_cpuSeries);
        RuntimeSeries.Add(_rssSeries);
        RuntimeSeries.Add(_lagSeries);
    }

    public void OnTelemetrySampleReceived(NoxTelemetrySample sample)
    {
        if (SelectedNode == null) return;

        var dict = sample.Metrics.ToDictionary(k => k.Key, v => v.Value);
        _historyCache.Record("noxchat", SelectedNode.Id, sample.TimestampUnixNano, dict);

        long spanSec = GetSelectedSpanSeconds();
        long sampleNano = sample.TimestampUnixNano;
        _latestSampleNano = Math.Max(_latestSampleNano, sampleNano);
        WindowStart = Math.Max(0, sampleNano - (spanSec * 1_000_000_000L));
        WindowEnd = sampleNano;

        // Update live status summaries
        if (dict.TryGetValue("llm.tokens.out", out double tOut))
        {
            double cached = dict.GetValueOrDefault("llm.tokens.cached", 0);
            // NoxChat before 2026-11-26 had no uncached counter (and llm.tokens.in was the uncached part)
            double uncached = dict.TryGetValue("llm.tokens.uncached", out double u)
                ? u
                : Math.Max(0, dict.GetValueOrDefault("llm.tokens.in", 0) - cached);
            TokenThroughputSummary = FormatTokenSummary("Since NoxChat start", uncached, cached, tOut);
        }
        if (dict.TryGetValue("py.mem.rss_bytes", out double rss) && dict.TryGetValue("py.mem.vms_bytes", out double vms))
        {
            ProcessMemorySummary = $"RSS: {rss / 1048576.0:F1} MiB · VMS: {vms / 1048576.0:F1} MiB";
        }
        if (dict.TryGetValue("py.cpu.total_pct", out double cpu))
        {
            CpuSummary = $"CPU: {cpu:F1}%";
        }
        if (dict.TryGetValue("py.runtime.event_loop_lag_ms", out double lag) && dict.TryGetValue("py.runtime.asyncio_tasks", out double tasks))
        {
            RuntimeSummary = $"Loop Lag: {lag:F1}ms · Tasks: {tasks:N0}";
        }

        // Token counters: keep the cumulative samples, chart them per bucket
        foreach (var (metric, counter) in _tokenCounters)
        {
            if (!dict.TryGetValue(metric, out double v)) continue;
            counter.Timestamps.Add(sample.TimestampUnixNano);
            counter.Values.Add(v);
            if (counter.Timestamps.Count > MaxCounterPoints)
            {
                int drop = counter.Timestamps.Count - MaxCounterPoints;
                counter.Timestamps.RemoveRange(0, drop);
                counter.Values.RemoveRange(0, drop);
            }
        }
        RebuildTokenSeries();

        // Append to series buffers (timestamps in nanoseconds)

        AppendSampleToSeries(_cpuSeries, sample.TimestampUnixNano, dict.GetValueOrDefault("py.cpu.total_pct", 0));
        AppendSampleToSeries(_rssSeries, sample.TimestampUnixNano, dict.GetValueOrDefault("py.mem.rss_bytes", 0) / 1048576.0);
        AppendSampleToSeries(_lagSeries, sample.TimestampUnixNano, dict.GetValueOrDefault("py.runtime.event_loop_lag_ms", 0));
    }

    private static string FormatTokenSummary(string prefix, double uncached, double cached, double output)
    {
        double input = uncached + cached;
        string hit = input > 0 ? $" ({cached * 100 / input:F0}% cached)" : "";
        return $"{prefix}: {TokenBuckets.Format(uncached)} uncached · {TokenBuckets.Format(cached)} cached{hit} · {TokenBuckets.Format(output)} out";
    }

    /// <summary>Re-derives the per-bucket token series and the window totals from the cumulative counters.</summary>
    private void RebuildTokenSeries()
    {
        if (WindowEnd <= WindowStart) return;
        long bucketSec = TokenBuckets.BucketSecondsFor(GetSelectedSpanSeconds());
        long bucketNanos = bucketSec * 1_000_000_000L;
        TokenChartTitle = $"LLM tokens per {TokenBuckets.BucketLabel(bucketSec)} (uncached input / cached input / output)";
        var totals = new Dictionary<string, double>();
        foreach (var (series, metric) in new[]
                 {
                     (_tokensUncachedSeries, "llm.tokens.uncached"),
                     (_tokensCachedSeries, "llm.tokens.cached"),
                     (_tokensOutSeries, "llm.tokens.out"),
                 })
        {
            var c = _tokenCounters[metric];
            var (ts, vals) = TokenBuckets.FromCumulative(c.Timestamps, c.Values, WindowStart, WindowEnd, bucketNanos);
            series.Timestamps = ts;
            series.Values = vals;
            series.LatestValue = vals.Length > 0 ? vals[^1] : 0;
            totals[metric] = TokenBuckets.Increase(c.Timestamps, c.Values, WindowStart, WindowEnd);
        }
        TokenWindowSummary = FormatTokenSummary($"Last {SelectedTimeRange}",
            totals["llm.tokens.uncached"], totals["llm.tokens.cached"], totals["llm.tokens.out"]);
    }

    private static void AppendSampleToSeries(ChartSeriesModel series, long timestampNano, double value)
    {
        var tsList = series.Timestamps.ToList();
        var valList = series.Values.ToList();

        tsList.Add(timestampNano);
        valList.Add(value);

        // Limit to 1200 points in memory
        if (tsList.Count > 1200)
        {
            tsList.RemoveAt(0);
            valList.RemoveAt(0);
        }

        series.Timestamps = tsList.ToArray();
        series.Values = valList.ToArray();
        series.LatestValue = value;
    }
}
