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

/// Debug -> Channels: channels Nox is bound to, their settings and brief, recent posts, open drafts and the log.
[Collection("Sequential")]
public class ChannelsTabTests
{
    private sealed class Client : NoxChatControlService.NoxChatControlServiceClient
    {
        public List<NoxChannel> Channels { get; } = new();
        public Dictionary<long, NoxGetChannelResponse> Details { get; } = new();
        public List<NoxChannelLogEntry> Log { get; } = new();
        public List<NoxChannelAdminActionRequest> Actions { get; } = new();
        public List<NoxGetChannelRequest> DetailRequests { get; } = new();
        public List<NoxListChannelLogRequest> LogRequests { get; } = new();
        public int ListCalls { get; private set; }
        public string? ActionError { get; set; }
        public bool Fail { get; set; }

        private static AsyncUnaryCall<T> Call<T>(T value) =>
            new(Task.FromResult(value), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxListChannelsResponse> ListChannelsAsync(NoxListChannelsRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            ListCalls++;
            if (Fail) throw new RpcException(new Status(StatusCode.Unavailable, "bridge down"));
            var res = new NoxListChannelsResponse();
            res.Channels.AddRange(Channels.Select(c => c.Clone()));
            return Call(res);
        }

        public override AsyncUnaryCall<NoxGetChannelResponse> GetChannelAsync(NoxGetChannelRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            DetailRequests.Add(request);
            if (!Details.TryGetValue(request.ChannelId, out var d)) return Call(new NoxGetChannelResponse { Error = "unknown channel" });
            var res = d.Clone();
            res.Channel = Channels.First(c => c.ChannelId == request.ChannelId).Clone();
            return Call(res);
        }

        public override AsyncUnaryCall<NoxListChannelLogResponse> ListChannelLogAsync(NoxListChannelLogRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            LogRequests.Add(request);
            var matching = Log.Where(e => e.ChannelId == request.ChannelId)
                .Where(e => request.BeforeId == 0 || e.Id < request.BeforeId)
                .OrderByDescending(e => e.Id).ToList();
            var limit = request.Limit == 0 ? 50 : (int)request.Limit;
            var page = matching.Take(limit).ToList();
            var res = new NoxListChannelLogResponse
            {
                NextBeforeId = matching.Count > limit ? page[^1].Id : 0,
                Total = (uint)Log.Count(e => e.ChannelId == request.ChannelId),
            };
            res.Entries.AddRange(page.Select(e => e.Clone()));
            return Call(res);
        }

        public override AsyncUnaryCall<NoxChannelAdminActionResponse> ChannelAdminActionAsync(NoxChannelAdminActionRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Actions.Add(request);
            if (ActionError != null) return Call(new NoxChannelAdminActionResponse { Ok = false, Error = ActionError });
            var ch = Channels.First(c => c.ChannelId == request.ChannelId);
            switch (request.Action)
            {
                case "chat_when_called": ch.ChatWhenCalled = request.Enabled; break;
                case "command_posts": ch.CommandPosts = request.Enabled; break;
                case "set_brief": ch.Brief = request.Text; ch.BriefBy = "studio"; break;
                case "discard_draft":
                    var d = Details[ch.ChannelId];
                    var draft = d.Drafts.First(x => x.Id == request.DraftId);
                    d.Drafts.Remove(draft);
                    ch.OpenDrafts = (uint)d.Drafts.Count;
                    break;
            }
            return Call(new NoxChannelAdminActionResponse { Ok = true });
        }
    }

    private static readonly NoxNodeModel Node =
        new("node-1", "test-node", "", "node-1", LogMode: MADTOM.Plugins.Telemetry.Proto.V1.TelemetryOptInMode.OptInOff);

    private const long C1 = -1001111;
    private const long C2 = -1002222;

    private static NoxChannel Channel(long id, bool canPost)
    {
        var c = new NoxChannel
        {
            ChannelId = id, Title = id == C1 ? "Cat News" : "", Username = id == C1 ? "catnews" : "",
            LinkedGroupId = id == C1 ? -1009999 : 0, AddedBy = 701, BotStatus = canPost ? "administrator" : "member",
            ChatWhenCalled = true, CommandPosts = true, Brief = id == C1 ? "Cat facts only." : "", BriefBy = "user:701",
            PostsToday = 2, MaxPostsPerDay = 30, OpenDrafts = id == C1 ? 1u : 0u,
        };
        if (canPost) c.BotRights.Add("can_post_messages");
        return c;
    }

    private static NoxGetChannelResponse Detail(long id)
    {
        var d = new NoxGetChannelResponse();
        d.RecentPosts.Add(new NoxChannelPost { MessageId = 12, By = "nox", Text = "Cats nap.", At = "2026-12-03T10:00:00Z" });
        d.RecentPosts.Add(new NoxChannelPost { MessageId = 11, By = "Sara", Text = "Morning!", At = "2026-12-03T09:00:00Z" });
        if (id == C1)
            d.Drafts.Add(new NoxChannelDraft { Id = 5, ChannelId = id, Kind = "edit", TargetMessageId = 12, Text = "Cats nap a lot.", ManagerId = 702, Status = "open", CreatedAt = "2026-12-03T10:05:00Z" });
        return d;
    }

