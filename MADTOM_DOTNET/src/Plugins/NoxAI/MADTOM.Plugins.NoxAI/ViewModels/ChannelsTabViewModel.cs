using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;

namespace MADTOM.Plugins.NoxAI.ViewModels;

public sealed class ChannelRow
{
    public long ChannelId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public long LinkedGroupId { get; init; }
    public long AddedBy { get; init; }
    public string BotStatus { get; init; } = string.Empty;
    public IReadOnlyList<string> BotRights { get; init; } = Array.Empty<string>();
    public bool ChatWhenCalled { get; init; }
    public bool CommandPosts { get; init; }
    public bool Sandbox { get; init; }
    public bool Studios { get; init; }
    public string Brief { get; init; } = string.Empty;
    public string BriefBy { get; init; } = string.Empty;
    public uint PostsToday { get; init; }
    public uint MaxPostsPerDay { get; init; }
    public uint OpenDrafts { get; init; }
    public string LastActionAt { get; init; } = string.Empty;
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;
    public string UpdatedBy { get; init; } = string.Empty;

    public string ChannelDisplay =>
        (string.IsNullOrWhiteSpace(Title)
            ? ChannelId.ToString(CultureInfo.InvariantCulture)
            : Title)
        + (!string.IsNullOrWhiteSpace(Username) ? $" @{Username}" : string.Empty);

    public string RightsDisplay
    {
        get
        {
            string Mark(string right) => BotRights.Contains(right, StringComparer.Ordinal) ? "✔" : "✖";
            return $"post {Mark("can_post_messages")} edit {Mark("can_edit_messages")} delete {Mark("can_delete_messages")}";
        }
    }

    public bool CanPost =>
        (string.Equals(BotStatus, "administrator", StringComparison.Ordinal) ||
         string.Equals(BotStatus, "creator", StringComparison.Ordinal)) &&
        BotRights.Contains("can_post_messages", StringComparer.Ordinal);

    public string StateDisplay => CanPost ? "admin" : $"⚠ {BotStatus}, can't post";

    public string SettingsDisplay =>
        $"called: {(ChatWhenCalled ? "on" : "off")} · /nox: {(CommandPosts ? "on" : "off")}";

    public string PostsDisplay => $"{PostsToday}/{MaxPostsPerDay} posts today";

    public bool HasBrief => !string.IsNullOrWhiteSpace(Brief);

    public string LinkedGroupDisplay =>
        LinkedGroupId != 0
            ? $"discussion group {LinkedGroupId.ToString(CultureInfo.InvariantCulture)}"
            : "no discussion group";

    public string ChatWhenCalledButtonText =>
        $"Answer when called: {(ChatWhenCalled ? "on" : "off")}";

    public string CommandPostsButtonText =>
        $"/nox posts: {(CommandPosts ? "on" : "off")}";

    public string SandboxButtonText =>
        $"Sandbox: {(Sandbox ? "on" : "off")}";

    public string StudiosButtonText =>
        $"Studios: {(Studios ? "on" : "off")}";

    public string UpdatedAtDisplay => ChannelsTabViewModel.LocalTime(UpdatedAt);

    public static ChannelRow FromProto(NoxChannel? p)
    {
        if (p == null) return new ChannelRow();

        return new ChannelRow
        {
            ChannelId = p.ChannelId,
            Title = p.Title ?? string.Empty,
            Username = p.Username ?? string.Empty,
            LinkedGroupId = p.LinkedGroupId,
            AddedBy = p.AddedBy,
            BotStatus = p.BotStatus ?? string.Empty,
            BotRights = p.BotRights.Where(r => r != null).ToList(),
            ChatWhenCalled = p.ChatWhenCalled,
            CommandPosts = p.CommandPosts,
            Sandbox = p.Sandbox,
            Studios = p.Studios,
            Brief = p.Brief ?? string.Empty,
            BriefBy = p.BriefBy ?? string.Empty,
            PostsToday = p.PostsToday,
            MaxPostsPerDay = p.MaxPostsPerDay,
            OpenDrafts = p.OpenDrafts,
            LastActionAt = p.LastActionAt ?? string.Empty,
            CreatedAt = p.CreatedAt ?? string.Empty,
            UpdatedAt = p.UpdatedAt ?? string.Empty,
            UpdatedBy = p.UpdatedBy ?? string.Empty
        };
    }
}

