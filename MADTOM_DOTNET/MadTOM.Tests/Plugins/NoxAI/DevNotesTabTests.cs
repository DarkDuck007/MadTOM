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

/// Debug -> Dev Notes: notes Nox sends to the developer, status changes and replies (wake / next turn).
[Collection("Sequential")]
public class DevNotesTabTests
{
    private sealed class Client : NoxChatControlService.NoxChatControlServiceClient
    {
        public List<NoxListDevNotesRequest> ListRequests { get; } = new();
        public List<NoxDevNoteActionRequest> Actions { get; } = new();
        public List<NoxDevNote> Notes { get; } = new();
        public string? ActionError { get; set; }

        private static AsyncUnaryCall<T> Call<T>(T value) =>
            new(Task.FromResult(value), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxListDevNotesResponse> ListDevNotesAsync(NoxListDevNotesRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            ListRequests.Add(request);
            var matching = Notes.Where(n => request.Status == "" || n.Status == request.Status)
                .Where(n => request.BeforeId == 0 || n.Id < request.BeforeId)
                .OrderByDescending(n => n.Id).ToList();
            var limit = request.Limit == 0 ? 50 : (int)request.Limit;
            var page = matching.Take(limit).ToList();
            var res = new NoxListDevNotesResponse
            {
                NextBeforeId = matching.Count > limit ? page[^1].Id : 0,
                OpenCount = (uint)Notes.Count(n => n.Status == "open"),
                ReceivedCount = (uint)Notes.Count(n => n.Status == "received"),
                ClosedCount = (uint)Notes.Count(n => n.Status == "closed"),
            };
            res.Notes.AddRange(page.Select(n => n.Clone()));
            return Call(res);
        }

        public override AsyncUnaryCall<NoxDevNoteActionResponse> DevNoteActionAsync(NoxDevNoteActionRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Actions.Add(request);
            if (ActionError != null) return Call(new NoxDevNoteActionResponse { Ok = false, Error = ActionError });
            var note = Notes.FirstOrDefault(n => n.Id == request.Id);
            if (note == null) return Call(new NoxDevNoteActionResponse { Ok = false, Error = $"no dev note #{request.Id}" });
            switch (request.Action)
            {
                case "set_status": note.Status = request.Status; break;
                case "delete": Notes.Remove(note); return Call(new NoxDevNoteActionResponse { Ok = true });
                case "reply":
                    note.Replies.Add(new NoxDevNoteReply { Id = note.Replies.Count + 1, Text = request.Text, Mode = request.Mode, CreatedAt = "2026-12-02T10:00:00Z" });
                    note.Status = request.Close ? "closed" : "received";
                    break;
            }
            return Call(new NoxDevNoteActionResponse { Ok = true, Note = note.Clone() });
        }
    }

    private static readonly NoxNodeModel Node =
        new("node-1", "test-node", "", "node-1", LogMode: MADTOM.Plugins.Telemetry.Proto.V1.TelemetryOptInMode.OptInOff);

    private static NoxDevNote Note(long id, string status = "open", long chatId = -100555, long user = 4242) => new()
    {
        Id = id, CreatedAt = "2026-12-01T09:30:00+00:00", UpdatedAt = "2026-12-01T09:30:00+00:00", ChatId = chatId,
        ChatTitle = chatId == 0 ? "MADTOM Studio" : "Test Group", ChatType = chatId == 0 ? "studio" : "supergroup",
        RequesterUserId = user, RequesterName = user == 0 ? "" : "Sara", RequesterUsername = user == 0 ? "" : "sara",
        Reason = "bug", Text = $"edit_message fails on captions #{id}\nsecond line", Status = status, TelegramSent = true,
    };