    private static NoxChannelLogEntry Entry(long id, long channel = C1) => new()
    {
        Id = id, ChannelId = channel, At = "2026-12-03T10:00:00Z", Actor = "nox", Action = "post", Status = "done", MessageId = 12,
    };

    private static async Task<(ChannelsTabViewModel vm, Client client, NoxNodeManager manager)> Create(Action<Client>? setup = null)
    {
        var client = new Client();
        client.Channels.Add(Channel(C1, true));
        client.Channels.Add(Channel(C2, false));
        foreach (var c in client.Channels) client.Details[c.ChannelId] = Detail(c.ChannelId);
        setup?.Invoke(client);
        var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);
        var vm = new ChannelsTabViewModel(manager) { ConfirmAction = _ => true };
        Assert.Equal(0, client.ListCalls); // the constructor must not call the node
        vm.SelectedNode = Node;
        for (int i = 0; i < 200 && client.ListCalls == 0; i++) await Task.Delay(10);
        await vm.RefreshAsync();
        return (vm, client, manager);
    }

    private static async Task Select(ChannelsTabViewModel vm, long id)
    {
        vm.SelectedChannel = vm.Channels.First(c => c.ChannelId == id);
        for (int i = 0; i < 200 && vm.Posts.Count == 0; i++) await Task.Delay(10);
    }

    [Fact]
    public void Rows_Format()
    {
        var c = ChannelRow.FromProto(Channel(C1, true));
        Assert.Equal("Cat News @catnews", c.ChannelDisplay);
        Assert.Equal("post ✔ edit ✖ delete ✖", c.RightsDisplay);
        Assert.True(c.CanPost);
        Assert.Equal("admin", c.StateDisplay);
        Assert.Equal("called: on · /nox: on", c.SettingsDisplay);
        Assert.Equal("2/30 posts today", c.PostsDisplay);
        Assert.True(c.HasBrief);
        Assert.Equal("discussion group -1009999", c.LinkedGroupDisplay);

        var off = ChannelRow.FromProto(Channel(C2, false));
        Assert.Equal("-1002222", off.ChannelDisplay);
        Assert.False(off.CanPost);
        Assert.Equal("⚠ member, can't post", off.StateDisplay);
        Assert.Equal("no discussion group", off.LinkedGroupDisplay);
        Assert.False(ChannelRow.FromProto(new NoxChannel()).HasBrief);

        var post = ChannelPostRow.FromProto(new NoxChannelPost { MessageId = 12, By = "nox", At = "2026-12-03T10:00:00Z" });
        Assert.True(post.IsNox);
        Assert.Matches(@"^#12 · Nox · 2026-12-0[34] \d\d:00$", post.Header);
        Assert.StartsWith("#11 · Sara · ", ChannelPostRow.FromProto(new NoxChannelPost { MessageId = 11, By = "Sara" }).Header);

        var draft = ChannelDraftRow.FromProto(new NoxChannelDraft { Id = 5, Kind = "edit", TargetMessageId = 12, ManagerId = 702 });
        Assert.StartsWith("#5 edit of post #12 · manager 702 · ", draft.Header);
        Assert.StartsWith("#6 post · manager 702", ChannelDraftRow.FromProto(new NoxChannelDraft { Id = 6, Kind = "post", ManagerId = 702 }).Header);

        var log = ChannelLogRow.FromProto(new NoxChannelLogEntry { Action = "post", Status = "done", MessageId = 12, Actor = "nox", Detail = "Cats nap." });
        Assert.Equal("post · post #12 by nox", log.Summary);
        Assert.Equal("✅", log.StatusIcon);
        Assert.Equal("Cats nap.", log.Extra);
        Assert.Equal("setting by studio", ChannelLogRow.FromProto(new NoxChannelLogEntry { Action = "setting", Actor = "studio" }).Summary);
        Assert.Equal("⛔", ChannelLogRow.FromProto(new NoxChannelLogEntry { Status = "capped" }).StatusIcon);
        Assert.Equal("📝", ChannelLogRow.FromProto(new NoxChannelLogEntry { Status = "drafted" }).StatusIcon);
        Assert.Equal("error: nope · d", ChannelLogRow.FromProto(new NoxChannelLogEntry { Error = "nope", Detail = "d" }).Extra);
        Assert.Equal("", ChannelLogRow.FromProto(new NoxChannelLogEntry()).AtDisplay);
    }

