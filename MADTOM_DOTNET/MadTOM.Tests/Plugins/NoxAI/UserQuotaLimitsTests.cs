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

/// <summary>User Quotas tab: "Limits &amp; overrides" picker (plans/2026-12-05-quota-overrides-all).</summary>
[Collection("Sequential")]
public class UserQuotaLimitsTests
{
    private sealed class Client : NoxChatControlService.NoxChatControlServiceClient
    {
        public List<NoxQuotaSubjectsRequest> SubjectRequests { get; } = new();
        public List<NoxQuotaLimitsRequest> LimitRequests { get; } = new();
        public List<NoxSetQuotaLimitRequest> SetRequests { get; } = new();
        public int ListUserQuotaCalls { get; private set; }
        public string Warning { get; set; } = string.Empty;

        private static AsyncUnaryCall<T> Call<T>(T value) =>
            new(Task.FromResult(value), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxListUserQuotasResponse> ListUserQuotasAsync(NoxListUserQuotasRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            ListUserQuotaCalls++;
            var res = new NoxListUserQuotasResponse { Enabled = true };
            res.TopUsers.Add(new NoxUserQuotaTopUser { UserId = 501, UserName = "Alice", Calls5H = 3, Calls24H = 9, Chats = 2 });
            return Call(res);
        }

        public override AsyncUnaryCall<NoxGetUserQuotaResponse> GetUserQuotaAsync(NoxGetUserQuotaRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default) =>
            Call(new NoxGetUserQuotaResponse { UserId = request.UserId, UserName = "Alice" });

        public override AsyncUnaryCall<NoxBanListResponse> ListBansAsync(NoxBanListRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default) =>
            Call(new NoxBanListResponse());

        public override AsyncUnaryCall<NoxQuotaSubjectsResponse> ListQuotaSubjectsAsync(NoxQuotaSubjectsRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            SubjectRequests.Add(request);
            var res = new NoxQuotaSubjectsResponse();
            if (request.Kind == "chat")
            {
                res.Subjects.Add(new NoxQuotaSubject { Kind = "chat", Id = -100500, Name = "Wonderland", ChatType = "supergroup", Overrides = 1 });
            }
            else if (request.Query == "777")
            {
                // unknown user: nothing returned
            }
            else
            {
                res.Subjects.Add(new NoxQuotaSubject { Kind = "user", Id = 501, Name = "Alice", Username = "alice", Overrides = 3, Exempt = true });
                res.Subjects.Add(new NoxQuotaSubject { Kind = "user", Id = 502, Name = "", Admin = true, Exempt = true });
            }
            return Call(res);
        }

        public override AsyncUnaryCall<NoxQuotaLimitsResponse> GetQuotaLimitsAsync(NoxQuotaLimitsRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            LimitRequests.Add(request);
            var res = new NoxQuotaLimitsResponse { Kind = request.Kind, Id = request.Id, Name = "Alice" };
            res.Limits.Add(new NoxQuotaLimit { Key = "exempt", Group = "General", Label = "Exempt", Unit = "flag", DefaultValue = 0, OverrideValue = 1, EffectiveValue = 1 });
            res.Limits.Add(new NoxQuotaLimit { Key = "studio.day", Group = "Studio", Label = "Jobs per day", Unit = "jobs", DefaultValue = 6, EffectiveValue = 6, Used = 2.5 });
            res.Limits.Add(new NoxQuotaLimit { Key = "studio.hour", Group = "Studio", Label = "Jobs per hour", Unit = "jobs", DefaultValue = 2, OverrideValue = 0, EffectiveValue = 0 });
            res.Limits.Add(new NoxQuotaLimit { Key = "llm.user_5h", Group = "LLM", Label = "Calls 5h", Unit = "calls", DefaultValue = 0, EffectiveValue = 0 });
            return Call(res);
        }

        public override AsyncUnaryCall<NoxSetQuotaLimitResponse> SetQuotaLimitAsync(NoxSetQuotaLimitRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            SetRequests.Add(request);
            return Call(new NoxSetQuotaLimitResponse { Ok = true, Warning = Warning });
        }
    }