    private static async Task<(DevNotesTabViewModel vm, Client client, NoxNodeManager manager)> Create(params NoxDevNote[] notes)
    {
        var client = new Client();
        client.Notes.AddRange(notes);
        var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);
        var vm = new DevNotesTabViewModel(manager) { ConfirmAction = _ => true };
        Assert.Empty(client.ListRequests); // the constructor must not call the node
        vm.SelectedNode = Node;
        for (int i = 0; i < 200 && client.ListRequests.Count == 0; i++) await Task.Delay(10);
        await vm.RefreshAsync();
        return (vm, client, manager);
    }

    [Fact]
    public void Rows_FormatChatRequesterPreviewAndTelegram()
    {
        var row = DevNoteRow.FromProto(Note(1));
        Assert.Equal("Test Group (-100555)", row.ChatDisplay);
        Assert.Equal("Sara @sara (4242)", row.RequesterDisplay);
        Assert.Equal("bug", row.ReasonDisplay);
        Assert.Equal("edit_message fails on captions #1", row.Preview);
        Assert.Equal("sent to Telegram", row.TelegramDisplay);
        Assert.True(row.IsOpen);
        Assert.False(row.IsClosed);
        Assert.Matches(@"^2026-12-0[12] \d\d:30$", row.CreatedDisplay);

        var nox = DevNoteRow.FromProto(new NoxDevNote { Id = 2, Text = new string('x', 200), TelegramError = "blocked" });
        Assert.Equal("Studio", nox.ChatDisplay);
        Assert.Equal("Nox", nox.RequesterDisplay);
        Assert.Equal("note", nox.ReasonDisplay);
        Assert.Equal(new string('x', 120) + "…", nox.Preview);
        Assert.Equal("Telegram failed: blocked", nox.TelegramDisplay);
        Assert.Equal("", nox.CreatedDisplay);

        Assert.Equal("Sara (4242)", DevNoteRow.FromProto(new NoxDevNote { RequesterUserId = 4242, RequesterName = "Sara" }).RequesterDisplay);
        Assert.Equal("4242", DevNoteRow.FromProto(new NoxDevNote { RequesterUserId = 4242 }).RequesterDisplay);
        Assert.Equal("-5", DevNoteRow.FromProto(new NoxDevNote { ChatId = -5 }).ChatDisplay);

        var pending = DevNoteReplyRow.FromProto(new NoxDevNoteReply { Mode = "wake" });
        Assert.Equal("waiting for Nox", pending.StateDisplay);
        Assert.Equal("woke Nox", pending.ModeDisplay);
        var seen = DevNoteReplyRow.FromProto(new NoxDevNoteReply { Mode = "context", DeliveredAt = "2026-12-02T10:00:00Z" });
        Assert.Equal("seen by Nox", seen.StateDisplay);
        Assert.Equal("next turn", seen.ModeDisplay);
    }

    [Fact]
    public async Task Refresh_DefaultsToOpen_ShowsCountsAndHeader()
    {
        var (vm, client, manager) = await Create(Note(1), Note(2, "received"), Note(3), Note(4, "closed"));
        await using var _ = manager;

        Assert.Equal("open", client.ListRequests.Last().Status);
        Assert.Equal(new long[] { 3, 1 }, vm.Notes.Select(n => n.Id));
        Assert.Equal("2 open · 1 received · 1 closed", vm.CountsDisplay);
        Assert.Equal("📨 Dev Notes (2)", vm.TabHeader);
        Assert.False(vm.HasMore);

        vm.StatusFilter = "all";
        for (int i = 0; i < 200 && vm.Notes.Count != 4; i++) await Task.Delay(10);
        Assert.Equal("", client.ListRequests.Last().Status);
        Assert.Equal(4, vm.Notes.Count);
    }

