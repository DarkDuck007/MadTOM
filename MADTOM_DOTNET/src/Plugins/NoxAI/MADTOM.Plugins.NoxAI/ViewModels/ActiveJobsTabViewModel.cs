using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;

namespace MADTOM.Plugins.NoxAI.ViewModels;

public sealed partial class ActiveJobItemModel : ObservableObject
{
    public string JobId { get; init; } = string.Empty;
    public string JobType { get; init; } = string.Empty;
    public string Status { get; init; } = "running";
    public double Progress { get; init; } = 0.0;
    public string Details { get; init; } = string.Empty;
    public string ElapsedFormatted { get; init; } = "0s";
    public long ChatId { get; init; }
    public int Continues { get; init; }
    public long ResumeExpiresInS { get; init; }
    public double VmCpuSeconds { get; init; }
    public double ChatCpuUsedSeconds { get; init; }
    public long ChatCpuLimitSeconds { get; init; }

    public bool IsResumable => Status == "resumable";

    public string ResumeLabel => IsResumable
        ? string.Create(
            CultureInfo.InvariantCulture,
            $"work kept {ResumeExpiresInS / 3600.0:0.#}h · {Continues} {(Continues == 1 ? "continue" : "continues")} used")
        : string.Empty;

    public bool HasVmCpu => VmCpuSeconds > 0;

    public bool HasChatBudget => ChatCpuLimitSeconds > 0;

    public bool HasCpuInfo => HasVmCpu || HasChatBudget;

    public string VmCpuText => HasVmCpu
        ? string.Create(CultureInfo.InvariantCulture, $"CPU {VmCpuSeconds:0.0} s")
        : string.Empty;

    public double ChatBudgetPercent => HasChatBudget
        ? Math.Clamp((ChatCpuUsedSeconds / ChatCpuLimitSeconds) * 100.0, 0.0, 100.0)
        : 0.0;

    public bool IsChatBudgetLow => HasChatBudget && ChatBudgetPercent >= 80.0;

    public string ChatBudgetText => HasChatBudget
        ? string.Create(
            CultureInfo.InvariantCulture,
            $"VM today {ChatCpuUsedSeconds:0.0} / {ChatCpuLimitSeconds} s ({(int)Math.Round(ChatBudgetPercent, MidpointRounding.AwayFromZero)}%)")
        : string.Empty;

    /// <summary>Friendly label for known job types; unknown types fall back to the raw identifier.</summary>
    public string JobTypeLabel => JobType switch
    {
        "agent" => "🤖 Agent mode",
        "studio" => "🎬 Studio",
        "sticker_pack_analysis" => "📦 Sticker pack analysis",
        "sticker_map" => "🗺 Sticker map",
        "sticker_reduce" => "🧩 Sticker reduce",
        "audio_stt" => "🎙 Speech to text",
        "sound_classifier" => "🔊 Sound classifier",
        "song_recognize" => "🎵 Song recognition",
        "embedding" => "🧠 Embedding",
        _ => string.IsNullOrWhiteSpace(JobType) ? "job" : JobType
    };

    public string StatusLine => ChatId != 0 ? $"{Status} · chat {ChatId}" : Status;

    public static bool IsTerminalStatus(string status) =>
        status is "completed" or "failed" or "cancelled" or "interrupted" or "expired";
}

public sealed partial class ActiveJobsTabViewModel : ObservableObject
{
    private readonly NoxNodeManager _nodeManager;

    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private string _jobsSummary = "0 active jobs";
    [ObservableProperty] private string _studioSummary = string.Empty;
    [ObservableProperty] private ActiveJobItemModel? _selectedJob;

    public ObservableCollection<ActiveJobItemModel> Jobs { get; } = new();

