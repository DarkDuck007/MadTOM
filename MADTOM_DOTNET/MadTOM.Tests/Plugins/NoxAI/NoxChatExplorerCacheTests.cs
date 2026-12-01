using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MADTOM.Plugins.NoxAI.ViewModels;
using MADTOM.Plugins.Telemetry.Proto.V1;
using MadTOM.Services;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

[Collection("Sequential")]
public class NoxChatExplorerCacheTests
{
    private const string RealisticSystemPrompt =
        "You are Nox, an autonomous multimodal assistant integrated with MADTOM Studio.\n\n" +
        "CURRENT CHAT CONTEXT:\n" +
        "• Type: Group Chat ('Engineering HQ').\n" +
        "• Clock: UTC.\n\n" +
        "CONVERSATION GUIDELINES:\n" +
        "- Keep answers crisp, accurate, and grounded in system telemetry.\n" +
        "- Never invent metrics; cite exact timestamps and sequence ranges.\n\n" +
        "RELEVANT RECALLED MEMORIES:\n" +
        "• [mem-101] Telemetry collector runs Pebble TSDB with Zstd chunked WAL spooling.\n" +
        "• [mem-102] NoxChat probe exposes Ed25519/HMAC-SHA256 authenticated gRPC streams.\n" +
        "• [mem-103] Sandbox VMs run on Firecracker with snapshot backups and quota tracking.\n";

