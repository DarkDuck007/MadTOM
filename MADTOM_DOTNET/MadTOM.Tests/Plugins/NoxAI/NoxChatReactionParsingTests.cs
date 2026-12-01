using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MADTOM.Plugins.NoxAI.ViewModels;
using MADTOM.Plugins.Telemetry.Proto.V1;
using MadTOM.Services;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

[Collection("Sequential")]
public class NoxChatReactionParsingTests
{
    [Fact]
    public void InlineReactions_AreParsedIntoChips_AndPreserveRtlBody()
    {
        const string text =
            "[2026/11/30 10:05:12 UTC] [#1042 Alice (@alice)]: سلام دنیا! [Reactions: 👍 @bob, @charlie; 🔥 Nox (You); ⭐(paid) @dave]\n" +
            "[2026/11/30 10:06:00 UTC] [#1043 Nox (You)]: Hey! [Reactions: ❤ ×5]";

        var entries = NoxChatSessionParser.ParseChatEntries(text);
        Assert.Equal(2, entries.Count);

        var first = entries[0];
        Assert.Equal(1042L, first.MessageId);
        Assert.Equal("سلام دنیا!", first.Body);
        Assert.Equal(Avalonia.Media.FlowDirection.RightToLeft, first.FlowDirection);
        Assert.True(first.HasReactions);
        Assert.Equal(3, first.Reactions.Count);
        Assert.Equal("👍", first.Reactions[0].Emoji);
        Assert.Equal("@bob, @charlie", first.Reactions[0].Reactors);
        Assert.False(first.Reactions[0].IsBotInvolved);
        Assert.Equal("🔥", first.Reactions[1].Emoji);
        Assert.Equal("Nox (You)", first.Reactions[1].Reactors);
        Assert.True(first.Reactions[1].IsBotInvolved);
        Assert.Equal("⭐(paid)", first.Reactions[2].Emoji);
        Assert.Equal("@dave", first.Reactions[2].Reactors);
        Assert.Contains("[Reactions: 👍 @bob, @charlie; 🔥 Nox (You); ⭐(paid) @dave]", first.FullText);

        var second = entries[1];
        Assert.Equal(1043L, second.MessageId);
        Assert.True(second.IsBot);
        Assert.Single(second.Reactions);
        Assert.Equal("❤", second.Reactions[0].Emoji);
        Assert.Equal("×5", second.Reactions[0].Reactors);
    }

    [Fact]
    public void SystemSections_RecognizeActivePreprocessorsAndMessageReactions()
    {
        const string sys =
            "You are Nox.\n\n" +
            "ACTIVE PREPROCESSORS & CRONS (in this chat):\n" +
            "• [pp:welcome] code | triggers: message | desc: \"Greet\"\n" +
            "• [cron:standup] at 2026-12-01 09:00 UTC | say: \"Hi\"\n\n" +
            "MESSAGE REACTIONS (on earlier messages):\n" +
            "• #10: 👍 @bob";

        var sections = NoxChatSessionParser.ParseSystemSections(sys);
        Assert.Contains(sections, s => s.Header.StartsWith("ACTIVE PREPROCESSORS & CRONS", StringComparison.Ordinal));
        Assert.Contains(sections, s => s.Header.StartsWith("MESSAGE REACTIONS", StringComparison.Ordinal));
    }