public sealed class ChannelPostRow
{
    public long MessageId { get; init; }
    public string By { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string At { get; init; } = string.Empty;

    public bool IsNox => string.Equals(By, "nox", StringComparison.Ordinal);

    public string Header => $"#{MessageId} · {(IsNox ? "Nox" : By)} · {ChannelsTabViewModel.LocalTime(At)}";

    public static ChannelPostRow FromProto(NoxChannelPost? p)
    {
        if (p == null) return new ChannelPostRow();

        return new ChannelPostRow
        {
            MessageId = p.MessageId,
            By = p.By ?? string.Empty,
            Text = p.Text ?? string.Empty,
            At = p.At ?? string.Empty
        };
    }
}

public sealed class ChannelDraftRow
{
    public long Id { get; init; }
    public long ChannelId { get; init; }
    public string Kind { get; init; } = string.Empty;
    public long TargetMessageId { get; init; }
    public string Text { get; init; } = string.Empty;
    public long ManagerId { get; init; }
    public long DmChatId { get; init; }
    public long PreviewMessageId { get; init; }
    public string Status { get; init; } = string.Empty;
    public long ResultMessageId { get; init; }
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;
    public string FilesJson { get; init; } = string.Empty;
    public string FilesSummary { get; init; } = string.Empty;
    public bool HasFiles => !string.IsNullOrEmpty(FilesSummary);

    public string Header =>
        $"#{Id} {Kind}"
        + (TargetMessageId > 0 ? $" of post #{TargetMessageId}" : string.Empty)
        + $" · manager {ManagerId} · {ChannelsTabViewModel.LocalTime(CreatedAt)}";

    public static ChannelDraftRow FromProto(NoxChannelDraft? p)
    {
        if (p == null) return new ChannelDraftRow();

        string filesJson = p.Files ?? string.Empty;
        return new ChannelDraftRow
        {
            Id = p.Id,
            ChannelId = p.ChannelId,
            Kind = p.Kind ?? string.Empty,
            TargetMessageId = p.TargetMessageId,
            Text = p.Text ?? string.Empty,
            ManagerId = p.ManagerId,
            DmChatId = p.DmChatId,
            PreviewMessageId = p.PreviewMessageId,
            Status = p.Status ?? string.Empty,
            ResultMessageId = p.ResultMessageId,
            CreatedAt = p.CreatedAt ?? string.Empty,
            UpdatedAt = p.UpdatedAt ?? string.Empty,
            FilesJson = filesJson,
            FilesSummary = FormatFilesSummary(filesJson)
        };
    }

