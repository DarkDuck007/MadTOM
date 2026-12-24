using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MADTOM.Plugins.NoxAI.ViewModels;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

/// NoxChat's `mcp_only` output: everything Nox says or does is a tool call, plain text is private.
[Collection("Sequential")]
public class NoxActionToolCallTests
{
    private static object Tool(string id, string name, object args) =>
        new { id, type = "function", function = new { name, arguments = args is string s ? s : JsonSerializer.Serialize(args) } };

    private static System.Collections.Generic.IReadOnlyList<ParsedTurnItemModel> Parse(object[] messages, object response) =>
        NoxChatSessionParser.Parse(new RawApiCallItemModel
        {
            CallId = "c1", Caller = "main_agent", Model = "m", TimestampText = "12:00:00.000",
            RequestJson = JsonSerializer.Serialize(new { messages }), ResponseJson = JsonSerializer.Serialize(response),
        });

    [Fact]
    public void Response_ActionCalls_BecomeBubbles_AndDataCallsStayToolCalls()
    {
        var turns = Parse(
            [new { role = "user", content = "[2026/12/25 10:00:00 UTC] [#5 Ann (@ann)]: hi" }],
            new
            {
                content = "they greet me",
                tool_calls = new[]
                {
                    Tool("a", "reply_message", new { text = "hello", to = 5 }),
                    Tool("b", "react_message", new { emoji = "🔥", to = 5 }),
                    Tool("c", "web_search", new { query = "x" }),
                },
            });
        var bot = turns.Last(t => t.Role == "bot");
        Assert.Equal(new[] { "hello", "🔥" }, bot.ChatEntries.Select(e => e.Body));
        Assert.Equal(new[] { "reply", "react" }, bot.ChatEntries.Select(e => e.ActionKind));
        Assert.All(bot.ChatEntries, e => Assert.Equal(5, e.TargetMessageId));
        Assert.Equal("web_search", Assert.Single(bot.ToolCalls).Name);
        Assert.Contains("they greet me", bot.ThoughtText);          // private, not a message
        Assert.DoesNotContain(bot.ChatEntries, e => e.Body.Contains("greet"));
    }

    [Fact]
    public void Request_FailedSendIsMarked_OkResultIsHidden()
    {
        var turns = Parse(
            [
                new { role = "user", content = "[2026/12/25 10:00:00 UTC] [#5 Ann (@ann)]: send it" },
                new { role = "assistant", content = (string?)null, tool_calls = new[]
                {
                    Tool("a", "send_message", new { text = "here" }), Tool("b", "send_document", new { id = "DOC-1", caption = "report" }),
                } },
                new { role = "tool", tool_call_id = "a", content = "{\"ok\": true}" },
                new { role = "tool", tool_call_id = "b", content = "{\"error\": \"file not found\"}" },
            ],
            new { content = "" });
        var entries = turns.Where(t => t.Role == "bot").SelectMany(t => t.ChatEntries).ToList();
        Assert.False(entries.Single(e => e.Body == "here").IsFailed);
        var failed = entries.Single(e => e.Body == "report");
        Assert.True(failed.IsFailed);
        Assert.Equal("file not found", failed.ErrorText);
        Assert.Contains("DOC-1", failed.Header);
        Assert.DoesNotContain(turns, t => t.Role == "tool" && (t.Text ?? "").Contains("\"ok\""));
    }

    [Fact]
    public void MalformedActionArguments_StayVisibleAsAToolCall()
    {
        var turns = Parse([new { role = "user", content = "x" }],
            new { content = "", tool_calls = new[] { Tool("a", "send_message", "{\"text\": "), Tool("b", "reply_message", new { to = 5 }) } });
        var bot = turns.Last(t => t.Role == "bot");
        Assert.Empty(bot.ChatEntries);
        Assert.Equal(new[] { "send_message", "reply_message" }, bot.ToolCalls.Select(t => t.Name));
    }

    [Fact]
    public void SystemNotes_AreNotUserMessages_AndWarnedSendersKeepTheirName()
    {
        var turns = Parse(
            [
                new { role = "user", content = "[2026/12/25 10:00:00 UTC] [#5 Ann (@ann) [member] [warned 1/3] -> #4]: grr" },
                new { role = "user", content = "[System: exported this turn but NOT sent: DOC-1.]" },
            ],
            new { content = "" });
        var entry = turns.First(t => t.Role == "user").ChatEntries.Single(e => e.Body.Contains("grr"));
        Assert.True(entry.IsMember);
        Assert.Contains("1/3", entry.WarningBadge);
        Assert.DoesNotContain("warned", entry.Sender);
        Assert.Contains(turns, t => t.Role != "user" && (t.Text ?? "").Contains("NOT sent"));
    }

    [Fact]
    public async Task WindowMode_ShowsWindowsInsteadOfSessions()
    {
        await using var manager = new NoxNodeManager();
        using var vm = new AgySessionsTabViewModel(manager);
        vm.ApplyResponse(new NoxAgySessionsResponse
        {
            HistoryMode = "api_window",
            Settings = new NoxAgySessionSettings { WorkingDialogueTurns = 70, HistoryChunkSize = 16, HistoryMaxTokens = 24000 },
            WindowCounters = new NoxApiWindowCounters { ChunkDrops = 3, Resets = 1 },
            Windows = { new NoxApiWindow { ChatId = 42, ChatTitle = "Alice", HeadMsgId = 900, Messages = 80, HistoryTokens = 12000, CacheHit = 0.9 } },
        }, DateTimeOffset.UtcNow);
        Assert.True(vm.IsWindowMode);
        var row = Assert.Single(vm.Windows);
        Assert.Equal(("Alice", "#900", "90%", 0.5), (row.ChatTitle, row.HeadMsgText, row.CacheHitText, row.FillFraction));
        Assert.Contains("chunk drops 3", vm.RebuildSummary);
    }
}