    public ActiveJobsTabViewModel(NoxNodeManager nodeManager)
    {
        _nodeManager = nodeManager;
        SelectedNode = _nodeManager.Nodes.FirstOrDefault();
    }

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        if (value != null)
        {
            _ = RefreshJobs();
        }
        else
        {
            Jobs.Clear();
            SelectedJob = null;
            JobsSummary = "0 active jobs";
            StudioSummary = string.Empty;
        }
    }

    public void OnJobEventReceived(NoxJobProgressEvent job)
    {
        var existing = Jobs.FirstOrDefault(j => j.JobId == job.JobId);
        bool wasSelected = existing != null && SelectedJob == existing;
        if (existing != null)
        {
            Jobs.Remove(existing);
        }

        if (!ActiveJobItemModel.IsTerminalStatus(job.Status) || Jobs.Count < 50)
        {
            bool hasLiveCpu = job.VmCpuS != 0 || job.ChatCpuUsedS != 0 || job.ChatCpuLimitS != 0;
            var item = new ActiveJobItemModel
            {
                JobId = job.JobId,
                JobType = job.JobType,
                Status = job.Status,
                Progress = job.Progress,
                Details = job.Details,
                ElapsedFormatted = $"{job.ElapsedMs / 1000}s",
                ChatId = job.ChatId,
                Continues = job.Continues,
                ResumeExpiresInS = job.ResumeExpiresInS,
                VmCpuSeconds = hasLiveCpu ? job.VmCpuS : (existing?.VmCpuSeconds ?? 0),
                ChatCpuUsedSeconds = hasLiveCpu ? job.ChatCpuUsedS : (existing?.ChatCpuUsedSeconds ?? 0),
                ChatCpuLimitSeconds = hasLiveCpu ? job.ChatCpuLimitS : (existing?.ChatCpuLimitSeconds ?? 0)
            };
            Jobs.Insert(0, item);
            if (wasSelected)
            {
                SelectedJob = item;
            }
        }
        else if (wasSelected)
        {
            SelectedJob = null;
        }

        int running = Jobs.Count(j => j.Status == "running");
        int queued = Jobs.Count(j => j.Status == "queued");
        int resumable = Jobs.Count(j => j.IsResumable);
        string summary = queued > 0
            ? $"{running} running, {queued} queued ({Jobs.Count} tracked)"
            : $"{running} running ({Jobs.Count} tracked)";
        if (resumable > 0)
        {
            summary += $", {resumable} kept for continue";
        }
        JobsSummary = summary;
    }

    [RelayCommand]
    public async Task RefreshJobs()
    {
        if (SelectedNode == null) return;
        try
        {
            var client = _nodeManager.GetClient(SelectedNode);
            var res = await client.GetActiveJobsAsync(new NoxActiveJobsRequest
            {
                NodeId = SelectedNode.Id
            });

            string? prevSelectedId = SelectedJob?.JobId;
            Jobs.Clear();
            foreach (var j in res.ActiveJobs)
            {
                Jobs.Add(new ActiveJobItemModel
                {
                    JobId = j.JobId,
                    JobType = j.JobType,
                    Status = j.Status,
                    Progress = j.Progress,
                    Details = j.Details,
                    ElapsedFormatted = $"{j.ElapsedMs / 1000}s",
                    ChatId = j.ChatId,
                    Continues = j.Continues,
                    ResumeExpiresInS = j.ResumeExpiresInS,
                    VmCpuSeconds = j.VmCpuS,
                    ChatCpuUsedSeconds = j.ChatCpuUsedS,
                    ChatCpuLimitSeconds = j.ChatCpuLimitS
                });
            }
            if (!string.IsNullOrEmpty(prevSelectedId))
            {
                SelectedJob = Jobs.FirstOrDefault(j => j.JobId == prevSelectedId);
            }

            int resumable = Jobs.Count(j => j.IsResumable);
            int active = Jobs.Count - resumable;
            JobsSummary = resumable > 0
                ? $"{active} active jobs, {resumable} kept for continue"
                : $"{active} active jobs";
            StudioSummary = FormatStudioSummary(res.Studio);
        }
        catch (Exception ex)
        {
            JobsSummary = $"Error: {ex.Message}";
        }
    }

    private static string FormatMb(long bytes) =>
        $"{(bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture)} MB";

    private static string FormatStudioSummary(NoxStudioSettings? studio)
    {
        if (studio == null) return string.Empty;
        string summary = $"Studio: in the chat VM · copy to /data/documents: {(studio.CopyToSandbox ? "on" : "off")}";
        if (studio.Sandbox != null)
        {
            var sb = studio.Sandbox;
            summary += string.Create(
                CultureInfo.InvariantCulture,
                $" · keep {sb.KeepJobs} jobs · sync ≤ {FormatMb(sb.SyncMaxFileBytes)} · lock wait {sb.LockWaitS}s · exec margin {sb.ExecMarginS}s");
        }
        if (studio.ResumeTtlSeconds > 0) // older backends don't report continue settings
        {
            summary += string.Create(
                CultureInfo.InvariantCulture,
                $" · inline review sheets {studio.ReviewInlineSheets} · auto-continue {studio.AutoContinueAttempts}× · max continues {studio.MaxContinuesPerJob} · kept {studio.ResumeTtlSeconds / 3600.0:0.#}h");
        }
        return summary;
    }
}