    [Fact]
    public async Task LoadMore_PagesWithBeforeId()
    {
        var notes = Enumerable.Range(1, 60).Select(i => Note(i)).ToArray();
        var (vm, client, manager) = await Create(notes);
        await using var _ = manager;

        Assert.Equal(50, vm.Notes.Count);
        Assert.True(vm.HasMore);
        await vm.LoadMoreAsync();
        Assert.Equal(11, client.ListRequests.Last().BeforeId);
        Assert.Equal(60, vm.Notes.Count);
        Assert.Equal(Enumerable.Range(1, 60).Reverse().Select(i => (long)i), vm.Notes.Select(n => n.Id));
        Assert.False(vm.HasMore);
    }

    [Fact]
    public async Task StatusButtons_SendSetStatus_AndDeleteAsksFirst()
    {
        var (vm, client, manager) = await Create(Note(1), Note(2));
        await using var _ = manager;
        vm.StatusFilter = "all";
        for (int i = 0; i < 200 && client.ListRequests.Last().Status != ""; i++) await Task.Delay(10);
        await vm.RefreshAsync();

        await vm.MarkReceivedAsync(vm.Notes.Single(n => n.Id == 1));
        Assert.Equal(("set_status", "received", 1L), (client.Actions[^1].Action, client.Actions[^1].Status, client.Actions[^1].Id));
        await vm.CloseNoteAsync(vm.Notes.Single(n => n.Id == 1));
        Assert.Equal("closed", client.Actions[^1].Status);
        await vm.ReopenNoteAsync(vm.Notes.Single(n => n.Id == 1));
        Assert.Equal("open", client.Actions[^1].Status);
        Assert.True(vm.Notes.Single(n => n.Id == 1).IsOpen);

        string? asked = null;
        vm.ConfirmAction = q => { asked = q; return false; };
        await vm.DeleteNoteAsync(vm.Notes.Single(n => n.Id == 2));
        Assert.Equal("Delete dev note #2?", asked);
        Assert.Equal(3, client.Actions.Count);

        vm.ConfirmAction = _ => true;
        await vm.DeleteNoteAsync(vm.Notes.Single(n => n.Id == 2));
        Assert.Equal("delete", client.Actions[^1].Action);
        Assert.DoesNotContain(vm.Notes, n => n.Id == 2);

        client.ActionError = "database is locked";
        await vm.CloseNoteAsync(vm.Notes.Single());
        Assert.Contains("database is locked", vm.StatusMessage);
    }

    [Fact]
    public async Task SendReply_DefaultsToContext_WakeAndCloseAreOptIn()
    {
        var (vm, client, manager) = await Create(Note(1), Note(2));
        await using var _ = manager;

        await vm.SendReplyAsync();
        Assert.Empty(client.Actions); // nothing selected

        vm.SelectedNote = vm.Notes.Single(n => n.Id == 1);
        vm.ReplyText = "   ";
        await vm.SendReplyAsync();
        Assert.Empty(client.Actions); // blank text

        vm.ReplyText = "  Fixed, try again.  ";
        await vm.SendReplyAsync();
        var a = client.Actions.Single();
        Assert.Equal(("reply", 1L, "Fixed, try again.", "context", false), (a.Action, a.Id, a.Text, a.Mode, a.Close));
        Assert.Equal("", vm.ReplyText);
        Assert.Equal(1, vm.OpenCount);

        vm.StatusFilter = "all";
        for (int i = 0; i < 200 && client.ListRequests.Last().Status != ""; i++) await Task.Delay(10);
        await vm.RefreshAsync();
        vm.SelectedNote = vm.Notes.Single(n => n.Id == 2);
        vm.ReplyText = "On it";
        vm.ReplyWake = true;
        vm.ReplyAndClose = true;
        await vm.SendReplyAsync();
        Assert.Equal(("wake", true), (client.Actions[^1].Mode, client.Actions[^1].Close));
        Assert.True(vm.Notes.Single(n => n.Id == 2).IsClosed);
        Assert.Equal(2, vm.SelectedNote?.Id); // selection kept across the refresh
        var reply = Assert.Single(vm.SelectedNote!.Replies);
        Assert.Equal("waiting for Nox", reply.StateDisplay);
    }
}
