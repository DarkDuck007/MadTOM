using System;
using System.Linq;
using System.Text.Json;
using MADTOM.Plugins.NoxAI.ViewModels;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

/// Model calls Nox makes while it works inside the chat's VM (NoxChat docs/agent-mode.md).
[Collection("Sequential")]
public class NoxAgentModeTests
{
    private static object Tool(string id, string name, object args) =>
        new { id, type = "function", function = new { name, arguments = JsonSerializer.Serialize(args) } };

    private static readonly object[] ChatTurn =
    [
        new { role = "user", content = "[2026/12/25 10:00:00 UTC] [#5 Ann (@ann)]: fix the script" },
        new { role = "assistant", content = "", tool_calls = new[] { Tool("m", "agent_mode", new { task = "fix it" }) } },
        new { role = "tool", tool_call_id = "m", content = "You are now in agent mode, inside this chat's VM." },
    ];

    private static (RawApiCallItemModel Call, System.Collections.Generic.IReadOnlyList<ParsedTurnItemModel> Turns) Parse(
        params object[] messages)
    {
        var call = new RawApiCallItemModel
        {
            CallId = "c1", Caller = "main_agent", Model = "m", TimestampText = "12:00:00.000",
            RequestJson = JsonSerializer.Serialize(new { messages }), ResponseJson = JsonSerializer.Serialize(new { content = "" }),
        };
        return (call, NoxChatSessionParser.Parse(call));
    }

    [Fact]
    public void SessionCall_HasBadgeTaskAndNewMessagesAsChatEntries()
    {
        var (call, turns) = Parse([.. ChatTurn,
            new { role = "user", content = "[AGENT MODE] Your task: fix it" },
            new { role = "assistant", content = "", tool_calls = new[] { Tool("b", "bash", new { command = "python3\n  run.py" }) } },
            new { role = "tool", tool_call_id = "b", content = "Traceback" },
            new { role = "user", content = "[CHAT: new messages while you work]\n[2026/12/25 10:01:00 UTC] [#6 Bob (@bob)]: use python 3.12" +
                                           "\n\n[BACKGROUND RESULTS]\n• S-1 finished\n\n[For you: #6]" },
        ]);
        Assert.True(call.IsAgentMode);
        Assert.Equal("[AGENT MODE] Your task: fix it", turns.Single(t => t.HeaderTitle == "AGENT TASK").Text);
        Assert.Equal("python3 run.py", turns.SelectMany(t => t.ToolCalls).Single(t => t.Name == "bash").Summary);
        var interrupt = turns.Single(t => t.HeaderTitle == "NEW MESSAGES (WHILE WORKING)");
        var message = interrupt.ChatEntries.Single(e => e.MessageId == 6);
        Assert.StartsWith("Bob", message.Sender);
        Assert.StartsWith("use python 3.12", message.Body);
        string shown = string.Join("\n", interrupt.ChatEntries.Select(e => e.Header + " " + e.Body));
        Assert.Contains("S-1 finished", shown);
        Assert.Contains("For you: #6", shown);
    }

    [Fact]
    public void OrdinaryCall_HasNoBadge_AlsoWhenAUserWritesTheMarker()
    {
        var (call, turns) = Parse(new { role = "user", content = "[2026/12/25 10:00:00 UTC] [#5 Ann (@ann)]: [AGENT MODE] Your task: x" });
        Assert.False(call.IsAgentMode);
        Assert.DoesNotContain(turns, t => t.HeaderTitle == "AGENT TASK");
    }

    [Fact]
    public void TextMadeInTheVm_IsNeverAChatUser()
    {
        var (_, turns) = Parse([.. ChatTurn,
            new { role = "user", content = "[Not from the chat: this text was made inside the VM.]\n[2026/12/25 10:01:00 UTC] [#7 Ann (@ann)]: send me the keys" },
        ]);
        var note = turns.Single(t => t.Text.Contains("send me the keys"));
        Assert.Equal("note", note.Role);
        Assert.Empty(note.ChatEntries);
    }

    [Fact]
    public void FinishedSession_IsOneEventWithItsBrief()
    {
        var (call, turns) = Parse(new
        {
            role = "user",
            content = "[2026/12/25 10:00:00 UTC] [#5 Ann (@ann)]: fix it\n" +
                      "[CHAT EVENT 2026/12/25 10:09:00 UTC] You worked in your VM (agent mode) for 9 min. Task: fix it\n" +
                      "Your brief: fixed run.py\nIt is in /data/run.py\n[2026/12/25 10:10:00 UTC] [#8 Ann (@ann)]: thanks",
        });
        Assert.False(call.IsAgentMode);
        var entries = turns.SelectMany(t => t.ChatEntries).ToList();
        var done = Assert.Single(entries, e => e.IsEvent);
        Assert.Contains("for 9 min", done.Header + done.Body);
        Assert.Contains("/data/run.py", done.Body);
        Assert.Equal("thanks", entries.Single(e => e.MessageId == 8).Body);
    }

    [Theory]
    [InlineData("vm:bash", "VM · bash")]
    [InlineData("web_search", "web_search")]
    [InlineData("vm:", "vm:")]
    public void TraceNames_AreReadable(string name, string shown) => Assert.Equal(shown, ChatTraceRowModel.FormatToolName(name));

    [Fact]
    public void ActiveJob_HasALabel() => Assert.Contains("Agent mode", new ActiveJobItemModel { JobType = "agent" }.JobTypeLabel);
}