    [Fact]
    public async Task Refresh_ListsChannels_HeaderAndSummary()
    {
        var (vm, _, manager) = await Create();
        await using var __ = manager;
        Assert.Equal(2, vm.Channels.Count);
        Assert.Equal("📣 Channels (2)", vm.TabHeader);
        Assert.Equal("2 channels · 4 Nox posts today · 1 open drafts", vm.SummaryDisplay);
        Assert.Null(vm.SelectedChannel);
        Assert.Empty(vm.Posts);
    }

    [Fact]
    public async Task SelectingAChannel_LoadsDetailAndLog_AndKeepsSelectionOnRefresh()
    {
        var (vm, client, manager) = await Create(c => { c.Log.Add(Entry(1)); c.Log.Add(Entry(2, C2)); });
        await using var __ = manager;
        await Select(vm, C1);
        Assert.Equal(C1, client.DetailRequests[^1].ChannelId);
        Assert.Equal(new long[] { 12, 11 }, vm.Posts.Select(p => p.MessageId));
        Assert.Single(vm.Drafts);
        Assert.Equal("Cat facts only.", vm.BriefDraft);
        for (int i = 0; i < 200 && vm.LogEntries.Count == 0; i++) await Task.Delay(10);
        Assert.Equal(C1, client.LogRequests[^1].ChannelId);
        Assert.Single(vm.LogEntries);

        await vm.RefreshAsync();
        Assert.Same(vm.Channels.First(c => c.ChannelId == C1), vm.SelectedChannel);

        vm.SelectedChannel = null;
        for (int i = 0; i < 200 && vm.Posts.Count > 0; i++) await Task.Delay(10);
        Assert.Empty(vm.Posts);
        Assert.Empty(vm.Drafts);
        Assert.Empty(vm.LogEntries);
    }

    [Fact]
    public async Task Log_PagesWithLoadMore()
    {
        var (vm, client, manager) = await Create(c => { for (int i = 1; i <= 120; i++) c.Log.Add(Entry(i)); });
        await using var __ = manager;
        await Select(vm, C1);
        for (int i = 0; i < 200 && vm.LogEntries.Count == 0; i++) await Task.Delay(10);
        Assert.Equal(50, vm.LogEntries.Count);
        Assert.True(vm.LogHasMore);
        Assert.Equal(120u, vm.LogTotal);
        await vm.LoadMoreLogAsync();
        await vm.LoadMoreLogAsync();
        Assert.Equal(120, vm.LogEntries.Count);
        Assert.False(vm.LogHasMore);
        Assert.Equal(Enumerable.Range(1, 120).Reverse().Select(i => (long)i), vm.LogEntries.Select(e => e.Id));
        Assert.Equal(21, client.LogRequests[^1].BeforeId);
    }

    [Fact]
    public async Task AdminActions_SendRequests_ConfirmAndReportErrors()
    {
        var (vm, client, manager) = await Create();
        await using var __ = manager;
        await vm.ToggleChatWhenCalledAsync(); // nothing selected: no-op
        await vm.SaveBriefAsync();
        Assert.Empty(client.Actions);

        await Select(vm, C1);
        await vm.ToggleChatWhenCalledAsync();
        Assert.Equal(("chat_when_called", false, C1), (client.Actions[^1].Action, client.Actions[^1].Enabled, client.Actions[^1].ChannelId));
        Assert.False(vm.SelectedChannel!.ChatWhenCalled);
        await vm.ToggleChatWhenCalledAsync();
        Assert.True(client.Actions[^1].Enabled);

        await vm.ToggleCommandPostsAsync();
        Assert.Equal(("command_posts", false), (client.Actions[^1].Action, client.Actions[^1].Enabled));
        Assert.False(vm.SelectedChannel!.CommandPosts);

        vm.BriefDraft = "Short and warm.";
        await vm.SaveBriefAsync();
        Assert.Equal(("set_brief", "Short and warm."), (client.Actions[^1].Action, client.Actions[^1].Text));
        Assert.Equal("Short and warm.", vm.SelectedChannel!.Brief);

        vm.ConfirmAction = _ => false;
        await vm.DiscardDraftAsync(vm.Drafts[0]);
        Assert.NotEqual("discard_draft", client.Actions[^1].Action);
        vm.ConfirmAction = _ => true;
        await vm.DiscardDraftAsync(vm.Drafts[0]);
        Assert.Equal(("discard_draft", 5L), (client.Actions[^1].Action, client.Actions[^1].DraftId));
        for (int i = 0; i < 200 && vm.Drafts.Count > 0; i++) await Task.Delay(10);
        Assert.Empty(vm.Drafts);

        client.ActionError = "unknown channel";
        await vm.ToggleCommandPostsAsync();
        Assert.Equal("unknown channel", vm.StatusMessage);
    }

    [Fact]
    public async Task RpcFailure_ShowsStatus()
    {
        var (vm, client, manager) = await Create();
        await using var __ = manager;
        client.Fail = true;
        await vm.RefreshAsync();
        Assert.Equal("Channels unavailable: bridge down", vm.StatusMessage);
    }
}
