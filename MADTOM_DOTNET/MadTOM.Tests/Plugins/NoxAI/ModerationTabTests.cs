using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;
using MADTOM.Plugins.NoxAI.ViewModels;
using Xunit;

namespace MADTOM.Tests.Plugins.NoxAI;

/// Debug -> Moderation: chats Nox moderates, their rulebook, warnings, ignores, preprocessors and the audit log.
[Collection("Sequential")]
public class ModerationTabTests
{
    private sealed class Client : NoxChatControlService.NoxChatControlServiceClient
    {
        public List<NoxModerationChat> Chats { get; } = new();
        public Dictionary<long, NoxGetModerationChatResponse> Details { get; } = new();
        public List<NoxModerationLogEntry> Log { get; } = new();
        public List<NoxModerationAdminActionRequest> Actions { get; } = new();
        public List<NoxGetModerationChatRequest> DetailRequests { get; } = new();
        public List<NoxListModerationLogRequest> LogRequests { get; } = new();
        public int ListCalls { get; private set; }
        public string? ActionError { get; set; }
        public bool Fail { get; set; }

        private static AsyncUnaryCall<T> Call<T>(T value) =>
            new(Task.FromResult(value), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxListModerationChatsResponse> ListModerationChatsAsync(NoxListModerationChatsRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            ListCalls++;
            if (Fail) throw new RpcException(new Status(StatusCode.Unavailable, "bridge down"));
            var res = new NoxListModerationChatsResponse();
            res.Chats.AddRange(Chats.Select(c => c.Clone()));
            return Call(res);
        }

        public override AsyncUnaryCall<NoxGetModerationChatResponse> GetModerationChatAsync(NoxGetModerationChatRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            DetailRequests.Add(request);
            return Call(Details.TryGetValue(request.ChatId, out var d) ? d.Clone() : new NoxGetModerationChatResponse { Error = "unknown chat" });
        }

        public override AsyncUnaryCall<NoxListModerationLogResponse> ListModerationLogAsync(NoxListModerationLogRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            LogRequests.Add(request);
            var matching = Log.Where(e => request.ChatId == 0 || e.ChatId == request.ChatId)
                .Where(e => request.BeforeId == 0 || e.Id < request.BeforeId)
                .OrderByDescending(e => e.Id).ToList();
            var limit = request.Limit == 0 ? 50 : (int)request.Limit;
            var page = matching.Take(limit).ToList();
            var res = new NoxListModerationLogResponse
            {
                NextBeforeId = matching.Count > limit ? page[^1].Id : 0,
                Total = (uint)Log.Count(e => request.ChatId == 0 || e.ChatId == request.ChatId),
            };
            res.Entries.AddRange(page.Select(e => e.Clone()));
            return Call(res);
        }

        public override AsyncUnaryCall<NoxModerationAdminActionResponse> ModerationAdminActionAsync(NoxModerationAdminActionRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Actions.Add(request);
            if (ActionError != null) return Call(new NoxModerationAdminActionResponse { Ok = false, Error = ActionError });
            var chat = Chats.First(c => c.ChatId == request.ChatId);
            switch (request.Action)
            {
                case "enable": chat.Enabled = true; break;
                case "disable": chat.Enabled = false; break;
                case "set_autonomy": chat.Autonomy = request.Value; break;
            }
            return Call(new NoxModerationAdminActionResponse { Ok = true });
        }
    }

    private static readonly NoxNodeModel Node =
        new("node-1", "test-node", "", "node-1", LogMode: MADTOM.Plugins.Telemetry.Proto.V1.TelemetryOptInMode.OptInOff);

    private const long G1 = -100111;
    private const long G2 = -100222;

    private static NoxModerationChat Chat(long id, bool enabled, params string[] actions)
    {
        var c = new NoxModerationChat
        {
            ChatId = id, Title = id == G1 ? "Group One" : "", Enabled = enabled, Autonomy = "act_and_notify",
            BotStatus = "administrator", RulesActive = 2, RulesProposed = 1, Actions24H = 3, MaxMuteMinutes = 60,
        };
        c.BotRights.Add("can_delete_messages");
        c.ActionsEnabled.AddRange(actions);
        return c;
    }