    [Fact]
    public void EarlierReactionsSection_AttachesToMatchingMessageBubble_InSameCall()
    {
        const string prompt =
            "=== ARCHIVED CONVERSATION HISTORY ===\n" +
            "[2026/11/30 10:00:00 UTC] [#10 Alice (@alice)]: Earlier message\n\n" +
            "=== LIVE CONTEXT & RECALLED KNOWLEDGE ===\n" +
            "MESSAGE REACTIONS (on earlier messages):\n" +
            "• #10: 👍 @bob; 🔥 Nox (You)\n\n" +
            "=== RECENT MESSAGES & CURRENT TURN ===\n" +
            "[2026/11/30 10:05:00 UTC] [#11 Bob (@bob)]: Latest";

        var entries = NoxChatSessionParser.ParseChatEntries(prompt);
        var msg10 = entries.Single(e => e.MessageId == 10L);
        Assert.True(msg10.HasReactions);
        Assert.Equal(2, msg10.Reactions.Count);
        Assert.Equal("👍", msg10.Reactions[0].Emoji);
        Assert.Equal("🔥", msg10.Reactions[1].Emoji);
        // The MESSAGE REACTIONS section itself stays intact
        Assert.Contains(entries, e => e.Header.StartsWith("MESSAGE REACTIONS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ContextDiffReactions_StayIntact_AndPropagateToEarlierChatBubbles()
    {
        await using var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => new ChatsGroupingTests.Client());
        using var vm = new RawLogsApiTabViewModel(manager, new LogChunkCache(), new NoxApiCallChunkCache())
        { SelectedNode = new NoxNodeModel("n", "unused", "", "n", LogMode: TelemetryOptInMode.OptInOff) };

        var call1 = new RawApiCallItemModel
        {
            CallId = "c1", TimestampUnixNano = 100, Caller = "stream_step",
            TraceContext = new NoxTraceContext { ChatId = -100 }, IsDetailsLoaded = true,
        };
        var turn1 = new ParsedTurnItemModel { Role = "user" };
        foreach (var e in NoxChatSessionParser.ParseChatEntries("[2026/11/30 10:00:00 UTC] [#50 Alice (@alice)]: Hello"))
            turn1.ChatEntries.Add(e);
        call1.ReplaceParsedTurns(new[] { turn1 });

        var call2 = new RawApiCallItemModel
        {
            CallId = "c2", TimestampUnixNano = 200, Caller = "stream_step",
            TraceContext = new NoxTraceContext { ChatId = -100 }, IsDetailsLoaded = true,
        };
        var turn2 = new ParsedTurnItemModel { Role = "user" };
        const string diffPrompt =
            "[CONTEXT DIFF]\n" +
            "• [REACTIONS #50] 👍 @bob; 🔥 Nox (You)\n\n" +
            "[NEW MESSAGES]\n" +
            "[2026/11/30 10:01:00 UTC] [#51 Bob (@bob)]: Reacted!";
        foreach (var e in NoxChatSessionParser.ParseChatEntries(diffPrompt))
            turn2.ChatEntries.Add(e);
        call2.ReplaceParsedTurns(new[] { turn2 });

        vm.RecentApiCalls.Add(call1);
        vm.RecentApiCalls.Add(call2);
        await vm.RefreshChatsAsync();
        vm.SelectedChatGroup = vm.ChatGroups.Single(g => g.ChatId == -100);

        // Diff stays intact in call2
        var diffEntry = turn2.ChatEntries.Single(e => e.Header == "[CONTEXT DIFF]");
        Assert.Contains("[REACTIONS #50] 👍 @bob; 🔥 Nox (You)", diffEntry.Body);

        // Bubble #50 in call1 receives the reaction pills
        var msg50 = turn1.ChatEntries.Single(e => e.MessageId == 50L);
        Assert.True(msg50.HasReactions);
        Assert.Equal(2, msg50.Reactions.Count);
        Assert.Equal("👍", msg50.Reactions[0].Emoji);
        Assert.Equal("🔥", msg50.Reactions[1].Emoji);
        Assert.True(msg50.Reactions[1].IsBotInvolved);
    }

    [Fact]
    public void ExplorerCache_RoundTrips_MessageIdAndReactions()
    {
        var cache = new NoxChatExplorerCache();
        var call = new RawApiCallItemModel
        {
            CallId = "c-rx", TimestampUnixNano = 100, Caller = "stream_step", IsDetailsLoaded = true,
        };
        var turn = new ParsedTurnItemModel { Role = "user" };
        foreach (var e in NoxChatSessionParser.ParseChatEntries("[2026/11/30 10:00:00 UTC] [#77 Alice (@alice)]: Cool [Reactions: 😂 @bob]"))
            turn.ChatEntries.Add(e);
        call.ReplaceParsedTurns(new[] { turn });

        cache.PutChatCalls("node1", "id:-100", new[] { call });
        call.UnloadDetails();
        Assert.False(call.HasParsedTurns);

        Assert.True(cache.TryRestoreCallDetails("node1", "id:-100", call));
        var restored = call.ParsedTurns[0].ChatEntries[0];
        Assert.Equal(77L, restored.MessageId);
        Assert.True(restored.HasReactions);
        Assert.Single(restored.Reactions);
        Assert.Equal("😂", restored.Reactions[0].Emoji);
        Assert.Equal("@bob", restored.Reactions[0].Reactors);
    }
}