    private static readonly NoxNodeModel Node =
        new("node-1", "test-node", "", "node-1", LogMode: MADTOM.Plugins.Telemetry.Proto.V1.TelemetryOptInMode.OptInOff);

    private static (UserQuotasTabViewModel vm, Client client, NoxNodeManager manager) Create()
    {
        var client = new Client();
        var manager = new NoxNodeManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);
        var vm = new UserQuotasTabViewModel(manager) { ConfirmAction = _ => true };
        return (vm, client, manager);
    }

    private static async Task Attach(UserQuotasTabViewModel vm, Client client)
    {
        vm.SelectedNode = Node;
        for (int i = 0; i < 200 && client.SubjectRequests.Count == 0; i++) await Task.Delay(10);
        await vm.RefreshSubjectsAsync();
    }

    private static async Task Select(UserQuotasTabViewModel vm, Client client, QuotaSubjectRow row)
    {
        int before = client.LimitRequests.Count;
        vm.SelectedSubject = row;
        for (int i = 0; i < 200 && client.LimitRequests.Count == before; i++) await Task.Delay(10);
        await vm.LoadSubjectLimitsAsync();
    }

    [Theory]
    [InlineData(3.0, "jobs", "studio.day", "3 jobs")]
    [InlineData(2.5, "MB", "workspace.max_mb", "2.5 MB")]
    [InlineData(0.0, "jobs", "studio.day", "Unlimited")]
    [InlineData(0.0, "posts", "channels.posts_per_day", "Off")]
    [InlineData(1.0, "flag", "exempt", "Yes")]
    [InlineData(0.0, "flag", "exempt", "No")]
    public void FormatLimitValue_Cases(double value, string unit, string key, string expected) =>
        Assert.Equal(expected, UserQuotasTabViewModel.FormatLimitValue(value, unit, key));

    [Fact]
    public async Task Subjects_LoadWithFilterAndRowDisplays()
    {
        var (vm, client, manager) = Create();
        await using var mgr = manager;
        await Attach(vm, client);

        Assert.Equal(new[] { "user", "chat", "overridden" }, vm.SubjectFilterOptions.Select(o => o.Value));
        Assert.Equal("user", client.SubjectRequests.Last().Kind);
        Assert.Equal(2, vm.Subjects.Count);
        var alice = vm.Subjects[0];
        Assert.Equal("Alice", alice.Display);
        Assert.Equal("@alice · 501", alice.Subtitle);
        Assert.Equal("EXEMPT", alice.Badge);
        Assert.Equal("3 overrides", alice.OverridesDisplay);
        Assert.Equal("502", vm.Subjects[1].Display);
        Assert.Equal("ADMIN", vm.Subjects[1].Badge);

        vm.SelectedSubjectFilter = vm.SubjectFilterOptions.First(o => o.Value == "chat");
        for (int i = 0; i < 200 && client.SubjectRequests.Last().Kind != "chat"; i++) await Task.Delay(10);
        await vm.RefreshSubjectsAsync();
        var chat = Assert.Single(vm.Subjects);
        Assert.Equal("supergroup · -100500", chat.Subtitle);
        Assert.Equal("1 override", chat.OverridesDisplay);

        vm.SelectedSubjectFilter = vm.SubjectFilterOptions.First(o => o.Value == "overridden");
        await vm.RefreshSubjectsAsync();
        var req = client.SubjectRequests.Last();
        Assert.True(req.OnlyOverridden);
        Assert.Equal(string.Empty, req.Kind);
    }