    private static NoxGetModerationChatResponse Detail(NoxModerationChat chat)
    {
        var d = new NoxGetModerationChatResponse { Chat = chat.Clone() };
        d.Rules.Add(new NoxModerationRule { Id = 1, Action = "delete", Category = "general", Text = "Delete spam", Status = "active", IsDefault = true });
        d.Rules.Add(new NoxModerationRule { Id = 2, Action = "mute", Category = "flood", Text = "Mute flooders", Status = "proposed" });
        d.Rules.Add(new NoxModerationRule { Id = 3, Action = "delete", Category = "links", Text = "Old", Status = "archived" });
        d.Warnings.Add(new NoxModerationWarning { UserId = 7, UserName = "Ann", Kind = "abuse", Count = 1, Limit = 2 });
        d.Ignores.Add(new NoxModerationIgnore { UserId = 8, ExpiresAt = "" });
        var p = new NoxModerationPreprocessor { Id = 4, Name = "links", Kind = "static", Enabled = true, Runs = 9 };
        p.Actions.Add("delete");
        d.Preprocessors.Add(p);
        return d;
    }

    private static NoxModerationLogEntry Entry(long id, long chat = G1) => new()
    {
        Id = id, ChatId = chat, At = "2026-12-03T10:00:00Z", Actor = "nox", Action = "delete", Status = "done",
        TargetName = "Spammer", RuleId = 1,
    };

    private static async Task<(ModerationTabViewModel vm, Client client, NoxNodeManager manager)> Create(Action<Client>? setup = null)
    {
        var client = new Client();
        client.Chats.Add(Chat(G1, true, "delete", "mute"));
        client.Chats.Add(Chat(G2, false));
        foreach (var c in client.Chats) client.Details[c.ChatId] = Detail(c);
        setup?.Invoke(client);
        var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);
        var vm = new ModerationTabViewModel(manager) { ConfirmAction = _ => true };
        Assert.Equal(0, client.ListCalls); // the constructor must not call the node
        vm.SelectedNode = Node;
        for (int i = 0; i < 200 && client.ListCalls == 0; i++) await Task.Delay(10);
        await vm.RefreshAsync();
        return (vm, client, manager);
    }

