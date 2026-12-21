using System;
using System.Linq;
using System.Threading.Tasks;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MADTOM.Plugins.NoxAI.ViewModels;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

public class AgySessionsTabTests
{
    private static NoxAgySessionsResponse Sample() => new()
    {
        HistoryMode = "agy",
        SinceUnix = 1_764_089_000,
        Settings = new NoxAgySessionSettings
        {
            RebaseGrowthTokens = "auto", RebaseGrowthMinTokens = 10000, RebaseGrowthMaxTokens = 24000,
            ColdRebuildAfterSeconds = 900, MaxSessionTurns = 0, MaxContextTokens = 65536, WorkingDialogueTurns = 70,
        },
        Rebuilds = new NoxAgyRebuildCounts { New = 2, Growth = 5, Cold = 4, Expired = 1 },
        InputTokens = new NoxAgyInputTokensByKind
        {
            Bootstrap = new NoxAgyInputTokens { Uncached = 54000, Cached = 0, Calls = 3 },
            Warm = new NoxAgyInputTokens { Uncached = 9000, Cached = 51000, Calls = 4 },
        },
        WarmCacheHit = 0.5,
        Sessions =
        {
            new NoxAgySession
            {
                ChatId = -100123, ChatTitle = "", Epoch = 3, Turns = 6, Tokens = 25000, BootstrapTokens = 18000,
                RebuildAtTokens = 32000, GrowthPerTurn = 1043.5, CacheHit = 0.876, IdleSeconds = 1250,
                StartedReason = "cold", NextTurnRebuilds = "cold",
            },
            new NoxAgySession
            {
                ChatId = 42, ChatTitle = "Alice", Epoch = 1, Turns = 2, Tokens = 19000, BootstrapTokens = 18000,
                RebuildAtTokens = 18000, IdleSeconds = 30, StartedReason = "new",
            },
        },
    };

    [Fact]
    public async Task ApplyResponse_fills_summaries_reasons_and_rows()
    {
        await using var manager = new NoxNodeManager();
        using var vm = new AgySessionsTabViewModel(manager);
        vm.ApplyResponse(Sample(), DateTimeOffset.FromUnixTimeSeconds(1_764_092_000));

        Assert.Equal(new[] { "new", "growth", "cold", "max_turns", "expired", "reset" },
            vm.RebuildReasons.Select(r => r.Code).ToArray());
        Assert.Equal(new long[] { 2, 5, 4, 0, 1, 0 }, vm.RebuildReasons.Select(r => r.Count).ToArray());
        Assert.StartsWith("12 rebuilds since", vm.RebuildSummary);
        Assert.Contains("growth 5", vm.RebuildSummary);
        Assert.DoesNotContain("max turns", vm.RebuildSummary);
        // hit share from the totals (51k of 60k), not the moving average
        Assert.Contains("9.0k uncached · 51.0k cached (85% hit)", vm.TokenSummary);
        Assert.Contains("54.0k uncached over 3 calls", vm.TokenSummary);
        Assert.Contains("idle 900 s", vm.SettingsSummary);
        Assert.Contains("turn limit off", vm.SettingsSummary);
        Assert.Contains("70 messages", vm.SettingsSummary);
        Assert.Equal("", vm.ErrorText);

        Assert.Equal(2, vm.Sessions.Count);
        var a = vm.Sessions[0];
        Assert.Equal("-100123", a.ChatTitle);
        Assert.Equal(0.5, a.FillFraction, 3);
        Assert.Equal("25.0k / 32.0k", a.SizeText);
        Assert.Equal("88%", a.CacheHitText);
        Assert.Equal("1.0k/turn", a.GrowthText);
        Assert.Equal("20 min", a.IdleText);
        Assert.True(a.WillRebuild);
        Assert.Equal("Idle (cache expired)", a.NextTurnText);
        var b = vm.Sessions[1];
        Assert.Equal("Alice", b.ChatTitle);
        Assert.Equal(0, b.FillFraction);   // rebuild point not above the bootstrap
        Assert.False(b.WillRebuild);
        Assert.Equal("", b.NextTurnText);
        Assert.Equal("First turn since NoxChat start", b.StartedReasonText);
        Assert.Equal("30 s", b.IdleText);
    }

    [Fact]
    public async Task ApplyResponse_shows_the_probe_error()
    {
        await using var manager = new NoxNodeManager();
        using var vm = new AgySessionsTabViewModel(manager);
        vm.ApplyResponse(new NoxAgySessionsResponse { Error = "decode agy_sessions reply: boom" }, DateTimeOffset.Now);
        Assert.Equal("decode agy_sessions reply: boom", vm.ErrorText);
        Assert.Empty(vm.Sessions);
        Assert.Equal(6, vm.RebuildReasons.Count);
    }