    internal static string FormatFilesSummary(string? filesJson)
    {
        if (string.IsNullOrWhiteSpace(filesJson)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(filesJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return string.Empty;

            var labels = new List<string>();
            int count = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                count++;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string handle = item.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.String
                    ? (h.GetString() ?? string.Empty).Trim() : string.Empty;
                string filename = item.TryGetProperty("filename", out var f) && f.ValueKind == JsonValueKind.String
                    ? (f.GetString() ?? string.Empty).Trim() : string.Empty;
                string kind = item.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String
                    ? (k.GetString() ?? string.Empty).Trim() : string.Empty;

                string label = !string.IsNullOrEmpty(handle) ? handle
                    : !string.IsNullOrEmpty(filename) ? filename
                    : kind;
                if (!string.IsNullOrEmpty(label))
                {
                    labels.Add(!string.IsNullOrEmpty(kind) && !string.Equals(label, kind, StringComparison.OrdinalIgnoreCase)
                        ? $"{label} ({kind})"
                        : label);
                }
            }

            if (count == 0) return string.Empty;
            string prefix = $"📎 {count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? "file" : "files")}";
            return labels.Count > 0 ? $"{prefix}: {string.Join(", ", labels)}" : prefix;
        }
        catch
        {
            return string.Empty;
        }
    }
}

public sealed class ChannelLogRow
{
    public long Id { get; init; }
    public long ChannelId { get; init; }
    public string At { get; init; } = string.Empty;
    public string Actor { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public long MessageId { get; init; }
    public string Detail { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;

    public string Summary =>
        Action
        + (MessageId > 0 ? $" · post #{MessageId}" : string.Empty)
        + $" by {Actor}";

    public string StatusIcon => Status switch
    {
        "done" => "✅",
        "drafted" => "📝",
        "discarded" => "✖",
        "failed" => "⚠",
        "capped" => "⛔",
        "off" => "⏸",
        "silent" => "🤐",
        _ => "•"
    };

    public string AtDisplay => ChannelsTabViewModel.LocalTime(At);

    public string Extra
    {
        get
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(Error))
                parts.Add("error: " + Error);
            if (!string.IsNullOrWhiteSpace(Detail))
                parts.Add(Detail);
            return string.Join(" · ", parts);
        }
    }

    public static ChannelLogRow FromProto(NoxChannelLogEntry? p)
    {
        if (p == null) return new ChannelLogRow();

        return new ChannelLogRow
        {
            Id = p.Id,
            ChannelId = p.ChannelId,
            At = p.At ?? string.Empty,
            Actor = p.Actor ?? string.Empty,
            Action = p.Action ?? string.Empty,
            Status = p.Status ?? string.Empty,
            MessageId = p.MessageId,
            Detail = p.Detail ?? string.Empty,
            Error = p.Error ?? string.Empty
        };
    }
}

public sealed class ChannelSpaceQuotaRow
{
    public string Kind { get; init; } = string.Empty;
    public string Window { get; init; } = string.Empty;
    public int Left { get; init; }

    public string Display => $"{Kind} · {Window} · {Left}";