    [Fact]
    public void Rows_Format()
    {
        var chat = ModerationChatRow.FromProto(Chat(G1, true, "delete", "mute", "pin"));
        Assert.Equal("Group One (-100111)", chat.ChatDisplay);
        Assert.Equal("ON · act_and_notify", chat.StateDisplay);
        Assert.Equal("delete ✔ restrict ✖ pin ✖", chat.RightsDisplay);
        Assert.Equal("delete, mute, pin", chat.ActionsDisplay);
        Assert.Equal(new[] { "can_pin_messages", "can_restrict_members" }, chat.MissingRights);
        Assert.True(chat.HasMissingRights);
        Assert.Equal("missing: can_pin_messages, can_restrict_members", chat.MissingRightsDisplay);
        Assert.Equal("2 active · 1 proposed", chat.RulesDisplay);
        Assert.Equal(3u, (uint)chat.ActionsLast24h);

        var off = ModerationChatRow.FromProto(Chat(G2, false, "warn"));
        Assert.Equal("-100222", off.ChatDisplay);
        Assert.Equal("OFF", off.StateDisplay);
        Assert.False(off.HasMissingRights);
        Assert.Equal("", off.MissingRightsDisplay);
        Assert.Equal("none", ModerationChatRow.FromProto(new NoxModerationChat()).ActionsDisplay);

        var rule = ModerationRuleRow.FromProto(new NoxModerationRule { Id = 5, Action = "delete", Category = "spam", Status = "active", IsDefault = true });
        Assert.Equal("#5 delete/spam (default)", rule.Header);
        Assert.True(rule.IsActive && rule.CanArchive);
        Assert.False(ModerationRuleRow.FromProto(new NoxModerationRule { Status = "archived" }).CanArchive);
        Assert.True(ModerationRuleRow.FromProto(new NoxModerationRule { Status = "proposed" }).CanArchive);

        var w = ModerationWarningRow.FromProto(new NoxModerationWarning { UserId = 7, UserName = "Ann", Kind = "abuse", Count = 1, Limit = 2 });
        Assert.Equal("Ann (7)", w.UserDisplay);
        Assert.Equal("1/2", w.CountDisplay);
        Assert.Equal("3", ModerationWarningRow.FromProto(new NoxModerationWarning { UserId = 9, Kind = "rule", Count = 3 }).CountDisplay);
        Assert.Equal("rule", ModerationWarningRow.FromProto(new NoxModerationWarning { Kind = "rule" }).KindDisplay);

        Assert.Equal("no expiry", ModerationIgnoreRow.FromProto(new NoxModerationIgnore { UserId = 8 }).ExpiresDisplay);
        Assert.Matches(@"^2026-12-0[34] \d\d:00$", ModerationIgnoreRow.FromProto(new NoxModerationIgnore { ExpiresAt = "2026-12-03T22:00:00Z" }).ExpiresDisplay);

        var log = ModerationLogRow.FromProto(new NoxModerationLogEntry
        {
            Id = 1, Action = "mute", Status = "done", TargetName = "Bob", RuleId = 3, Actor = "nox",
            Until = "2026-12-03T10:10:00Z", Reason = "flood", At = "2026-12-03T10:00:00Z",
        });
        Assert.Equal("mute → Bob (rule #3) by nox", log.Summary);
        Assert.Equal("✅", log.StatusIcon);
        Assert.Matches(@"^until 2026-12-0[34] \d\d:10 · flood$", log.Extra);
        Assert.Equal("policy by studio", ModerationLogRow.FromProto(new NoxModerationLogEntry { Action = "policy", Actor = "studio" }).Summary);
        Assert.Equal("delete → 42 by nox", ModerationLogRow.FromProto(new NoxModerationLogEntry { Action = "delete", Actor = "nox", TargetUserId = 42 }).Summary);
        Assert.Equal("⛔", ModerationLogRow.FromProto(new NoxModerationLogEntry { Status = "refused" }).StatusIcon);
        Assert.Equal("💡", ModerationLogRow.FromProto(new NoxModerationLogEntry { Status = "suggested" }).StatusIcon);
        Assert.Equal("error: nope", ModerationLogRow.FromProto(new NoxModerationLogEntry { Error = "nope" }).Extra);
        Assert.Equal("", ModerationLogRow.FromProto(new NoxModerationLogEntry()).AtDisplay);
    }

    [Fact]
    public async Task Refresh_ListsChats_HeaderSummary_AndAllChatsLog()
    {
        var (vm, client, manager) = await Create(c => { c.Log.Add(Entry(1)); c.Log.Add(Entry(2, G2)); });
        await using var _ = manager;
        Assert.Equal(2, vm.Chats.Count);
        Assert.Equal("🛡 Moderation (1)", vm.TabHeader);
        Assert.Equal("2 chats · 1 moderated · 6 actions in 24 h", vm.SummaryDisplay);
        Assert.Null(vm.SelectedChat);
        Assert.Equal(0, client.LogRequests[^1].ChatId);
        Assert.Equal(2, vm.LogEntries.Count);
    }

    [Fact]
    public async Task SelectingAChat_LoadsDetail_FiltersRules_AndKeepsSelectionOnRefresh()
    {
        var (vm, client, manager) = await Create(c => { c.Log.Add(Entry(1)); c.Log.Add(Entry(2, G2)); });
        await using var _ = manager;
        vm.SelectedChat = vm.Chats.First(c => c.ChatId == G1);
        for (int i = 0; i < 200 && vm.Preprocessors.Count == 0; i++) await Task.Delay(10);
        Assert.Equal(G1, client.DetailRequests[^1].ChatId);
        Assert.Equal(new long[] { 1, 2 }, vm.Rules.Select(r => r.Id));
        Assert.Single(vm.Warnings);
        Assert.Single(vm.Ignores);
        Assert.Equal("delete", vm.Preprocessors[0].ActionsDisplay);
        for (int i = 0; i < 200 && client.LogRequests[^1].ChatId != G1; i++) await Task.Delay(10);
        await vm.RefreshAsync();
        Assert.Equal(G1, client.LogRequests[^1].ChatId);
        Assert.Single(vm.LogEntries);

        int detailCalls = client.DetailRequests.Count;
        vm.ShowInactiveRules = true;
        Assert.Equal(3, vm.Rules.Count);
        Assert.Equal(detailCalls, client.DetailRequests.Count); // re-filter only

        await vm.RefreshAsync();
        Assert.NotNull(vm.SelectedChat);
        Assert.Equal(G1, vm.SelectedChat!.ChatId);
        Assert.Same(vm.Chats.First(c => c.ChatId == G1), vm.SelectedChat);

        vm.SelectedChat = null;
        for (int i = 0; i < 200 && vm.Rules.Count > 0; i++) await Task.Delay(10);
        Assert.Empty(vm.Rules);
        Assert.Empty(vm.Preprocessors);
    }