    [Fact]
    public void Formatting_helpers()
    {
        Assert.Equal("950", AgySessionsTabViewModel.FormatTokens(950L));
        Assert.Equal("18.0k", AgySessionsTabViewModel.FormatTokens(18000L));
        Assert.Equal("2.1 h", AgySessionsTabViewModel.FormatIdleDuration(7560));
        Assert.Equal("Token ceiling", AgySessionsTabViewModel.FormatReason("growth"));
        Assert.Equal("weird", AgySessionsTabViewModel.FormatReason("weird"));
    }

    private static NoxAgySessionsResponse WindowSample() => new()
    {
        HistoryMode = "api_window",
        Settings = new NoxAgySessionSettings { WorkingDialogueTurns = 40, HistoryChunkSize = 16, HistoryMaxTokens = 24000 },
        Windows =
        {
            new NoxApiWindow
            {
                ChatId = -1003206381698, ChatTitle = "Group A", HeadMsgId = 88120, Messages = 47, HistoryTokens = 3150,
                ChunkDrops = 3, BudgetDrops = 0, Resets = 1, EditsShown = 2, CacheHit = 0.814,
                LastPromptTokens = 14210, LastCachedTokens = 12900, IdleSeconds = 42, Calls = 12,
            },
            new NoxApiWindow { ChatId = 77, Messages = 3 },
        },
        WindowCounters = new NoxApiWindowCounters { Resets = 4, ChunkDrops = 7, BudgetDrops = 0, EditsShown = 3 },
    };

    [Fact]
    public async Task ApplyResponse_in_window_mode_fills_window_rows_and_summaries()
    {
        await using var manager = new NoxNodeManager();
        using var vm = new AgySessionsTabViewModel(manager);
        vm.ApplyResponse(WindowSample(), DateTimeOffset.FromUnixTimeSeconds(1_764_092_000));

        Assert.True(vm.IsWindowMode);
        Assert.False(vm.IsSessionMode);
        Assert.True(vm.ShowWindowsTable);
        Assert.False(vm.ShowSessionsTable);
        Assert.Equal("Stateless: an append-only history window, full dynamic context last.", vm.ModeDescription);
        Assert.Equal("4 resets · 7 chunk drops · 0 budget drops · 3 edits shown", vm.WindowSummary);
        Assert.Equal("Window 40–55 msgs · drops 16 at once · history ≤ 24k", vm.SettingsSummary);
        Assert.StartsWith("Loaded 2 active windows (api_window)", vm.StatusText);

        Assert.Equal(2, vm.Windows.Count);
        var w = vm.Windows[0];
        Assert.Equal("Group A", w.ChatTitle);
        Assert.Equal(88120, w.HeadMsgId);
        Assert.Equal(47, w.Messages);
        Assert.Equal("3.2k", w.HistoryText);
        Assert.Equal("14.2k (12.9k cached)", w.PromptText);
        Assert.Equal("81%", w.CacheHitText);
        Assert.Equal("3 chunk · 0 budget · 1 resets", w.DropsText);
        Assert.Equal(12, w.Calls);
        Assert.Equal(2, w.EditsShown);
        Assert.Equal("77", vm.Windows[1].ChatTitle);
    }

    [Theory]
    [InlineData("agy", true, "The agy bridge keeps each chat's session; turns send context diffs.")]
    [InlineData("api_session", true, "NoxChat keeps each chat's transcript and resends it; turns append context diffs.")]
    public async Task Session_modes_keep_the_session_table(string mode, bool sessionMode, string description)
    {
        await using var manager = new NoxNodeManager();
        using var vm = new AgySessionsTabViewModel(manager);
        var resp = Sample();
        resp.HistoryMode = mode;
        vm.ApplyResponse(resp, DateTimeOffset.FromUnixTimeSeconds(1_764_092_000));
        Assert.Equal(sessionMode, vm.IsSessionMode);
        Assert.False(vm.IsWindowMode);
        Assert.True(vm.ShowSessionsTable);
        Assert.False(vm.ShowWindowsTable);
        Assert.Equal(description, vm.ModeDescription);
        Assert.Contains("idle 900 s", vm.SettingsSummary);
        Assert.Equal("0 resets · 0 chunk drops · 0 budget drops · 0 edits shown", vm.WindowSummary);
    }

    [Fact]
    public void Window_settings_summary_handles_missing_settings()
    {
        Assert.Equal("No settings reported", AgySessionsTabViewModel.BuildWindowSettingsSummary(null));
        Assert.Equal("Window 20–20 msgs · drops 1 at once · history ≤ 0",
            AgySessionsTabViewModel.BuildWindowSettingsSummary(new NoxAgySessionSettings { WorkingDialogueTurns = 20 }));
    }
}
