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

/// Debug -> Links: messengers Nox is on and chats linked over Telegram and Bale.
[Collection("Sequential")]
public class LinksTabTests
{
    private const long Bale = 4_500_000_000_000_077L;

    private sealed class Client : NoxChatControlService.NoxChatControlServiceClient
    {
        public int Lists;
        public List<NoxChatLinkActionRequest> Actions { get; } = new();
        public NoxListChatLinksResponse State { get; } = new() { LinksEnabled = true, CanMerge = true };
        public string? ActionError { get; set; }

        private static AsyncUnaryCall<T> Call<T>(T value) =>
            new(Task.FromResult(value), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxListChatLinksResponse> ListChatLinksAsync(NoxListChatLinksRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Lists++;
            return Call(State.Clone());
        }

        public override AsyncUnaryCall<NoxChatLinkActionResponse> ChatLinkActionAsync(NoxChatLinkActionRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            Actions.Add(request);
            if (ActionError != null) return Call(new NoxChatLinkActionResponse { Error = ActionError });
            var link = State.Links.First(l => l.Id == request.Id);
            if (request.Action == "unlink") State.Links.Remove(link);
            else link.Mode = request.Action;
            return Call(new NoxChatLinkActionResponse { Ok = true });
        }
    }

    private static readonly NoxNodeModel Node =
        new("node-1", "test-node", "", "node-1", LogMode: MADTOM.Plugins.Telemetry.Proto.V1.TelemetryOptInMode.OptInOff);

    private static async Task<(LinksTabViewModel vm, Client client)> Create()
    {
        var client = new Client();
        client.State.Messengers.Add(new NoxMessenger { Name = "telegram", State = "on", Username = "noxbot" });
        client.State.Messengers.Add(new NoxMessenger { Name = "bale", State = "waiting" });
        client.State.Links.Add(new NoxChatLink
        {
            Id = 3, Kind = "dm", Mode = "merge", TelegramChatId = 555000, TelegramName = "Sara", BaleChatId = Bale,
            VmHomeChatId = Bale, VmMerging = true, CreatedAt = "2027-01-01T00:00:00Z", CreatedBy = 555000, ConfirmedBy = Bale,
        });
        var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);
        var vm = new LinksTabViewModel(manager) { SelectedNode = Node };
        Assert.Equal(0, client.Lists); // nothing is asked while the tab is hidden
        await vm.RefreshAsync();
        return (vm, client);
    }

    [Fact]
    public async Task ShowsMessengersAndLinks()
    {
        var (vm, client) = await Create();
        Assert.Equal("Telegram @noxbot", vm.Messengers[0].Title);
        Assert.True(vm.Messengers[0].IsOn);
        Assert.Equal("Bale", vm.Messengers[1].Title);
        Assert.True(vm.Messengers[1].IsProblem);
        var link = Assert.Single(vm.Links);
        Assert.Equal("Sara\u200E (555000)", link.TelegramDisplay);
        Assert.Equal(Bale.ToString(), link.BaleDisplay);
        Assert.Equal("one conversation", link.ModeDisplay);
        Assert.StartsWith("VM: Bale's, Nox is still copying", link.VmDisplay);
        Assert.Equal("🔗 Links (1)", vm.TabHeader);
        Assert.Equal("", vm.Note);

        client.State.CanMerge = false;
        await vm.RefreshAsync();
        Assert.Contains("history_mode", vm.Note);
    }

    [Fact]
    public async Task ModeSwitchesAndUnlinkAsksFirst()
    {
        var (vm, client) = await Create();
        await vm.ToggleModeAsync(vm.Links[0]);
        Assert.Equal("isolate", client.Actions.Single().Action);
        Assert.Equal("Merge", vm.Links[0].ToggleModeText);

        await vm.UnlinkAsync(vm.Links[0]);
        Assert.True(vm.Links[0].IsConfirmingUnlink);
        vm.CancelUnlink(vm.Links[0]);
        Assert.False(vm.Links[0].IsConfirmingUnlink);
        Assert.Single(client.Actions);

        client.ActionError = "I'm working in the VM right now.";
        await vm.UnlinkAsync(vm.Links[0]);
        await vm.UnlinkAsync(vm.Links[0]);
        Assert.Equal("I'm working in the VM right now.", vm.StatusMessage);
        Assert.False(vm.Links[0].IsConfirmingUnlink);

        client.ActionError = null;
        await vm.UnlinkAsync(vm.Links[0]);
        await vm.UnlinkAsync(vm.Links[0]);
        Assert.Equal("unlink", client.Actions[^1].Action);
        Assert.Empty(vm.Links);
        Assert.Equal("🔗 Links", vm.TabHeader);
    }

    [Fact]
    public async Task OpeningTheTabLoadsIt()
    {
        var (vm, client) = await Create();
        int before = client.Lists;
        vm.IsActive = true;
        for (int i = 0; i < 200 && client.Lists == before; i++) await Task.Delay(10);
        Assert.Equal(before + 1, client.Lists);
        vm.Dispose();
    }

    [Theory]
    [InlineData(555000L, false)]
    [InlineData(-1_004_444_444_444L, false)]
    [InlineData(-3_999_999_999_999L, false)]
    [InlineData(-8_500_000_000_000_001L, false)] // a guest session
    [InlineData(Bale, true)]
    [InlineData(-4_500_000_000_005_001L, true)]
    [InlineData(-100_000_000_005_001L, true)]
    public void ChatsKnowTheirMessenger(long chatId, bool bale) =>
        Assert.Equal(bale, new ChatGroupModel { ChatId = chatId }.IsBale);
}