    private static RawApiCallItemModel BuildChatTurnModel(int turnIndex, StringBuilder rollingHistory, string chatTitle = "Engineering HQ")
    {
        rollingHistory.AppendLine($"[2026/11/28 00:{turnIndex % 60:D2}:00 UTC] [#10{turnIndex} Alice (@alice)]: Status check on subsystem #{turnIndex} — how is Zstd block merging performing?");
        string userContent = $"Group Chat: '{chatTitle}'\n{rollingHistory}";
        string replyBody = $"Subsystem #{turnIndex} nominal: merged Zstd frames holding steady with zero uncompressed heap leakage.";
        rollingHistory.AppendLine($"[2026/11/28 00:{turnIndex % 60:D2}:02 UTC] [#20{turnIndex} Nox (You) -> #10{turnIndex}]: {replyBody}");

        string reqJson = $"{{\"model\":\"gemini-2.5-pro\",\"messages\":[{{\"role\":\"system\",\"content\":{System.Text.Json.JsonSerializer.Serialize(RealisticSystemPrompt)}}},{{\"role\":\"user\",\"content\":{System.Text.Json.JsonSerializer.Serialize(userContent)}}}]}}";
        string respJson = $"{{\"content\":{System.Text.Json.JsonSerializer.Serialize($"<thought>Checking metrics for turn {turnIndex}.</thought><reply to=\"10{turnIndex}\">{replyBody}</reply>")}}}";

        var model = new RawApiCallItemModel
        {
            CallId = $"call_{turnIndex:D4}",
            Caller = "main_agent",
            Model = "gemini-2.5-pro",
            ChatName = chatTitle,
            TimestampUnixNano = 1_700_000_000_000_000_000L + (turnIndex * 1_000_000_000L),
            TimestampText = $"2026-11-28 00:{turnIndex % 60:D2}:02.000",
            DurationMs = 240,
            PromptTokens = (uint)(800 + turnIndex * 45),
            CompletionTokens = 38,
            RequestJson = RawLogsApiTabViewModel.FormatJsonForDisplay(reqJson),
            ResponseJson = RawLogsApiTabViewModel.FormatJsonForDisplay(respJson),
            IsDetailsLoaded = true
        };
        model.ReplaceParsedTurns(NoxChatSessionParser.Parse(model));
        return model;
    }

    [Fact]
    public void WaveLoadsCoalesceIntoMergedZstdBlock_AchievingVeryHighPlaintextCompressionRatio()
    {
        var cache = new NoxChatExplorerCache();
        Assert.Equal(10, cache.MaxChats);

        var history = new StringBuilder();
        var allTurns = new List<RawApiCallItemModel>();
        for (int i = 0; i < 48; i++)
        {
            allTurns.Add(BuildChatTurnModel(i, history));
        }

        // Feed in waves of 12, 16, 20 (matching LoadChatCallDetailsAsync progressive waves)
        cache.PutChatCalls("node-1", "id:-100", allTurns.GetRange(0, 12));
        cache.PutChatCalls("node-1", "id:-100", allTurns.GetRange(12, 16));
        cache.PutChatCalls("node-1", "id:-100", allTurns.GetRange(28, 20));

        // All 48 turns (< 128 TargetCallsPerBlock) coalesce into 1 unified Zstd block!
        Assert.Equal(1, cache.CachedChatCount);
        Assert.Equal(1, cache.CompressedBlockCount);
        Assert.Equal(48, cache.TotalCallCount);
        Assert.Equal(0, cache.DecodedBlockCount); // inactive chat keeps 0 decoded blocks on heap

        // Multi-turn repetitive chat plaintext + parsed turns should compress dramatically (> 20x)
        Assert.True(cache.Ratio > 20.0, $"Expected >20x plaintext Zstd compression ratio on merged chat history, got {cache.Ratio:F2}x ({cache.TotalRawBytes} raw -> {cache.TotalCompressedBytes} zstd)");
    }

    [Fact]
    public void TopXChatsDefault10_AndConfigurableLimit_EvictsOldestChatsFirst()
    {
        var cache = new NoxChatExplorerCache(); // Default MaxChats = 10
        Assert.Equal(10, NoxChatExplorerCache.DefaultMaxChats);
        Assert.Equal(10, cache.MaxChats);

        // Insert 12 chats sequentially: chat_1 is oldest, chat_12 is newest
        for (int c = 1; c <= 12; c++)
        {
            var history = new StringBuilder();
            var calls = new[] { BuildChatTurnModel(c, history, $"Chat #{c}") };
            cache.PutChatCalls("node-1", $"id:{c}", calls);
        }

        Assert.Equal(10, cache.CachedChatCount);
        Assert.Equal(2, cache.EvictedChatCount);
        Assert.False(cache.HasChat("node-1", "id:1")); // oldest evicted
        Assert.False(cache.HasChat("node-1", "id:2")); // second oldest evicted
        Assert.True(cache.HasChat("node-1", "id:3"));
        Assert.True(cache.HasChat("node-1", "id:12"));

        // Reconfigure Top X chats down to 4 -> evicts oldest remaining (3..8), retains newest 4 (9..12)
        cache.Configure(64L * 1024 * 1024, maxChats: 4);
        Assert.Equal(4, cache.MaxChats);
        Assert.Equal(4, cache.CachedChatCount);
        Assert.False(cache.HasChat("node-1", "id:8"));
        Assert.True(cache.HasChat("node-1", "id:9"));
        Assert.True(cache.HasChat("node-1", "id:12"));
    }

    [Fact]
    public void MemoryLimitEviction_EvictsOldestChatsWhenByteQuotaExceeded()
    {
        // Tight 96 KiB quota with high MaxChats=50 so eviction is driven purely by memory budget
        var cache = new NoxChatExplorerCache(maxCacheBytes: 96 * 1024, maxChats: 50);
        var rng = new Random(42);

        for (int c = 1; c <= 10; c++)
        {
            // High-entropy unique payload (~24 KiB per chat) so 10 chats (~240 KiB) exceed 96 KiB quota
            byte[] entropy = new byte[18 * 1024];
            rng.NextBytes(entropy);
            string uniquePayload = Convert.ToBase64String(entropy);

            var call = new RawApiCallItemModel
            {
                CallId = $"c_{c}",
                TimestampUnixNano = c * 1000L,
                ChatName = $"Chat {c}",
                RequestJson = $"{{\"messages\":[{{\"role\":\"user\",\"content\":\"{uniquePayload}\"}}]}} ",
                ResponseJson = "{\"content\":\"ok\"}",
                IsDetailsLoaded = true
            };
            cache.PutChatCalls("node-1", $"id:{c}", new[] { call });
        }

        Assert.True(cache.StorageBytes <= cache.MaxCacheBytes, $"StorageBytes ({cache.StorageBytes}) exceeded MaxCacheBytes ({cache.MaxCacheBytes})");
        Assert.True(cache.EvictedChatCount > 0);
        Assert.False(cache.HasChat("node-1", "id:1")); // oldest evicted
        Assert.True(cache.HasChat("node-1", "id:10")); // newest retained
    }

    [Fact]
    public void BinaryImagesAndInlineDataUris_AreDeduplicatedOutsidePlaintextZstd_AndRoundTripLosslessly()
    {
        var cache = new NoxChatExplorerCache();
        byte[] fakeImage = new byte[8192];
        new Random(7).NextBytes(fakeImage);
        string b64 = Convert.ToBase64String(fakeImage);
        string hash = Convert.ToHexString(SHA256.HashData(fakeImage));
        string dataUri = $"data:image/jpeg;base64,{b64}";

        var turns = new List<RawApiCallItemModel>();
        var history = new StringBuilder();
        for (int i = 0; i < 10; i++)
        {
            var m = BuildChatTurnModel(i, history);
            // Embed the exact same 8 KiB image both as inline base64 in RequestJson AND in Images across 10 steps
            m.RequestJson = $"{{\"messages\":[{{\"role\":\"user\",\"content\":[{{\"type\":\"text\",\"text\":\"Step {i}\"}},{{\"type\":\"image_url\",\"image_url\":{{\"url\":\"{dataUri}\"}}}}]}}]}}";
            m.ReplaceImages(new[]
            {
                new RawApiCallImageItem
                {
                    Label = "Photo #1",
                    ContentHash = hash,
                    MimeType = "image/jpeg",
                    EncodedBytes = fakeImage
                }
            });
            turns.Add(m);
        }

        cache.PutChatCalls("node-img", "id:77", turns);

        // 10 copies of 8 KiB image + 10 copies of ~11 KiB base64 collapse into ONE 8 KiB binary blob!
        Assert.Equal(8192, cache.TotalAttachmentBytes);
        Assert.True(cache.Ratio > 5.0, $"Plaintext Zstd ratio remained high ({cache.Ratio:F2}x) despite binary image attachments");

        // Unload and restore
        turns[3].UnloadDetails();
        Assert.False(turns[3].IsDetailsLoaded);
        Assert.Empty(turns[3].RequestJson);

        Assert.True(cache.TryRestoreSingleCall("node-img", "id:77", turns[3]));
        Assert.True(turns[3].IsDetailsLoaded);
        Assert.Contains(dataUri, turns[3].RequestJson);
        Assert.Single(turns[3].Images);
        Assert.Equal(hash, turns[3].Images[0].ContentHash);
    }

    private sealed class ChatDetailClient : NoxChatControlService.NoxChatControlServiceClient
    {
        public int DetailCalls;
        public int TraceCalls;
        private static AsyncUnaryCall<T> Call<T>(Task<T> task) => new(task, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxListChatsResponse> ListChatsAsync(NoxListChatsRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
            => Call(Task.FromResult(new NoxListChatsResponse
            {
                Chats =
                {
                    new NoxChatItem { ChatId = 10, ChatType = "private", Title = "Alpha" },
                    new NoxChatItem { ChatId = 20, ChatType = "private", Title = "Beta" },
                }
            }));

        public override AsyncUnaryCall<NoxChatTraceResponse> QueryChatTraceAsync(NoxChatTraceRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref TraceCalls);
            var resp = new NoxChatTraceResponse { SnapshotComplete = true };
            if (request.ChatId == 10)
            {
                resp.Events.Add(new NoxChatTraceEvent
                {
                    EventId = "ev-10",
                    TimestampUnixNano = 2500,
                    Kind = "tool_result",
                    Content = "sandbox_ok",
                    TraceContext = new NoxTraceContext { ChatId = 10 }
                });
            }
            return Call(Task.FromResult(resp));
        }

        public override AsyncUnaryCall<NoxRawApiCallRecord> GetApiCallDetailAsync(NoxApiCallDetailRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref DetailCalls);
            return Call(Task.FromResult(new NoxRawApiCallRecord
            {
                CallId = request.CallId,
                Caller = "main_agent",
                Model = "gemini-2.5-pro",
                TimestampUnixNano = 2000,
                RawRequestJson = $"{{\"messages\":[{{\"role\":\"system\",\"content\":{System.Text.Json.JsonSerializer.Serialize(RealisticSystemPrompt)}}},{{\"role\":\"user\",\"content\":\"Hello from {request.CallId}\"}}]}}",
                RawResponseJson = "{\"content\":\"<msg>Cached Zstd reply!</msg>\"}"
            }));
        }

        public override AsyncUnaryCall<LogChunkResponse> QueryLogChunksAsync(LogChunkQuery request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
            => Call(Task.FromResult(new LogChunkResponse()));
        public override AsyncUnaryCall<NoxApiCallChunkResponse> QueryApiCallChunksAsync(NoxApiCallChunkQuery request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
            => Call(Task.FromResult(new NoxApiCallChunkResponse()));
        public override AsyncUnaryCall<NoxNodeStatusResponse> UpdateControlConfigAsync(NoxUpdateControlConfigRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
            => Call(Task.FromException<NoxNodeStatusResponse>(new RpcException(new Status(StatusCode.Unavailable, "offline test"))));
    }

    [Fact]
    public async Task ChatExplorer_UsesOnlyChatExplorerZstdCache_DoesNotBloatRawApiCache_AndMonitorsInZstdSection()
    {
        var client = new ChatDetailClient();
        await using var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);
        var logCache = new LogChunkCache();
        var apiCache = new NoxApiCallChunkCache();
        var chatCache = new NoxChatExplorerCache();

        using var vm = new RawLogsApiTabViewModel(manager, logCache, apiCache, chatCache)
        {
            SelectedNode = new NoxNodeModel("n", "unused", "", "n", LogMode: TelemetryOptInMode.OptInOff)
        };

        for (int i = 0; i < 6; i++)
        {
            vm.RecentApiCalls.Add(new RawApiCallItemModel
            {
                CallId = $"alpha_{i}",
                TimestampUnixNano = 2000 + i,
                TraceContext = new NoxTraceContext { ChatId = 10 },
                IsDetailsLoaded = false
            });
        }

        await vm.RefreshChatsAsync();
        var alpha = vm.ChatGroups.Single(g => g.ChatId == 10);
        var beta = vm.ChatGroups.Single(g => g.ChatId == 20);

        vm.IsTabActive = true;
        vm.SelectedSubViewIndex = 2;
        vm.SelectedChatGroup = alpha;
        Assert.Equal(0, client.DetailCalls);

        // Simulate the virtualizing panel realizing just the newest card first.
        var newest = vm.RecentApiCalls[^1];
        vm.LoadRealizedChatCalls(new[] { newest });
        await WaitUntilAsync(() => newest.IsDetailsLoaded);
        Assert.Equal(1, client.DetailCalls);
        Assert.All(vm.RecentApiCalls.Take(5), c => Assert.False(c.IsDetailsLoaded));

        vm.LoadRealizedChatCalls(vm.RecentApiCalls.Reverse());
        await WaitUntilAsync(() => vm.RecentApiCalls.All(c => c.IsDetailsLoaded) && chatCache.TotalCallCount == 6);

        Assert.All(vm.RecentApiCalls, c => Assert.True(c.IsDetailsLoaded));
        Assert.Equal(6, client.DetailCalls);
        Assert.Equal(0, apiCache.TotalCompressedBytes); // Raw API call cache did NOT inflate!
        Assert.True(chatCache.TotalCompressedBytes > 0);
        Assert.Equal(6, chatCache.TotalCallCount);

        // Switch to Beta -> Alpha's uncompressed strings & ParsedTurns unload completely; Zstd cache retains Alpha
        vm.SelectedChatGroup = beta;
        Assert.All(vm.RecentApiCalls, c =>
        {
            Assert.False(c.IsDetailsLoaded);
            Assert.Empty(c.RequestJson);
            Assert.Empty(c.ParsedTurns);
        });
        // Returning to Alpha restores realized cards in the background without another RPC.
        int detailCallsBefore = client.DetailCalls;
        int traceCallsBefore = client.TraceCalls;
        vm.SelectedChatGroup = alpha;
        vm.LoadRealizedChatCalls(vm.RecentApiCalls.Reverse());
        await WaitUntilAsync(() => vm.RecentApiCalls.All(c => c.IsDetailsLoaded) && !vm.IsChatPageLoading);
        Assert.All(vm.RecentApiCalls, c =>
        {
            Assert.True(c.IsDetailsLoaded);
            Assert.NotEmpty(c.ParsedTurns);
        });
        Assert.Contains(vm.ChatHistory, item => item is ChatTraceRowModel tr && tr.Content.Contains("sandbox_ok"));
        Assert.Equal(detailCallsBefore, client.DetailCalls);
        Assert.Equal(traceCallsBefore, client.TraceCalls);

        // Verify Settings & MainViewModel Zstd Diagnostics monitoring
        string tmpSettings = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new NoxCacheSettingsStore(tmpSettings);
            var settingsVm = new NoxSettingsViewModel(manager, new TelemetryHistoryCache(), logCache, apiCache, store, startDiscovery: false, chatCache: chatCache);
            Assert.Equal(10, settingsVm.ChatExplorerMaxChats);
            Assert.Equal(64, settingsVm.ChatExplorerCacheLimitMiB);

            settingsVm.ChatExplorerMaxChats = 12;
            settingsVm.ChatExplorerCacheLimitMiB = 96;
            settingsVm.ApplyCaches();

            Assert.Equal(12, chatCache.MaxChats);
            Assert.Equal(96L * 1048576L, chatCache.MaxCacheBytes);
            var reloaded = store.Load();
            Assert.Equal(12, reloaded.ChatExplorerMaxChats);
            Assert.Equal(96, reloaded.ChatExplorerCacheLimitMiB);

            using var mainVm = new MainViewModel();
            mainVm.RefreshCompressionDiagnostics();
            Assert.Contains(mainVm.CompressionRows, r => r.Scope == "Memory · chat explorer cache");
        }
        finally
        {
            if (File.Exists(tmpSettings)) File.Delete(tmpSettings);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> completed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!completed()) await Task.Delay(25, timeout.Token);
    }

}
