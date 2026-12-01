using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MadTOM.Services;

namespace MADTOM.Plugins.NoxAI.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly NoxNodeManager _nodeManager;
    private readonly TelemetryHistoryCache _historyCache;
    private readonly LogChunkCache _logCache;
    private readonly NoxApiCallChunkCache _apiCache;
    private readonly NoxChatExplorerCache _chatCache;
    private readonly NoxCacheSettingsStore _cacheStore;

    [ObservableProperty] private int _selectedWorkspaceTabIndex;
    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private bool _isSettingsModalOpen;
    [ObservableProperty] private bool _isZstdDiagnosticsOpen;
    [ObservableProperty] private string _connectionStatusBadge = "• OFFLINE";
    [ObservableProperty] private string _liveCompressionRatio = "Zstd: 1.0x";
    [ObservableProperty] private string _zstdSummary = "0 B";
    [ObservableProperty] private System.Collections.Generic.IReadOnlyList<CompressionDiagnosticRow> _compressionRows = System.Array.Empty<CompressionDiagnosticRow>();
    [ObservableProperty] private System.Collections.Generic.IReadOnlyList<CompressionDiagnosticRow> _transportCompressionRows = System.Array.Empty<CompressionDiagnosticRow>();
    private NoxNodeStatusResponse? _lastStatusResponse;
    private CancellationTokenSource? _zstdModalRefreshCts;

    public ObservableCollection<NoxNodeModel> ActiveNodes { get; } = new();

    public NoxChatExplorerCache ChatCache => _chatCache;

    public NoxTelemetryTabViewModel TelemetryTab { get; }
    public DirectChatTabViewModel DirectChatTab { get; }
    public MemoriesRagTabViewModel MemoriesRagTab { get; }
    public TipsTabViewModel TipsTab { get; }
    public SandboxTabViewModel SandboxTab { get; }
    public AutomationTabViewModel AutomationTab { get; }
    public UserQuotasTabViewModel UserQuotasTab { get; }
    public AgySessionsTabViewModel AgySessionsTab { get; }
    public SearchLabTabViewModel SearchLabTab { get; }
    public MediaLibraryTabViewModel MediaLibraryTab { get; }
    public ChatFilesTabViewModel ChatFilesTab { get; }
    public ActiveJobsTabViewModel ActiveJobsTab { get; }
    public RawLogsApiTabViewModel RawLogsApiTab { get; }
    public NoxSettingsViewModel SettingsViewModel { get; }

    public MainViewModel()
    {
        _cacheStore = new NoxCacheSettingsStore();
        var cacheSettings = _cacheStore.Load();

        _historyCache = new TelemetryHistoryCache(cacheSettings.StreamedRetentionMinutes);
        _historyCache.Configure(
            cacheSettings.StreamedRetentionMinutes,
            cacheSettings.StreamedContentLimitMiB * 1048576L,
            cacheSettings.StoredQueryLimitMiB * 1048576L,
            cacheSettings.StoredQueryRetentionSeconds);
        _logCache = new LogChunkCache(cacheSettings.LogAndApiCacheLimitMiB * 1048576L, cacheSettings.LogAndApiDecodedChunkLimit);
        _apiCache = new NoxApiCallChunkCache(
            cacheSettings.LogAndApiCacheLimitMiB * 1048576L / 2,
            cacheSettings.LogAndApiDecodedChunkLimit / 2,
            targetChunkRecords: 96);
        _chatCache = new NoxChatExplorerCache(
            cacheSettings.ChatExplorerCacheLimitMiB * 1048576L,
            cacheSettings.ChatExplorerMaxChats);

        _nodeManager = new NoxNodeManager();

        TelemetryTab = new NoxTelemetryTabViewModel(_nodeManager, _historyCache);
        DirectChatTab = new DirectChatTabViewModel(_nodeManager);
        MemoriesRagTab = new MemoriesRagTabViewModel(_nodeManager);
        TipsTab = new TipsTabViewModel(_nodeManager);
        SandboxTab = new SandboxTabViewModel(_nodeManager);
        AutomationTab = new AutomationTabViewModel(_nodeManager);
        UserQuotasTab = new UserQuotasTabViewModel(_nodeManager);
        AgySessionsTab = new AgySessionsTabViewModel(_nodeManager);
        MediaLibraryTab = new MediaLibraryTabViewModel(_nodeManager);
        ChatFilesTab = new ChatFilesTabViewModel(_nodeManager);
        ActiveJobsTab = new ActiveJobsTabViewModel(_nodeManager);
        RawLogsApiTab = new RawLogsApiTabViewModel(_nodeManager, _logCache, _apiCache, _chatCache);
        SearchLabTab = new SearchLabTabViewModel(_nodeManager, () => RawLogsApiTab?.SelectedChatGroup?.ChatId);
        SettingsViewModel = new NoxSettingsViewModel(_nodeManager, _historyCache, _logCache, _apiCache, _cacheStore, startDiscovery: true, chatCache: _chatCache);

        SettingsViewModel.SpoolNodeProvider = () => SelectedNode;
        SettingsViewModel.ChatListLoader = RawLogsApiTab.LoadAllChatsAsync;
        SettingsViewModel.LogsPreloaded += nodeId =>
        {
            if (RawLogsApiTab.NodeId == nodeId) _ = RawLogsApiTab.LoadLogHistoryAsync();
        };
        SettingsViewModel.SpoolPreloaded += nodeId =>
        {
            if (RawLogsApiTab.NodeId == nodeId) _ = RawLogsApiTab.LoadApiCallListAsync();
        };

        SandboxTab.IsTabActive = SelectedWorkspaceTabIndex == 4;
        AutomationTab.IsTabActive = SelectedWorkspaceTabIndex == 5;
        MediaLibraryTab.IsTabActive = SelectedWorkspaceTabIndex == 6;
        ChatFilesTab.IsTabActive = SelectedWorkspaceTabIndex == 7;
        RawLogsApiTab.IsTabActive = SelectedWorkspaceTabIndex == 9;
        UserQuotasTab.IsTabActive = SelectedWorkspaceTabIndex == 10;
        AgySessionsTab.IsTabActive = SelectedWorkspaceTabIndex == 11;
        SearchLabTab.IsTabActive = SelectedWorkspaceTabIndex == 12;

        RefreshActiveNodes();

        SettingsViewModel.CloseRequested += () => IsSettingsModalOpen = false;
        _nodeManager.NodesChanged += () => Dispatcher.UIThread.Post(RefreshActiveNodes);
        _nodeManager.NodeSettingsChanged += updated => Dispatcher.UIThread.Post(() =>
        {
            for (int i = 0; i < ActiveNodes.Count; i++)
            {
                if (ActiveNodes[i].Id.Equals(updated.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ActiveNodes[i] = updated;
                    break;
                }
            }
            if (SelectedNode != null && SelectedNode.Id.Equals(updated.Id, StringComparison.OrdinalIgnoreCase))
            {
                SelectedNode = updated;
                RawLogsApiTab.ApplyNodeSettings(updated);
            }
        });

        StartBackgroundStatusLoop();
    }

    private void RefreshActiveNodes()
    {
        string? prevSelectedId = SelectedNode?.Id;
        ActiveNodes.Clear();
        foreach (var node in _nodeManager.Nodes)
        {
            ActiveNodes.Add(node);
        }

        if (prevSelectedId != null)
        {
            SelectedNode = ActiveNodes.FirstOrDefault(n => n.Id.Equals(prevSelectedId, StringComparison.OrdinalIgnoreCase));
        }

        if (SelectedNode == null)
        {
            SelectedNode = ActiveNodes.FirstOrDefault();
        }

        if (ActiveNodes.Count == 0)
        {
            ConnectionStatusBadge = "• NO NODES";
        }
    }

    private CancellationTokenSource? _stateStreamCts;
    private readonly CancellationTokenSource _statusLoopCts = new();
    private bool _probeReachable;

    partial void OnIsZstdDiagnosticsOpenChanged(bool value)
    {
        _zstdModalRefreshCts?.Cancel();
        _zstdModalRefreshCts?.Dispose();
        _zstdModalRefreshCts = null;

        if (value)
        {
            RefreshCompressionDiagnostics();
            var cts = new CancellationTokenSource();
            _zstdModalRefreshCts = cts;
            var ct = cts.Token;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try { await Task.Delay(1500, ct); }
                    catch (OperationCanceledException) { break; }
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && IsZstdDiagnosticsOpen)
                            RefreshCompressionDiagnostics();
                    });
                }
            }, ct);
        }
    }

    partial void OnSelectedWorkspaceTabIndexChanged(int value)
    {
        if (SearchLabTab != null) SearchLabTab.IsTabActive = value == 12;
        if (AgySessionsTab != null) AgySessionsTab.IsTabActive = value == 11;
        if (UserQuotasTab != null) UserQuotasTab.IsTabActive = value == 10;
        if (RawLogsApiTab != null) RawLogsApiTab.IsTabActive = value == 9;
        if (ChatFilesTab != null) ChatFilesTab.IsTabActive = value == 7;
        if (MediaLibraryTab != null)
        {
            MediaLibraryTab.IsTabActive = value == 6;
        }
        if (AutomationTab != null)
        {
            AutomationTab.IsTabActive = value == 5;
        }
        if (SandboxTab != null)
        {
            SandboxTab.IsTabActive = value == 4;
        }
    }

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        _probeReachable = false;
        _lastStatusResponse = null;
        _stateStreamCts?.Cancel();
        _stateStreamCts?.Dispose();
        _stateStreamCts = null;

        if (TelemetryTab != null) TelemetryTab.SelectedNode = value;
        if (DirectChatTab != null) DirectChatTab.SelectedNode = value;
        if (MemoriesRagTab != null) MemoriesRagTab.SelectedNode = value;
        if (TipsTab != null) TipsTab.SelectedNode = value;
        if (SandboxTab != null) SandboxTab.SelectedNode = value;
        if (AutomationTab != null) AutomationTab.SelectedNode = value;
        if (UserQuotasTab != null) UserQuotasTab.SelectedNode = value;
        if (AgySessionsTab != null) AgySessionsTab.SelectedNode = value;
        if (SearchLabTab != null) SearchLabTab.SelectedNode = value;
        if (MediaLibraryTab != null) MediaLibraryTab.SelectedNode = value;
        if (ChatFilesTab != null) ChatFilesTab.SelectedNode = value;
        if (ActiveJobsTab != null) ActiveJobsTab.SelectedNode = value;
        if (RawLogsApiTab != null) RawLogsApiTab.SelectedNode = value;

        if (value == null)
        {
            ConnectionStatusBadge = "• NO NODES";
        }
        else
        {
            ConnectionStatusBadge = "• CONNECTING";
            _stateStreamCts = new CancellationTokenSource();
            StartStateStreamLoop(value, _stateStreamCts.Token);
        }
    }

    private void StartStateStreamLoop(NoxNodeModel node, CancellationToken ct)
    {
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var client = _nodeManager.GetClient(node);
                    using var call = client.SubscribeState(new NoxStateSubscriptionRequest { NodeId = node.Id }, cancellationToken: ct);

                    await call.ResponseHeadersAsync.WaitAsync(ct);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && SelectedNode == node)
                            ConnectionStatusBadge = "• STREAMING";
                    });

                    while (await call.ResponseStream.MoveNext(ct))
                    {
                        var chunk = call.ResponseStream.Current;
                        if (chunk == null || chunk.ZstdPayload.IsEmpty) continue;

                        try
                        {
                            byte[] raw = ZstdCodec.Decode(chunk.ZstdPayload.Span, (int)chunk.DecodedSize);
                            var payload = NoxStateChunkPayload.Parser.ParseFrom(raw);

                            Dispatcher.UIThread.Post(() =>
                            {
                                if (ct.IsCancellationRequested || SelectedNode != node) return;
                                if (payload.TelemetrySamples.Count > 0)
                                {
                                    foreach (var sample in payload.TelemetrySamples)
                                    {
                                        TelemetryTab.OnTelemetrySampleReceived(sample);
                                    }
                                }
                                if (payload.JobEvents.Count > 0)
                                {
                                    foreach (var job in payload.JobEvents)
                                    {
                                        ActiveJobsTab.OnJobEventReceived(job);
                                    }
                                }
                                if (payload.LiveTurnEvents.Count > 0)
                                {
                                    foreach (var turn in payload.LiveTurnEvents)
                                    {
                                        DirectChatTab.OnTurnEventReceived(turn);
                                    }
                                }
                            });
                        }
                        catch
                        {
                            // Ignore decompression errors on malformed chunks
                        }
                    }
                    if (!ct.IsCancellationRequested)
                        throw new System.IO.IOException("State stream ended");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // Delay before reconnecting to avoided tight spinning on failure
                    try { await Task.Delay(3000, ct); } catch { break; }
                }
            }
        }, ct);
    }

    [RelayCommand]
    public void OpenSettings()
    {
        SettingsViewModel.RefreshNodesList();
        SettingsViewModel.RefreshCacheStats();
        IsSettingsModalOpen = true;
    }

    [RelayCommand]
    public void OpenZstdDiagnostics()
    {
        RefreshCompressionDiagnostics();
        IsZstdDiagnosticsOpen = true;
    }

    [RelayCommand]
    public void RefreshZstdDiagnostics()
    {
        RefreshCompressionDiagnostics();
    }

    [RelayCommand]
    public void CloseZstdDiagnostics()
    {
        IsZstdDiagnosticsOpen = false;
    }

    private static string Ratio(long decoded, long encoded) => encoded > 0
        ? ((double)decoded / encoded).ToString("0.00", CultureInfo.InvariantCulture) + "×" : "—";

    private static CompressionDiagnosticRow MemoryRow(
        string name,
        string state,
        long retained,
        long encoded,
        long decoded,
        string countText,
        long? quotaBytes = null)
    {
        string retainedText = quotaBytes is > 0
            ? $"~{ClientCompressionSnapshot.FormatBytes(retained)} / {ClientCompressionSnapshot.FormatBytes(quotaBytes.Value)}"
            : $"~{ClientCompressionSnapshot.FormatBytes(retained)}";
        return new(
            name,
            state,
            ClientCompressionSnapshot.FormatBytes(decoded),
            ClientCompressionSnapshot.FormatBytes(encoded),
            Ratio(decoded, encoded),
            countText,
            "—",
            retainedText);
    }

    private void UpdateLiveCompressionBadge()
    {
        long clientComp = _logCache.TotalCompressedBytes + _apiCache.TotalCompressedBytes + _chatCache.TotalCompressedBytes;
        long clientRaw = _logCache.TotalRawBytes + _apiCache.TotalRawBytes + _chatCache.TotalRawBytes;
        if (clientComp > 0 && clientRaw > 0)
        {
            double ratio = (double)clientRaw / clientComp;
            LiveCompressionRatio = $"Zstd: {ratio:F1}x ({ClientCompressionSnapshot.FormatBytes(clientComp)})";
            return;
        }

        if (_lastStatusResponse != null && _lastStatusResponse.TransportStats.Count > 0 && _lastStatusResponse.TransportStats[0].ZstdBytes > 0)
        {
            var s = _lastStatusResponse.TransportStats[0];
            double ratio = (double)s.DecodedZstdBytes / s.ZstdBytes;
            LiveCompressionRatio = $"Zstd: {ratio:F1}x ({s.ZstdBatches} batches)";
            return;
        }

        LiveCompressionRatio = "Zstd: 1.0x";
    }

    public void RefreshCompressionDiagnostics()
    {
        var usage = _historyCache.GetUsage(1);

        string logState = _logCache.TotalCompressedBytes > 0
            ? $"Zstd ({_logCache.CompressedChunkCount} blk, {_logCache.DecodedChunkCount} hot)"
            : "Empty";

        string apiAttachmentSuffix = _apiCache.TotalAttachmentBytes > 0
            ? $" + {ClientCompressionSnapshot.FormatBytes(_apiCache.TotalAttachmentBytes)} img"
            : string.Empty;
        string apiState = _apiCache.TotalCompressedBytes > 0
            ? $"Zstd ({_apiCache.CompressedChunkCount} blk, {_apiCache.DecodedChunkCount} hot){apiAttachmentSuffix}"
            : "Empty";

        string chatAttachmentSuffix = _chatCache.TotalAttachmentBytes > 0
            ? $" + {ClientCompressionSnapshot.FormatBytes(_chatCache.TotalAttachmentBytes)} img"
            : string.Empty;
        string chatState = _chatCache.TotalCompressedBytes > 0
            ? $"Zstd ({_chatCache.CachedChatCount}/{_chatCache.MaxChats} chats, {_chatCache.CompressedBlockCount} blk){chatAttachmentSuffix}"
            : $"Empty (0/{_chatCache.MaxChats} chats)";
        string chatCountText = _chatCache.EvictedChatCount > 0
            ? $"{_chatCache.TotalCallCount:N0} calls · {_chatCache.EvictedChatCount:N0} evict"
            : $"{_chatCache.TotalCallCount:N0} calls · {_chatCache.CachedChatCount} chats";

        var rows = new System.Collections.Generic.List<CompressionDiagnosticRow>
        {
            MemoryRow("Memory · live history", usage.LiveZstdBytes > 0 ? "Zstd + raw" : "Raw",
                usage.LiveBytes, usage.LiveZstdBytes, usage.LiveZstdRawBytes, usage.LivePoints.ToString("N0"), _historyCache.LiveLimitBytes),
            MemoryRow("Memory · stored queries", usage.StoredZstdBytes > 0 ? "Zstd" : "Empty",
                usage.StoredBytes, usage.StoredZstdBytes, usage.StoredZstdRawBytes, usage.StoredPoints.ToString("N0"), _historyCache.StoredLimitBytes),
            MemoryRow("Memory · log chunk cache", logState,
                _logCache.StorageBytes, _logCache.TotalCompressedBytes, _logCache.TotalRawBytes, _logCache.TotalRecordCount.ToString("N0"), _logCache.MaxCacheBytes),
            MemoryRow("Memory · raw api call cache", apiState,
                _apiCache.StorageBytes, _apiCache.TotalCompressedBytes, _apiCache.TotalRawBytes, _apiCache.TotalRecordCount.ToString("N0"), _apiCache.MaxCacheBytes),
            MemoryRow("Memory · chat explorer cache", chatState,
                _chatCache.StorageBytes, _chatCache.TotalCompressedBytes, _chatCache.TotalRawBytes, chatCountText, _chatCache.MaxCacheBytes),
        };

        long totalRetained = usage.TotalBytes + _logCache.StorageBytes + _apiCache.StorageBytes + _chatCache.StorageBytes;
        long totalCompressed = usage.LiveZstdBytes + usage.StoredZstdBytes + _logCache.TotalCompressedBytes + _apiCache.TotalCompressedBytes + _chatCache.TotalCompressedBytes;
        long totalRaw = usage.LiveZstdRawBytes + usage.StoredZstdRawBytes + _logCache.TotalRawBytes + _apiCache.TotalRawBytes + _chatCache.TotalRawBytes;
        long totalCount = usage.LivePoints + usage.StoredPoints + _logCache.TotalRecordCount + _apiCache.TotalRecordCount + _chatCache.TotalCallCount;
        long totalQuota = _historyCache.LiveLimitBytes + _historyCache.StoredLimitBytes + _logCache.MaxCacheBytes + _apiCache.MaxCacheBytes + _chatCache.MaxCacheBytes;

        rows.Add(MemoryRow("Memory · total", totalCompressed > 0 ? "Zstd active" : "Raw",
            totalRetained, totalCompressed, totalRaw, totalCount.ToString("N0"), totalQuota));

        ZstdSummary = totalCompressed > 0
            ? $"{ClientCompressionSnapshot.FormatBytes(totalCompressed)} ({Ratio(totalRaw, totalCompressed)})"
            : ClientCompressionSnapshot.FormatBytes(totalCompressed);
        CompressionRows = rows;
        UpdateLiveCompressionBadge();

        var transportRows = new System.Collections.Generic.List<CompressionDiagnosticRow>();
        string endpoint = SelectedNode?.Endpoint ?? "NoxChat";
        if (_lastStatusResponse != null && _lastStatusResponse.TransportStats.Count > 0)
        {
            foreach (var s in _lastStatusResponse.TransportStats)
            {
                long zstdBytes = (long)Math.Min(s.ZstdBytes, (ulong)long.MaxValue);
                long decodedBytes = (long)Math.Min(s.DecodedZstdBytes, (ulong)long.MaxValue);
                long rawBytes = (long)Math.Min(s.RawBytes, (ulong)long.MaxValue);

                transportRows.Add(new CompressionDiagnosticRow(
                    $"{endpoint} · {s.NodeId} → probe · {s.Mode}",
                    s.ZstdBatches > 0 ? "Zstd observed" : "No zstd seen",
                    ClientCompressionSnapshot.FormatBytes(decodedBytes),
                    ClientCompressionSnapshot.FormatBytes(zstdBytes),
                    Ratio(decodedBytes, zstdBytes),
                    $"{s.ZstdBatches:N0}/{s.Batches:N0}",
                    s.RawBytesSupported ? ClientCompressionSnapshot.FormatBytes(rawBytes) : "—",
                    s.RawBytesSupported ? ClientCompressionSnapshot.FormatBytes(rawBytes + zstdBytes) : "—"
                ));
            }
        }
        else
        {
            transportRows.Add(new CompressionDiagnosticRow($"{endpoint} · daemon → probe", "Awaiting data", "—", "—", "—", "0"));
        }

        if (SelectedNode != null)
        {
            var rx = _nodeManager.GetTransportCounter(SelectedNode.Id).Snapshot();
            if (rx.Messages > 0)
            {
                transportRows.Add(new CompressionDiagnosticRow(
                    $"{endpoint} · probe → client (gRPC RX)",
                    rx.CompressedMessages > 0 ? "Zstd active" : "Raw so far",
                    ClientCompressionSnapshot.FormatBytes(rx.Decoded),
                    ClientCompressionSnapshot.FormatBytes(rx.Encoded),
                    Ratio(rx.Decoded, rx.Encoded),
                    $"{rx.CompressedMessages:N0}/{rx.Messages:N0}",
                    ClientCompressionSnapshot.FormatBytes(rx.Raw),
                    ClientCompressionSnapshot.FormatBytes(rx.Raw + rx.Encoded)
                ));
            }
        }
        TransportCompressionRows = transportRows;
    }

    private void StartBackgroundStatusLoop()
    {
        var ct = _statusLoopCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                var node = SelectedNode;
                try
                {
                    if (node != null)
                    {
                        var client = _nodeManager.GetClient(node);
                        var status = await client.GetNodeStatusAsync(new NoxNodeStatusRequest { NodeId = node.Id },
                            deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: ct);
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (ct.IsCancellationRequested || SelectedNode != node) return;
                            bool recovered = !_probeReachable || (_lastStatusResponse?.BotRunning == false && status.BotRunning);
                            _probeReachable = true;
                            _lastStatusResponse = status;
                            ConnectionStatusBadge = status.BotRunning ? "• RUNNING" : "• PROBE READY";
                            _ = RawLogsApiTab.RecoverHistoryAfterConnectionAsync(force: recovered);
                            UpdateLiveCompressionBadge();

                            if (IsZstdDiagnosticsOpen)
                            {
                                Dispatcher.UIThread.Post(RefreshCompressionDiagnostics);
                            }
                        });
                    }
                    else
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (ct.IsCancellationRequested || SelectedNode != null) return;
                            ConnectionStatusBadge = "• NO NODES";
                            UpdateLiveCompressionBadge();
                        });
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ct.IsCancellationRequested || SelectedNode != node) return;
                        _probeReachable = false;
                        RawLogsApiTab.MarkHistoryRecoveryNeeded();
                        ConnectionStatusBadge = "• OFFLINE";
                        UpdateLiveCompressionBadge();
                    });
                }
                try { await Task.Delay(5000, ct); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    public void Dispose()
    {
        _zstdModalRefreshCts?.Cancel();
        _zstdModalRefreshCts?.Dispose();
        _zstdModalRefreshCts = null;
        _statusLoopCts.Cancel();
        _statusLoopCts.Dispose();
        _stateStreamCts?.Cancel();
        _stateStreamCts?.Dispose();
        _stateStreamCts = null;
        SandboxTab.Dispose();
        AutomationTab.Dispose();
        UserQuotasTab.Dispose();
        AgySessionsTab.Dispose();
        SearchLabTab.Dispose();
        RawLogsApiTab.Dispose();
    }
}