    public static ChannelSpaceQuotaRow FromProto(NoxChannelSpaceQuota? p)
    {
        if (p == null) return new ChannelSpaceQuotaRow();

        return new ChannelSpaceQuotaRow
        {
            Kind = p.Kind ?? string.Empty,
            Window = p.Window ?? string.Empty,
            Left = p.Left
        };
    }
}

public sealed class ChannelSpaceJobRow
{
    public string Kind { get; init; } = string.Empty;
    public string JobId { get; init; } = string.Empty;
    public long RequesterUserId { get; init; }
    public string Status { get; init; } = string.Empty;
    public string CreatedAt { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;
    public long FromDm { get; init; }

    public string CreatedAtDisplay => ChannelsTabViewModel.LocalTime(CreatedAt);

    public string OriginDisplay =>
        FromDm != 0
            ? $"from DM {FromDm.ToString(CultureInfo.InvariantCulture)}"
            : "in channel";

    public string Header =>
        string.Join(" ", new[] { Kind, JobId, Status, CreatedAtDisplay }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    public string Detail
    {
        get
        {
            var parts = new List<string>(3)
            {
                OriginDisplay,
                $"requester {RequesterUserId.ToString(CultureInfo.InvariantCulture)}"
            };
            if (!string.IsNullOrWhiteSpace(Error))
                parts.Add("error: " + Error);
            return string.Join(" · ", parts);
        }
    }

    public static ChannelSpaceJobRow FromProto(NoxChannelSpaceJob? p)
    {
        if (p == null) return new ChannelSpaceJobRow();

        return new ChannelSpaceJobRow
        {
            Kind = p.Kind ?? string.Empty,
            JobId = p.JobId ?? string.Empty,
            RequesterUserId = p.RequesterUserId,
            Status = p.Status ?? string.Empty,
            CreatedAt = p.CreatedAt ?? string.Empty,
            Error = p.Error ?? string.Empty,
            FromDm = p.FromDm
        };
    }
}

public sealed partial class ChannelsTabViewModel : ObservableObject, IDisposable
{
    private const uint DefaultRecentPosts = 20;
    private const uint DefaultLogPageLimit = 50;
    private const uint DefaultSpaceLimit = 20;
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly NoxNodeManager _nodeManager;
    private int _refreshGeneration;
    private int _detailGeneration;
    private long _logNextBeforeId;
    private bool _suppressSelectedChannelReload;
    private CancellationTokenSource? _pollCts;
    private bool _disposed;

    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public Func<string, bool>? ConfirmAction { get; set; }

    public ObservableCollection<ChannelRow> Channels { get; } = new();
    [ObservableProperty] private ChannelRow? _selectedChannel;

    public ObservableCollection<ChannelPostRow> Posts { get; } = new();
    public ObservableCollection<ChannelDraftRow> Drafts { get; } = new();

    public ObservableCollection<ChannelLogRow> LogEntries { get; } = new();
    [ObservableProperty] private bool _logHasMore;
    [ObservableProperty] private uint _logTotal;

    [ObservableProperty] private string _spaceSwitchesText = string.Empty;
    [ObservableProperty] private string _spaceWorkspaceText = string.Empty;
    [ObservableProperty] private string _spaceSandboxText = string.Empty;
    [ObservableProperty] private string _spaceSandboxError = string.Empty;
    [ObservableProperty] private string _spaceStatusMessage = string.Empty;

    public ObservableCollection<ChannelSpaceQuotaRow> SpaceQuotas { get; } = new();
    public ObservableCollection<ChannelSpaceJobRow> SpaceJobs { get; } = new();
    public ObservableCollection<ChannelLogRow> SpaceActions { get; } = new();

    [ObservableProperty] private string _briefDraft = string.Empty;

    public string TabHeader =>
        Channels.Count > 0 ? $"📣 Channels ({Channels.Count})" : "📣 Channels";

    public string SummaryDisplay
    {
        get
        {
            long postsToday = Channels.Sum(c => (long)c.PostsToday);
            long openDrafts = Channels.Sum(c => (long)c.OpenDrafts);
            return $"{Channels.Count} channels · {postsToday} Nox posts today · {openDrafts} open drafts";
        }
    }

    public ChannelsTabViewModel(NoxNodeManager nodeManager)
    {
        _nodeManager = nodeManager;
        Channels.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TabHeader));
            OnPropertyChanged(nameof(SummaryDisplay));
        };
    }