    [Fact]
    public async Task SelectingSubject_LoadsLimitsAndFillsLlmEditor()
    {
        var (vm, client, manager) = Create();
        await using var mgr = manager;
        await Attach(vm, client);
        await Select(vm, client, vm.Subjects[0]);

        Assert.True(vm.HasSubject);
        Assert.Equal("501", vm.EditorUserIdText);
        var req = client.LimitRequests.Last();
        Assert.Equal(("user", 501L), (req.Kind, req.Id));
        Assert.Equal(new[] { "exempt", "studio.day", "studio.hour", "llm.user_5h" }, vm.SubjectLimits.Select(l => l.Key));

        var exempt = vm.SubjectLimits[0];
        Assert.True(exempt.IsFlag && exempt.EditFlag && exempt.HasOverride);
        Assert.True(exempt.IsFirstInGroup);
        var day = vm.SubjectLimits[1];
        Assert.False(day.HasOverride);
        Assert.Equal("—", day.OverrideDisplay);
        Assert.Equal("6 jobs", day.DefaultDisplay);
        Assert.Equal("6", day.EditText);
        Assert.Equal("2.5 / 6 jobs", day.UsedDisplay);
        Assert.True(day.IsFirstInGroup);
        var hour = vm.SubjectLimits[2];
        Assert.False(hour.IsFirstInGroup);
        Assert.Equal("Unlimited", hour.OverrideDisplay);
        Assert.Equal("0", hour.EditText);
        Assert.Equal("—", hour.UsedDisplay);
    }

    [Fact]
    public async Task SetAndReset_SendRequestsAndRefresh()
    {
        var (vm, client, manager) = Create();
        await using var mgr = manager;
        await Attach(vm, client);
        await Select(vm, client, vm.Subjects[0]);

        var day = vm.SubjectLimits.First(l => l.Key == "studio.day");
        day.EditText = "-1";
        Assert.False(vm.TryBuildSetLimitRequest(day, out _, out var error));
        Assert.Contains(">= 0", error);
        day.EditText = "12.5";
        Assert.True(vm.TryBuildSetLimitRequest(day, out var built, out _));
        Assert.Equal(("user", 501L, "studio.day", 12.5, false), (built.Kind, built.Id, built.Key, built.Value, built.Reset));

        int loads = client.LimitRequests.Count;
        client.Warning = "sandbox daemon unreachable";
        day.EditText = "4";
        await vm.SetLimitAsync(day);
        var sent = client.SetRequests.Last();
        Assert.Equal(("studio.day", 4.0, false), (sent.Key, sent.Value, sent.Reset));
        Assert.True(client.LimitRequests.Count > loads);
        Assert.Contains("sandbox daemon unreachable", vm.StatusMessage);

        var exempt = vm.SubjectLimits.First(l => l.Key == "exempt");
        exempt.EditFlag = false;
        await vm.SetLimitAsync(exempt);
        Assert.Equal(0.0, client.SetRequests.Last().Value);

        var hour = vm.SubjectLimits.First(l => l.Key == "studio.hour");
        await vm.ResetLimitAsync(hour);
        Assert.True(client.SetRequests.Last().Reset);
        Assert.Equal("studio.hour", client.SetRequests.Last().Key);

        int llmLists = client.ListUserQuotaCalls;
        var llm = vm.SubjectLimits.First(l => l.Key == "llm.user_5h");
        llm.EditText = "5";
        await vm.SetLimitAsync(llm);
        Assert.True(client.ListUserQuotaCalls > llmLists);
    }

    [Fact]
    public async Task SetWithoutSubject_IsRejected()
    {
        var (vm, client, manager) = Create();
        await using var mgr = manager;
        var row = new QuotaLimitRow { Key = "studio.day", Unit = "jobs", EditText = "3" };
        Assert.False(vm.TryBuildSetLimitRequest(row, out _, out var error));
        Assert.Contains("Select a user or chat", error);
        await vm.SetLimitAsync(row);
        Assert.Empty(client.SetRequests);
    }

    [Fact]
    public async Task SelectUserSubject_FindsOrSynthesizesUser()
    {
        var (vm, client, manager) = Create();
        await using var mgr = manager;
        await Attach(vm, client);

        await vm.SelectUserSubjectAsync(501);
        Assert.Equal(501, vm.SelectedSubject?.Id);
        Assert.Equal("user", vm.SelectedSubjectFilter.Value);

        await vm.SelectUserSubjectAsync(777);
        Assert.NotNull(vm.SelectedSubject);
        Assert.Equal(("user", 777L), (vm.SelectedSubject!.Kind, vm.SelectedSubject.Id));
        for (int i = 0; i < 200 && client.LimitRequests.All(r => r.Id != 777); i++) await Task.Delay(10);
        Assert.Contains(client.LimitRequests, r => r.Id == 777);
    }
}
