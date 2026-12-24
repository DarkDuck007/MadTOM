using System;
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

/// <summary>Studio jobs' VM CPU use (Active Jobs) and per-chat sandbox budgets (Sandbox → Budgets).</summary>
[Collection("Sequential")]
public class StudioCpuAndBudgetTests
{
    private sealed class Client : NoxChatControlService.NoxChatControlServiceClient
    {
        public NoxActiveJobsResponse Jobs { get; set; } = new();
        public int JobCalls { get; private set; }
        public NoxSandboxListVmsResponse Vms { get; set; } = new();
        public int VmCalls { get; private set; }

        private static AsyncUnaryCall<T> Call<T>(T value) =>
            new(Task.FromResult(value), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });

        public override AsyncUnaryCall<NoxActiveJobsResponse> GetActiveJobsAsync(NoxActiveJobsRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            JobCalls++;
            return Call(Jobs);
        }

        public override AsyncUnaryCall<NoxSandboxListVmsResponse> ListSandboxVmsAsync(NoxSandboxListVmsRequest request,
            Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            VmCalls++;
            return Call(Vms);
        }
    }

    private static readonly NoxNodeModel Node =
        new("node-1", "test-node", "", "node-1", LogMode: MADTOM.Plugins.Telemetry.Proto.V1.TelemetryOptInMode.OptInOff);

    private static NoxNodeManager Manager(Client client) =>
        new(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), _ => client);

    private static NoxJobProgressEvent Job(string id, string status = "running", long chat = -5, string type = "studio") => new()
    {
        JobId = id, JobType = type, ChatId = chat,
        Status = status, Progress = 0.5, Details = "d", ElapsedMs = 3000
    };

    // ---------------------------------------------------------------- Active Jobs

    [Fact]
    public void CpuTextAndChatBudget()
    {
        var item = new ActiveJobItemModel { JobId = "D-1", VmCpuSeconds = 38.42, ChatCpuUsedSeconds = 512.7, ChatCpuLimitSeconds = 3600 };
        Assert.Equal("CPU 38.4 s", item.VmCpuText);
        Assert.Equal("VM today 512.7 / 3600 s (14%)", item.ChatBudgetText);
        Assert.False(item.IsChatBudgetLow);

        var none = new ActiveJobItemModel { JobId = "A-1", ChatCpuUsedSeconds = 5 };
        Assert.False(none.HasVmCpu);
        Assert.False(none.HasChatBudget);
        Assert.Equal("", none.VmCpuText);
        Assert.Equal("", none.ChatBudgetText);
        Assert.Equal(0, none.ChatBudgetPercent);
    }

    [Theory]
    [InlineData(2879, 80, false)] // 79.97 %: the warning looks at the exact value, the text is rounded
    [InlineData(2880, 80, true)]
    [InlineData(4000, 100, true)] // over budget: the bar stays full
    public void ChatBudgetWarning(double used, double percent, bool low)
    {
        var item = new ActiveJobItemModel { ChatCpuUsedSeconds = used, ChatCpuLimitSeconds = 3600 };
        Assert.Equal(low, item.IsChatBudgetLow);
        Assert.Equal(percent, Math.Round(item.ChatBudgetPercent));
    }

    [Fact]
    public async Task RefreshCarriesCpuAndStudioSummary()
    {
        var client = new Client();
        var job = Job("D-1");
        (job.VmCpuS, job.ChatCpuUsedS, job.ChatCpuLimitS) = (38.4, 512.7, 3600);
        client.Jobs.ActiveJobs.Add(job);
        client.Jobs.ActiveJobs.Add(Job("S-1", type: "sticker_map"));
        client.Jobs.Studio = new NoxStudioSettings
        {
            CopyToSandbox = true,
            Sandbox = new NoxStudioSandboxSettings { KeepJobs = 5, SyncMaxFileBytes = 52428800, ExecMarginS = 15, LockWaitS = 60 }
        };
        await using var manager = Manager(client);
        var vm = new ActiveJobsTabViewModel(manager) { SelectedNode = Node };
        await vm.RefreshJobs();

        var row = vm.Jobs.Single(j => j.JobId == "D-1");
        Assert.Equal("CPU 38.4 s", row.VmCpuText);
        Assert.Equal("VM today 512.7 / 3600 s (14%)", row.ChatBudgetText);
        Assert.False(vm.Jobs.Single(j => j.JobId == "S-1").HasChatBudget);
        Assert.Equal("Studio: in the chat VM · copy to /data/documents: on · keep 5 jobs · sync ≤ 50 MB · lock wait 60s · exec margin 15s",
            vm.StudioSummary);
    }

    [Fact]
    public async Task StudioSummaryWithoutSandboxSettingsAndWhenMissing()
    {
        var client = new Client { Jobs = new NoxActiveJobsResponse { Studio = new NoxStudioSettings() } };
        await using var manager = Manager(client);
        var vm = new ActiveJobsTabViewModel(manager) { SelectedNode = Node };
        await vm.RefreshJobs();
        Assert.Equal("Studio: in the chat VM · copy to /data/documents: off", vm.StudioSummary);

        client.Jobs = new NoxActiveJobsResponse();
        await vm.RefreshJobs();
        Assert.Equal("", vm.StudioSummary);
    }

    [Fact]
    public async Task LiveEventsKeepCpuAndSelection()
    {
        var client = new Client();
        var job = Job("D-1");
        (job.VmCpuS, job.ChatCpuUsedS, job.ChatCpuLimitS) = (38.4, 512.7, 3600);
        client.Jobs.ActiveJobs.Add(job);
        await using var manager = Manager(client);
        var vm = new ActiveJobsTabViewModel(manager) { SelectedNode = Node };
        await vm.RefreshJobs();

        vm.SelectedJob = vm.Jobs[0];
        vm.OnJobEventReceived(Job("D-1", status: "completed")); // events carry no CPU fields
        Assert.Equal("D-1", vm.SelectedJob?.JobId);
        Assert.Equal("completed", vm.SelectedJob?.Status);
        Assert.Equal("CPU 38.4 s", vm.SelectedJob?.VmCpuText);
        Assert.Equal("VM today 512.7 / 3600 s (14%)", vm.SelectedJob?.ChatBudgetText);
    }

    // ---------------------------------------------------------------- Continue (kept work)

    [Theory]
    [InlineData(21240, 0, "work kept 5.9h · 0 continues used")]
    [InlineData(3600, 1, "work kept 1h · 1 continue used")]
    [InlineData(5400, 2, "work kept 1.5h · 2 continues used")]
    public void ResumableItemShowsKeptLabel(long expiresIn, int continues, string label)
    {
        var item = new ActiveJobItemModel { JobId = "D-1", Status = "resumable", ResumeExpiresInS = expiresIn, Continues = continues };
        Assert.True(item.IsResumable);
        Assert.Equal(label, item.ResumeLabel);
    }

    [Fact]
    public void RunningItemHasNoKeptLabel()
    {
        var item = new ActiveJobItemModel { JobId = "D-1", Status = "running", Continues = 1, ResumeExpiresInS = 99 };
        Assert.False(item.IsResumable);
        Assert.Equal("", item.ResumeLabel);
    }

    [Fact]
    public async Task RefreshCountsKeptJobsApartFromActiveOnes()
    {
        var client = new Client();
        var running = Job("D-1");
        running.Continues = 1;
        var kept = Job("D-2", status: "resumable");
        kept.ResumeExpiresInS = 21240;
        client.Jobs.ActiveJobs.Add(running);
        client.Jobs.ActiveJobs.Add(kept);
        client.Jobs.Studio = new NoxStudioSettings
        {
            ReviewInlineSheets = 4, AutoContinueAttempts = 1, MaxContinuesPerJob = 3, ResumeTtlSeconds = 21600
        };
        await using var manager = Manager(client);
        var vm = new ActiveJobsTabViewModel(manager) { SelectedNode = Node };
        await vm.RefreshJobs();

        Assert.Equal("1 active jobs, 1 kept for continue", vm.JobsSummary);
        Assert.Equal(1, vm.Jobs.Single(j => j.JobId == "D-1").Continues);
        Assert.Equal("work kept 5.9h · 0 continues used", vm.Jobs.Single(j => j.JobId == "D-2").ResumeLabel);
        Assert.Equal("Studio: in the chat VM · copy to /data/documents: off · inline review sheets 4 · auto-continue 1× · max continues 3 · kept 6h",
            vm.StudioSummary);
    }

    [Fact]
    public async Task LiveEventsCountKeptJobs()
    {
        var client = new Client();
        await using var manager = Manager(client);
        var vm = new ActiveJobsTabViewModel(manager) { SelectedNode = Node };
        await vm.RefreshJobs();

        vm.OnJobEventReceived(Job("D-1"));
        var kept = Job("D-2", status: "resumable");
        kept.ResumeExpiresInS = 7200;
        vm.OnJobEventReceived(kept);
        Assert.Equal("1 running (2 tracked), 1 kept for continue", vm.JobsSummary);
        Assert.Equal("work kept 2h · 0 continues used", vm.Jobs.Single(j => j.JobId == "D-2").ResumeLabel);
    }

    [Fact]
    public async Task RefreshKeepsSelectionById()
    {
        var client = new Client();
        client.Jobs.ActiveJobs.Add(Job("D-1"));
        await using var manager = Manager(client);
        var vm = new ActiveJobsTabViewModel(manager) { SelectedNode = Node };
        await vm.RefreshJobs();
        vm.SelectedJob = vm.Jobs[0];
        await vm.RefreshJobs();
        Assert.NotNull(vm.SelectedJob);
        Assert.Same(vm.Jobs[0], vm.SelectedJob);
    }

    // ---------------------------------------------------------------- Budgets

    [Theory]
    [InlineData(0, 3600, "ok", 0.0)]
    [InlineData(2879, 3600, "ok", 2879 / 3600.0)]
    [InlineData(2880, 3600, "near", 0.8)]
    [InlineData(3600, 3600, "exceeded", 1.0)]
    [InlineData(5000, 3600, "exceeded", 1.0)]
    [InlineData(100, 0, "ok", 0.0)]
    public void BudgetStateAndFraction(double used, double budget, string state, double fraction)
    {
        var row = new SandboxVmRow { CpuSecondsToday = used, CpuBudgetSeconds = budget };
        Assert.Equal(state, row.BudgetState);
        Assert.Equal(fraction, row.CpuFraction, 6);
    }

    [Fact]
    public void SnapshotQuotaDisplay()
    {
        Assert.Equal("snapshots off", new SandboxVmRow { SnapshotBytes = 5 }.SnapshotQuotaDisplay);
        var row = new SandboxVmRow { SnapshotBytes = 150L << 20, SnapshotQuotaBytes = 2L << 30 };
        Assert.Equal("150 MB / 2 GB", row.SnapshotQuotaDisplay);
    }

    [Theory]
    [InlineData("2026-11-21T00:00:00+09:00", "2026-11-20T18:30:00+09:00", "resets in 5h 30m")]
    [InlineData("2026-11-21T00:00:00+09:00", "2026-11-20T14:30:00Z", "resets in 30m")] // offsets are honoured
    [InlineData("2026-11-21T00:00:00+09:00", "2026-11-20T23:59:30+09:00", "resets in 1m")]
    [InlineData("2026-11-21T00:00:00+09:00", "2026-11-21T00:00:00+09:00", "resets now")]
    [InlineData("", "2026-11-20T18:30:00+09:00", "")]
    [InlineData("garbage", "2026-11-20T18:30:00+09:00", "")]
    public void FormatResetsIn(string resetsAt, string now, string expected)
    {
        var row = new SandboxVmRow { CpuResetsAt = resetsAt };
        Assert.Equal(expected, row.FormatResetsIn(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void ProtoFieldsAreCopied()
    {
        var row = new SandboxVmRow(new NoxSandboxVmInfo
        {
            ChatId = 1, Kind = "chat", SnapshotQuotaBytes = 42, CpuResetsAt = "2026-11-21T00:00:00+09:00"
        });
        Assert.Equal(42, row.SnapshotQuotaBytes);
        Assert.Equal("2026-11-21T00:00:00+09:00", row.CpuResetsAt);
        Assert.Equal("", new SandboxVmRow(new NoxSandboxVmInfo { ChatId = 2 }).CpuResetsAt);
    }

    [Fact]
    public async Task BudgetRowsSortedAndSummarised()
    {
        var client = new Client();
        client.Vms.Vms.Add(new NoxSandboxVmInfo { ChatId = 1, Kind = "chat", State = "cold", CpuSecondsToday = 100, CpuBudgetSeconds = 3600 });
        client.Vms.Vms.Add(new NoxSandboxVmInfo { ChatId = 2, Kind = "chat", State = "warm", CpuSecondsToday = 3600, CpuBudgetSeconds = 3600 });
        client.Vms.Vms.Add(new NoxSandboxVmInfo { ChatId = 3, Kind = "chat", State = "hibernated", CpuSecondsToday = 3000, CpuBudgetSeconds = 3600 });
        client.Vms.Vms.Add(new NoxSandboxVmInfo { ChatId = 4, Kind = "chat", State = "cold", CpuSecondsToday = 100, CpuBudgetSeconds = 3600,
            DiskUsedBytes = 1L << 30, DiskQuotaBytes = 2L << 30 });
        client.Vms.Vms.Add(new NoxSandboxVmInfo { ChatId = 0, Kind = "temp", State = "busy" });
        await using var manager = Manager(client);
        var vm = new SandboxTabViewModel(manager);

        var changed = new System.Collections.Generic.List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.SelectedNode = Node;
        for (int i = 0; i < 200 && client.VmCalls == 0; i++) await Task.Delay(10);
        await vm.RefreshVmsAsync();

        Assert.Equal(new long[] { 2, 3, 4, 1 }, vm.BudgetRows.Select(r => r.ChatId));
        Assert.Equal(1, vm.ChatsOverBudget);
        Assert.Equal(1, vm.ChatsNearBudget);
        Assert.Equal("4 chats · 1 over budget · 1 near budget · daily CPU budget 3600s per chat", vm.BudgetSummary);
        Assert.Contains(nameof(SandboxTabViewModel.BudgetRows), changed);
        Assert.Contains(nameof(SandboxTabViewModel.BudgetSummary), changed);
        vm.Dispose();
    }

    [Fact]
    public async Task EmptyBudgetSummary()
    {
        await using var manager = Manager(new Client());
        var vm = new SandboxTabViewModel(manager);
        Assert.Empty(vm.BudgetRows);
        Assert.Equal("0 chats · 0 over budget · 0 near budget", vm.BudgetSummary);
        vm.Dispose();
    }
}