    public static string LocalTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return string.Empty;
        return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
            ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : iso;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb.ToString("0.0", CultureInfo.InvariantCulture)} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb.ToString("0.0", CultureInfo.InvariantCulture)} MB";
        double gb = mb / 1024.0;
        return $"{gb.ToString("0.0", CultureInfo.InvariantCulture)} GB";
    }

    public static string FormatWorkspace(NoxChannelSpaceWorkspace? ws)
    {
        if (ws == null) return "0 B (no limit) · 0 images · 0 documents · 0 files";
        string limit = ws.LimitBytes > 0 ? $"of {FormatBytes(ws.LimitBytes)}" : "(no limit)";
        return $"{FormatBytes(ws.Bytes)} {limit} · {ws.Images} images · {ws.Documents} documents · {ws.Files} files";
    }

    public static string FormatSandbox(NoxChannelSpaceSandbox? sb)
    {
        if (sb == null || !sb.Allowed) return "off";

        var parts = new List<string>(4)
        {
            string.IsNullOrWhiteSpace(sb.State) ? "unknown" : sb.State
        };

        string disk = sb.DiskQuotaBytes > 0
            ? $"disk {FormatBytes(sb.DiskUsedBytes)} / {FormatBytes(sb.DiskQuotaBytes)}"
            : $"disk {FormatBytes(sb.DiskUsedBytes)}";
        parts.Add(disk);

        string cpuUsed = sb.CpuSecondsToday.ToString("0.#", CultureInfo.InvariantCulture);
        string cpu = sb.CpuBudgetSeconds > 0
            ? $"CPU {cpuUsed}s / {sb.CpuBudgetSeconds.ToString(CultureInfo.InvariantCulture)}s"
            : $"CPU {cpuUsed}s";
        parts.Add(cpu);

        if (!string.IsNullOrWhiteSpace(sb.LastUsed))
        {
            parts.Add($"last used {LocalTime(sb.LastUsed)}");
        }

        return string.Join(" · ", parts);
    }

    private void ClearSpaceUi()
    {
        SpaceSwitchesText = string.Empty;
        SpaceWorkspaceText = string.Empty;
        SpaceSandboxText = string.Empty;
        SpaceSandboxError = string.Empty;
        SpaceStatusMessage = string.Empty;
        SpaceQuotas.Clear();
        SpaceJobs.Clear();
        SpaceActions.Clear();
    }

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        Interlocked.Increment(ref _refreshGeneration);
        Interlocked.Increment(ref _detailGeneration);
        _logNextBeforeId = 0;

        _ = DispatchUiAsync(() =>
        {
            _suppressSelectedChannelReload = true;
            try
            {
                Channels.Clear();
                SelectedChannel = null;
                Posts.Clear();
                Drafts.Clear();
                LogEntries.Clear();
                LogHasMore = false;
                LogTotal = 0;
                ClearSpaceUi();
                BriefDraft = string.Empty;
                StatusMessage = string.Empty;
            }
            finally
            {
                _suppressSelectedChannelReload = false;
            }
        });

        if (value != null)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnIsActiveChanged(bool value)
    {
        if (value && !_disposed)
        {
            StartPolling();
        }
        else
        {
            StopPolling();
        }
    }

    partial void OnSelectedChannelChanged(ChannelRow? value)
    {
        if (_suppressSelectedChannelReload) return;

        if (value == null)
        {
            Interlocked.Increment(ref _detailGeneration);
            _logNextBeforeId = 0;
            _ = DispatchUiAsync(() =>
            {
                Posts.Clear();
                Drafts.Clear();
                LogEntries.Clear();
                LogHasMore = false;
                LogTotal = 0;
                ClearSpaceUi();
                BriefDraft = string.Empty;
            });
            return;
        }

        var node = SelectedNode;
        if (node == null) return;

        _ = LoadChannelDetailAndLogAsync(node, value, _refreshGeneration);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var node = SelectedNode;
        if (node == null) return;

        int generation = Interlocked.Increment(ref _refreshGeneration);

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ListChannelsAsync(new NoxListChannelsRequest
            {
                NodeId = node.Id
            }).ResponseAsync;

            if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => StatusMessage = res.Error);
                return;
            }

            var mapped = res.Channels.Select(ChannelRow.FromProto).ToList();
            ChannelRow? selectedChannel = null;

            await DispatchUiAsync(() =>
            {
                if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

                long? prevSelectedId = SelectedChannel?.ChannelId;
                _suppressSelectedChannelReload = true;
                try
                {
                    Channels.Clear();
                    foreach (var row in mapped)
                    {
                        Channels.Add(row);
                    }

                    SelectedChannel = prevSelectedId.HasValue
                        ? Channels.FirstOrDefault(c => c.ChannelId == prevSelectedId.Value)
                        : null;
                    selectedChannel = SelectedChannel;

                    if (selectedChannel == null)
                    {
                        Posts.Clear();
                        Drafts.Clear();
                        LogEntries.Clear();
                        _logNextBeforeId = 0;
                        LogHasMore = false;
                        LogTotal = 0;
                        ClearSpaceUi();
                        BriefDraft = string.Empty;
                    }

                    StatusMessage = Channels.Count == 0 ? "No bound channels." : string.Empty;
                }
                finally
                {
                    _suppressSelectedChannelReload = false;
                }
            });

            if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

            if (selectedChannel != null)
            {
                await LoadChannelDetailAndLogAsync(node, selectedChannel, generation);
            }
            else
            {
                Interlocked.Increment(ref _detailGeneration);
            }
        }
        catch (RpcException ex)
        {
            if (generation == _refreshGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() => StatusMessage = FormatRpcError(ex));
            }
        }
        catch (Exception ex)
        {
            if (generation == _refreshGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() => StatusMessage = ex.Message);
            }
        }
    }

    private async Task LoadChannelDetailAndLogAsync(NoxNodeModel node, ChannelRow channel, int refreshGeneration)
    {
        int detailGen = Interlocked.Increment(ref _detailGeneration);

        try
        {
            var client = _nodeManager.GetClient(node);

            var detailRes = await client.GetChannelAsync(new NoxGetChannelRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Recent = DefaultRecentPosts
            }).ResponseAsync;

            if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                return;

            if (!string.IsNullOrWhiteSpace(detailRes.Error))
            {
                await DispatchUiAsync(() => StatusMessage = detailRes.Error);
                return;
            }

            var posts = detailRes.RecentPosts.Select(ChannelPostRow.FromProto).ToList();
            var drafts = detailRes.Drafts.Select(ChannelDraftRow.FromProto).ToList();
            string brief = !string.IsNullOrEmpty(detailRes.Channel?.Brief)
                ? detailRes.Channel.Brief
                : (channel.Brief ?? string.Empty);

            await DispatchUiAsync(() =>
            {
                if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                    return;

                Posts.Clear();
                foreach (var post in posts) Posts.Add(post);

                Drafts.Clear();
                foreach (var draft in drafts) Drafts.Add(draft);

                BriefDraft = brief;
            });

            var logRes = await client.ListChannelLogAsync(new NoxListChannelLogRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                BeforeId = 0,
                Limit = DefaultLogPageLimit
            }).ResponseAsync;

            if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                return;

            if (!string.IsNullOrWhiteSpace(logRes.Error))
            {
                await DispatchUiAsync(() => StatusMessage = logRes.Error);
                return;
            }

            var mappedLog = logRes.Entries.Select(ChannelLogRow.FromProto).ToList();

            await DispatchUiAsync(() =>
            {
                if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                    return;

                LogEntries.Clear();
                foreach (var entry in mappedLog)
                {
                    LogEntries.Add(entry);
                }

                _logNextBeforeId = logRes.NextBeforeId;
                LogHasMore = logRes.NextBeforeId != 0;
                LogTotal = logRes.Total;
            });

            await LoadChannelSpaceCoreAsync(client, node, channel, refreshGeneration, detailGen, clearStatusOnSuccess: false);
        }
        catch (RpcException ex)
        {
            if (detailGen == _detailGeneration && refreshGeneration == _refreshGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() => StatusMessage = FormatRpcError(ex));
            }
        }
        catch (Exception ex)
        {
            if (detailGen == _detailGeneration && refreshGeneration == _refreshGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() => StatusMessage = ex.Message);
            }
        }
    }

    private async Task LoadChannelSpaceCoreAsync(
        NoxChatControlService.NoxChatControlServiceClient client,
        NoxNodeModel node,
        ChannelRow channel,
        int refreshGeneration,
        int detailGen,
        bool clearStatusOnSuccess)
    {
        var spaceRes = await client.GetChannelSpaceAsync(new NoxGetChannelSpaceRequest
        {
            NodeId = node.Id,
            ChannelId = channel.ChannelId,
            Limit = DefaultSpaceLimit
        }).ResponseAsync;

        if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
            return;

        if (!string.IsNullOrWhiteSpace(spaceRes.Error))
        {
            await DispatchUiAsync(() =>
            {
                if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                    return;

                ClearSpaceUi();
                SpaceStatusMessage = spaceRes.Error;
                StatusMessage = spaceRes.Error;
            });
            return;
        }

        string switchesText = $"Sandbox: {(spaceRes.SandboxOn ? "on" : "off")} · Studios: {(spaceRes.StudiosOn ? "on" : "off")}";
        string workspaceText = FormatWorkspace(spaceRes.Workspace);
        string sandboxText = FormatSandbox(spaceRes.Sandbox);
        string sandboxError = spaceRes.Sandbox?.Error ?? string.Empty;
        var quotas = spaceRes.QuotaLeft.Select(ChannelSpaceQuotaRow.FromProto).ToList();
        var jobs = spaceRes.Jobs.Select(ChannelSpaceJobRow.FromProto).ToList();
        var actions = spaceRes.Actions.Select(ChannelLogRow.FromProto).ToList();

        await DispatchUiAsync(() =>
        {
            if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                return;

            SpaceSwitchesText = switchesText;
            SpaceWorkspaceText = workspaceText;
            SpaceSandboxText = sandboxText;
            SpaceSandboxError = sandboxError;
            SpaceStatusMessage = string.Empty;
            if (clearStatusOnSuccess)
            {
                StatusMessage = string.Empty;
            }

            SpaceQuotas.Clear();
            foreach (var q in quotas) SpaceQuotas.Add(q);

            SpaceJobs.Clear();
            foreach (var j in jobs) SpaceJobs.Add(j);

            SpaceActions.Clear();
            foreach (var a in actions) SpaceActions.Add(a);
        });
    }

    [RelayCommand]
    public async Task RefreshSpaceAsync()
    {
        var node = SelectedNode;
        var channel = SelectedChannel;
        if (node == null || channel == null) return;

        int refreshGen = _refreshGeneration;
        int detailGen = _detailGeneration;

        try
        {
            var client = _nodeManager.GetClient(node);
            await LoadChannelSpaceCoreAsync(client, node, channel, refreshGen, detailGen, clearStatusOnSuccess: true);
        }
        catch (RpcException ex)
        {
            if (refreshGen == _refreshGeneration && detailGen == _detailGeneration && ReferenceEquals(node, SelectedNode))
            {
                string err = FormatRpcError(ex);
                await DispatchUiAsync(() =>
                {
                    ClearSpaceUi();
                    SpaceStatusMessage = err;
                    StatusMessage = err;
                });
            }
        }
        catch (Exception ex)
        {
            if (refreshGen == _refreshGeneration && detailGen == _detailGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() =>
                {
                    ClearSpaceUi();
                    SpaceStatusMessage = ex.Message;
                    StatusMessage = ex.Message;
                });
            }
        }
    }

    [RelayCommand]
    public async Task LoadMoreLogAsync()
    {
        var node = SelectedNode;
        var channel = SelectedChannel;
        long beforeId = _logNextBeforeId;
        if (node == null || channel == null || beforeId == 0) return;

        int refreshGen = _refreshGeneration;
        int detailGen = _detailGeneration;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ListChannelLogAsync(new NoxListChannelLogRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                BeforeId = beforeId,
                Limit = DefaultLogPageLimit
            }).ResponseAsync;

            if (refreshGen != _refreshGeneration || detailGen != _detailGeneration || !ReferenceEquals(node, SelectedNode))
                return;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => StatusMessage = res.Error);
                return;
            }

            var mapped = res.Entries.Select(ChannelLogRow.FromProto).ToList();

            await DispatchUiAsync(() =>
            {
                if (refreshGen != _refreshGeneration || detailGen != _detailGeneration || !ReferenceEquals(node, SelectedNode))
                    return;

                foreach (var entry in mapped)
                {
                    if (!LogEntries.Any(e => e.Id == entry.Id))
                    {
                        LogEntries.Add(entry);
                    }
                }

                _logNextBeforeId = res.NextBeforeId;
                LogHasMore = res.NextBeforeId != 0;
                LogTotal = res.Total;
            });
        }
        catch (RpcException ex)
        {
            if (refreshGen == _refreshGeneration && detailGen == _detailGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() => StatusMessage = FormatRpcError(ex));
            }
        }
        catch (Exception ex)
        {
            if (refreshGen == _refreshGeneration && detailGen == _detailGeneration && ReferenceEquals(node, SelectedNode))
            {
                await DispatchUiAsync(() => StatusMessage = ex.Message);
            }
        }
    }

    [RelayCommand]
    public async Task ToggleChatWhenCalledAsync()
    {
        var channel = SelectedChannel;
        if (channel == null) return;

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxChannelAdminActionRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Action = "chat_when_called",
                Enabled = !channel.ChatWhenCalled
            },
            "Failed to update answer-when-called setting.");
    }

    [RelayCommand]
    public async Task ToggleCommandPostsAsync()
    {
        var channel = SelectedChannel;
        if (channel == null) return;

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxChannelAdminActionRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Action = "command_posts",
                Enabled = !channel.CommandPosts
            },
            "Failed to update /nox posts setting.");
    }

    [RelayCommand]
    public async Task ToggleSandboxAsync()
    {
        var channel = SelectedChannel;
        if (channel == null) return;

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxChannelAdminActionRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Action = "sandbox",
                Enabled = !channel.Sandbox
            },
            "Failed to update sandbox setting.");
    }

    [RelayCommand]
    public async Task ToggleStudiosAsync()
    {
        var channel = SelectedChannel;
        if (channel == null) return;

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxChannelAdminActionRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Action = "studios",
                Enabled = !channel.Studios
            },
            "Failed to update studios setting.");
    }

    [RelayCommand]
    public async Task SaveBriefAsync()
    {
        var channel = SelectedChannel;
        if (channel == null) return;

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxChannelAdminActionRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Action = "set_brief",
                Text = BriefDraft ?? string.Empty
            },
            "Failed to save brief.");
    }

    [RelayCommand]
    public async Task DiscardDraftAsync(ChannelDraftRow? d)
    {
        var channel = SelectedChannel;
        if (channel == null || d == null) return;

        string prompt = $"Discard draft #{d.Id}?";
        if (ConfirmAction != null && !ConfirmAction(prompt))
        {
            return;
        }

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxChannelAdminActionRequest
            {
                NodeId = node.Id,
                ChannelId = channel.ChannelId,
                Action = "discard_draft",
                DraftId = d.Id
            },
            "Failed to discard draft.");
    }

    private async Task RunAdminActionAsync(
        NoxNodeModel node,
        NoxChannelAdminActionRequest request,
        string defaultError)
    {
        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ChannelAdminActionAsync(request).ResponseAsync;

            if (!res.Ok)
            {
                string msg = !string.IsNullOrWhiteSpace(res.Error) ? res.Error : defaultError;
                await DispatchUiAsync(() => StatusMessage = msg);
                return;
            }

            await RefreshAsync();
        }
        catch (RpcException ex)
        {
            await DispatchUiAsync(() => StatusMessage = FormatRpcError(ex));
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() => StatusMessage = ex.Message);
        }
    }

    private void StartPolling()
    {
        StopPolling();
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        _ = PollLoopAsync(cts);
    }

    private void StopPolling()
    {
        var cts = Interlocked.Exchange(ref _pollCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private async Task PollLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            while (!ct.IsCancellationRequested && IsActive && !_disposed)
            {
                await Task.Delay(AutoRefreshInterval, ct);
                if (ct.IsCancellationRequested || !IsActive || _disposed) break;
                if (SelectedNode != null)
                {
                    await RefreshAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _disposed = true;
        StopPolling();
    }

    private static string FormatRpcError(RpcException ex) =>
        "Channels unavailable: " + (!string.IsNullOrWhiteSpace(ex.Status.Detail) ? ex.Status.Detail : ex.Message);

    private static Task DispatchUiAsync(Action action)
    {
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }
}