    [Fact]
    public async Task Log_PagesWithLoadMore()
    {
        var (vm, client, manager) = await Create(c => { for (int i = 1; i <= 120; i++) c.Log.Add(Entry(i)); });
        await using var _ = manager;
        Assert.Equal(50, vm.LogEntries.Count);
        Assert.True(vm.LogHasMore);
        Assert.Equal(120u, vm.LogTotal);
        await vm.LoadMoreLogAsync();
        await vm.LoadMoreLogAsync();
        Assert.Equal(120, vm.LogEntries.Count);
        Assert.False(vm.LogHasMore);
        Assert.Equal(Enumerable.Range(1, 120).Reverse().Select(i => (long)i), vm.LogEntries.Select(e => e.Id));
        Assert.Equal(21, client.LogRequests[^1].BeforeId); // pages: 120..71, 70..21, 20..1
    }

    [Fact]
    public async Task AdminActions_SendRequests_ConfirmAndReportErrors()
    {
        var (vm, client, manager) = await Create();
        await using var _ = manager;
        await vm.ToggleEnabledAsync(); // no chat selected: no-op
        Assert.Empty(client.Actions);

        vm.SelectedChat = vm.Chats.First(c => c.ChatId == G1);
        for (int i = 0; i < 200 && vm.Rules.Count == 0; i++) await Task.Delay(10);

        vm.ConfirmAction = _ => false;
        await vm.ToggleEnabledAsync();
        await vm.ArchiveRuleAsync(vm.Rules[0]);
        await vm.ClearWarningsAsync(vm.Warnings[0]);
        Assert.Empty(client.Actions);

        vm.ConfirmAction = _ => true;
        await vm.ToggleEnabledAsync();
        Assert.Equal(("disable", G1), (client.Actions[^1].Action, client.Actions[^1].ChatId));
        Assert.False(vm.SelectedChat!.Enabled);
        await vm.ToggleEnabledAsync();
        Assert.Equal("enable", client.Actions[^1].Action);

        await vm.SetAutonomyAsync("suggest");
        Assert.Equal(("set_autonomy", "suggest"), (client.Actions[^1].Action, client.Actions[^1].Value));
        Assert.Equal("suggest", vm.SelectedChat!.Autonomy);
        Assert.Equal(new[] { "suggest", "act_and_notify", "act_silently" }, vm.AutonomyOptions);

        await vm.ArchiveRuleAsync(vm.Rules.First(r => r.Id == 2));
        Assert.Equal(("archive_rule", 2L), (client.Actions[^1].Action, client.Actions[^1].RuleId));
        await vm.ClearWarningsAsync(vm.Warnings[0]);
        Assert.Equal(("clear_warnings", 7L), (client.Actions[^1].Action, client.Actions[^1].UserId));

        client.ActionError = "no such rule in this chat";
        await vm.ArchiveRuleAsync(vm.Rules[0]);
        Assert.Equal("no such rule in this chat", vm.StatusMessage);
    }

    [Fact]
    public async Task RpcFailure_ShowsStatus()
    {
        var (vm, client, manager) = await Create();
        await using var _ = manager;
        client.Fail = true;
        await vm.RefreshAsync();
        Assert.Equal("Moderation unavailable: bridge down", vm.StatusMessage);
    }
}
