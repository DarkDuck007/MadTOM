using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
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

public sealed class ModerationChatRow
{
    public long ChatId { get; init; }
    public string Title { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public string Autonomy { get; init; } = string.Empty;
    public string BotStatus { get; init; } = string.Empty;
    public IReadOnlyList<string> BotRights { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ActionsEnabled { get; init; } = Array.Empty<string>();
    public uint RulesActive { get; init; }
    public uint RulesProposed { get; init; }
    public uint WarningsLive { get; init; }
    public uint IgnoredCount { get; init; }
    public uint ActionsLast24h { get; init; }
    public string LastActionAt { get; init; } = string.Empty;
    public uint MaxMuteMinutes { get; init; }
    public string UpdatedAt { get; init; } = string.Empty;
    public string UpdatedBy { get; init; } = string.Empty;

    public string ChatDisplay =>
        string.IsNullOrWhiteSpace(Title)
            ? ChatId.ToString(CultureInfo.InvariantCulture)
            : $"{Title} ({ChatId.ToString(CultureInfo.InvariantCulture)})";

    public string StateDisplay => Enabled ? $"ON · {Autonomy}" : "OFF";

    public string RightsDisplay
    {
        get
        {
            string Mark(string right) => BotRights.Contains(right, StringComparer.Ordinal) ? "✔" : "✖";
            return $"delete {Mark("can_delete_messages")} restrict {Mark("can_restrict_members")} pin {Mark("can_pin_messages")}";
        }
    }

    public string ActionsDisplay =>
        ActionsEnabled.Count == 0 ? "none" : string.Join(", ", ActionsEnabled);

    public IReadOnlyList<string> MissingRights
    {
        get
        {
            if (ActionsEnabled.Count == 0) return Array.Empty<string>();

            var held = new HashSet<string>(BotRights, StringComparer.Ordinal);
            var missing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var action in ActionsEnabled)
            {
                string? required = action switch
                {
                    "delete" => "can_delete_messages",
                    "mute" or "unmute" => "can_restrict_members",
                    "pin" => "can_pin_messages",
                    _ => null
                };
                if (required != null && !held.Contains(required))
                {
                    missing.Add(required);
                }
            }

            if (missing.Count == 0) return Array.Empty<string>();
            var sorted = missing.ToList();
            sorted.Sort(StringComparer.Ordinal);
            return sorted;
        }
    }

    public bool HasMissingRights => MissingRights.Count > 0;

    public string MissingRightsDisplay =>
        HasMissingRights ? "missing: " + string.Join(", ", MissingRights) : string.Empty;

    public string RulesDisplay => $"{RulesActive} active · {RulesProposed} proposed";

    public string UpdatedAtDisplay => ModerationTabViewModel.LocalTime(UpdatedAt);

    public string UpdatedDisplay
    {
        get
        {
            string at = UpdatedAtDisplay;
            if (!string.IsNullOrWhiteSpace(UpdatedBy) && !string.IsNullOrEmpty(at))
                return $"{UpdatedBy} · {at}";
            if (!string.IsNullOrWhiteSpace(UpdatedBy))
                return UpdatedBy;
            return at;
        }
    }

    public static ModerationChatRow FromProto(NoxModerationChat? p)
    {
        if (p == null) return new ModerationChatRow();

        return new ModerationChatRow
        {
            ChatId = p.ChatId,
            Title = p.Title ?? string.Empty,
            Enabled = p.Enabled,
            Autonomy = p.Autonomy ?? string.Empty,
            BotStatus = p.BotStatus ?? string.Empty,
            BotRights = p.BotRights.Where(r => r != null).ToList(),
            ActionsEnabled = p.ActionsEnabled.Where(a => a != null).ToList(),
            RulesActive = p.RulesActive,
            RulesProposed = p.RulesProposed,
            WarningsLive = p.WarningsLive,
            IgnoredCount = p.IgnoredCount,
            ActionsLast24h = p.Actions24H,
            LastActionAt = p.LastActionAt ?? string.Empty,
            MaxMuteMinutes = p.MaxMuteMinutes,
            UpdatedAt = p.UpdatedAt ?? string.Empty,
            UpdatedBy = p.UpdatedBy ?? string.Empty
        };
    }
}

public sealed class ModerationRuleRow
{
    public long Id { get; init; }
    public string Action { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public bool IsDefault { get; init; }
    public long CreatedBy { get; init; }
    public string CreatedByName { get; init; } = string.Empty;
    public long ApprovedBy { get; init; }
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;

    public string Header => $"#{Id} {Action}/{Category}" + (IsDefault ? " (default)" : string.Empty);

    public bool IsActive => string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase);

    public bool CanArchive =>
        string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Status, "proposed", StringComparison.OrdinalIgnoreCase);

    public static ModerationRuleRow FromProto(NoxModerationRule? p)
    {
        if (p == null) return new ModerationRuleRow();

        return new ModerationRuleRow
        {
            Id = p.Id,
            Action = p.Action ?? string.Empty,
            Category = p.Category ?? string.Empty,
            Text = p.Text ?? string.Empty,
            Status = p.Status ?? string.Empty,
            IsDefault = p.IsDefault,
            CreatedBy = p.CreatedBy,
            CreatedByName = p.CreatedByName ?? string.Empty,
            ApprovedBy = p.ApprovedBy,
            CreatedAt = p.CreatedAt ?? string.Empty,
            UpdatedAt = p.UpdatedAt ?? string.Empty
        };
    }
}

public sealed class ModerationWarningRow
{
    public long UserId { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public uint Count { get; init; }
    public uint Limit { get; init; }
    public string LastAt { get; init; } = string.Empty;
    public string LastReason { get; init; } = string.Empty;

    public string UserDisplay =>
        string.IsNullOrWhiteSpace(UserName)
            ? UserId.ToString(CultureInfo.InvariantCulture)
            : $"{UserName} ({UserId.ToString(CultureInfo.InvariantCulture)})";

    public string CountDisplay =>
        Limit > 0 ? $"{Count}/{Limit}" : Count.ToString(CultureInfo.InvariantCulture);

    public string KindDisplay => Kind == "abuse" ? "abuse" : "rule";

    public string LastAtDisplay => ModerationTabViewModel.LocalTime(LastAt);

    public static ModerationWarningRow FromProto(NoxModerationWarning? p)
    {
        if (p == null) return new ModerationWarningRow();

        return new ModerationWarningRow
        {
            UserId = p.UserId,
            UserName = p.UserName ?? string.Empty,
            Kind = p.Kind ?? string.Empty,
            Count = p.Count,
            Limit = p.Limit,
            LastAt = p.LastAt ?? string.Empty,
            LastReason = p.LastReason ?? string.Empty
        };
    }
}

public sealed class ModerationIgnoreRow
{
    public long UserId { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string ExpiresAt { get; init; } = string.Empty;
    public string CreatedAt { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public uint IgnoresTotal { get; init; }

    public string UserDisplay =>
        string.IsNullOrWhiteSpace(UserName)
            ? UserId.ToString(CultureInfo.InvariantCulture)
            : $"{UserName} ({UserId.ToString(CultureInfo.InvariantCulture)})";

    public string ExpiresDisplay =>
        string.IsNullOrWhiteSpace(ExpiresAt)
            ? "no expiry"
            : ModerationTabViewModel.LocalTime(ExpiresAt);

    public string CreatedAtDisplay => ModerationTabViewModel.LocalTime(CreatedAt);

    public static ModerationIgnoreRow FromProto(NoxModerationIgnore? p)
    {
        if (p == null) return new ModerationIgnoreRow();

        return new ModerationIgnoreRow
        {
            UserId = p.UserId,
            UserName = p.UserName ?? string.Empty,
            ExpiresAt = p.ExpiresAt ?? string.Empty,
            CreatedAt = p.CreatedAt ?? string.Empty,
            Reason = p.Reason ?? string.Empty,
            IgnoresTotal = p.IgnoresTotal
        };
    }
}

public sealed class ModerationPreprocessorRow
{
    public long Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();
    public string Description { get; init; } = string.Empty;
    public uint Runs { get; init; }
    public uint ErrorCount { get; init; }

    public string ActionsDisplay => string.Join(", ", Actions);
    public string StateDisplay => Enabled ? "on" : "off";

    public static ModerationPreprocessorRow FromProto(NoxModerationPreprocessor? p)
    {
        if (p == null) return new ModerationPreprocessorRow();

        return new ModerationPreprocessorRow
        {
            Id = p.Id,
            Name = p.Name ?? string.Empty,
            Kind = p.Kind ?? string.Empty,
            Enabled = p.Enabled,
            Actions = p.Actions.Where(a => a != null).ToList(),
            Description = p.Description ?? string.Empty,
            Runs = p.Runs,
            ErrorCount = p.ErrorCount
        };
    }
}

public sealed class ModerationLogRow
{
    public long Id { get; init; }
    public long ChatId { get; init; }
    public string At { get; init; } = string.Empty;
    public string Actor { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public long TargetUserId { get; init; }
    public string TargetName { get; init; } = string.Empty;
    public IReadOnlyList<long> MessageIds { get; init; } = Array.Empty<long>();
    public long RuleId { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;
    public string Until { get; init; } = string.Empty;

    public string Summary
    {
        get
        {
            string target = !string.IsNullOrWhiteSpace(TargetName)
                ? TargetName
                : (TargetUserId != 0 ? TargetUserId.ToString(CultureInfo.InvariantCulture) : string.Empty);

            return Action
                + (target.Length > 0 ? $" → {target}" : string.Empty)
                + (RuleId > 0 ? $" (rule #{RuleId})" : string.Empty)
                + $" by {Actor}";
        }
    }

    public string StatusIcon => Status switch
    {
        "done" => "✅",
        "suggested" => "💡",
        "dismissed" => "✖",
        "refused" => "⛔",
        "failed" => "⚠",
        "undone" => "↩",
        _ => "•"
    };

    public string AtDisplay => ModerationTabViewModel.LocalTime(At);

    public string Extra
    {
        get
        {
            var parts = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(Until))
                parts.Add("until " + ModerationTabViewModel.LocalTime(Until));
            if (!string.IsNullOrWhiteSpace(Reason))
                parts.Add(Reason);
            if (!string.IsNullOrWhiteSpace(Error))
                parts.Add("error: " + Error);
            if (!string.IsNullOrWhiteSpace(Detail))
                parts.Add(Detail);
            return string.Join(" · ", parts);
        }
    }

    public static ModerationLogRow FromProto(NoxModerationLogEntry? p)
    {
        if (p == null) return new ModerationLogRow();

        return new ModerationLogRow
        {
            Id = p.Id,
            ChatId = p.ChatId,
            At = p.At ?? string.Empty,
            Actor = p.Actor ?? string.Empty,
            Action = p.Action ?? string.Empty,
            Status = p.Status ?? string.Empty,
            TargetUserId = p.TargetUserId,
            TargetName = p.TargetName ?? string.Empty,
            MessageIds = p.MessageIds.ToList(),
            RuleId = p.RuleId,
            Reason = p.Reason ?? string.Empty,
            Detail = p.Detail ?? string.Empty,
            Error = p.Error ?? string.Empty,
            Until = p.Until ?? string.Empty
        };
    }
}

public sealed partial class ModerationTabViewModel : ObservableObject, IDisposable
{
    private const uint DefaultLogPageLimit = 50;
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly NoxNodeManager _nodeManager;
    private int _refreshGeneration;
    private int _detailGeneration;
    private long _logNextBeforeId;
    private List<ModerationRuleRow> _allLoadedRules = new();
    private bool _suppressSelectedChatReload;
    private CancellationTokenSource? _pollCts;
    private bool _disposed;

    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public Func<string, bool>? ConfirmAction { get; set; }

    public ObservableCollection<ModerationChatRow> Chats { get; } = new();
    [ObservableProperty] private ModerationChatRow? _selectedChat;

    public ObservableCollection<ModerationRuleRow> Rules { get; } = new();
    [ObservableProperty] private bool _showInactiveRules;

    public ObservableCollection<ModerationWarningRow> Warnings { get; } = new();
    public ObservableCollection<ModerationIgnoreRow> Ignores { get; } = new();
    public ObservableCollection<ModerationPreprocessorRow> Preprocessors { get; } = new();

    public ObservableCollection<ModerationLogRow> LogEntries { get; } = new();
    [ObservableProperty] private bool _logHasMore;
    [ObservableProperty] private uint _logTotal;

    public IReadOnlyList<string> AutonomyOptions { get; } = new[] { "suggest", "act_and_notify", "act_silently" };

    public string TabHeader
    {
        get
        {
            int n = Chats.Count(c => c.Enabled);
            return n > 0 ? $"🛡 Moderation ({n})" : "🛡 Moderation";
        }
    }

    public string SummaryDisplay
    {
        get
        {
            int enabled = Chats.Count(c => c.Enabled);
            long actions = Chats.Sum(c => (long)c.ActionsLast24h);
            return $"{Chats.Count} chats · {enabled} moderated · {actions} actions in 24 h";
        }
    }

    public ModerationTabViewModel(NoxNodeManager nodeManager)
    {
        _nodeManager = nodeManager;
        Chats.CollectionChanged += (_, _) =>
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

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        Interlocked.Increment(ref _refreshGeneration);
        Interlocked.Increment(ref _detailGeneration);
        _logNextBeforeId = 0;

        _ = DispatchUiAsync(() =>
        {
            _suppressSelectedChatReload = true;
            try
            {
                Chats.Clear();
                SelectedChat = null;
                _allLoadedRules.Clear();
                Rules.Clear();
                Warnings.Clear();
                Ignores.Clear();
                Preprocessors.Clear();
                LogEntries.Clear();
                LogHasMore = false;
                LogTotal = 0;
                StatusMessage = string.Empty;
            }
            finally
            {
                _suppressSelectedChatReload = false;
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

    partial void OnSelectedChatChanged(ModerationChatRow? value)
    {
        if (_suppressSelectedChatReload) return;

        var node = SelectedNode;
        if (node == null) return;

        _ = LoadChatDetailAndLogAsync(node, value?.ChatId ?? 0, _refreshGeneration);
    }

    partial void OnShowInactiveRulesChanged(bool value)
    {
        _ = DispatchUiAsync(ApplyRulesFilter);
    }

    private void ApplyRulesFilter()
    {
        Rules.Clear();
        foreach (var r in _allLoadedRules)
        {
            if (ShowInactiveRules || r.CanArchive)
            {
                Rules.Add(r);
            }
        }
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
            var res = await client.ListModerationChatsAsync(new NoxListModerationChatsRequest
            {
                NodeId = node.Id
            }).ResponseAsync;

            if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => StatusMessage = res.Error);
                return;
            }

            var mapped = res.Chats.Select(ModerationChatRow.FromProto).ToList();
            long selectedChatId = 0;

            await DispatchUiAsync(() =>
            {
                if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

                long? prevSelectedId = SelectedChat?.ChatId;
                _suppressSelectedChatReload = true;
                try
                {
                    Chats.Clear();
                    foreach (var row in mapped)
                    {
                        Chats.Add(row);
                    }

                    SelectedChat = prevSelectedId.HasValue
                        ? Chats.FirstOrDefault(c => c.ChatId == prevSelectedId.Value)
                        : null;
                    selectedChatId = SelectedChat?.ChatId ?? 0;
                    StatusMessage = Chats.Count == 0 ? "No moderated chats." : string.Empty;
                }
                finally
                {
                    _suppressSelectedChatReload = false;
                }
            });

            if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

            await LoadChatDetailAndLogAsync(node, selectedChatId, generation);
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

    private async Task LoadChatDetailAndLogAsync(NoxNodeModel node, long chatId, int refreshGeneration)
    {
        int detailGen = Interlocked.Increment(ref _detailGeneration);

        try
        {
            var client = _nodeManager.GetClient(node);

            if (chatId == 0)
            {
                await DispatchUiAsync(() =>
                {
                    if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                        return;
                    _allLoadedRules.Clear();
                    Rules.Clear();
                    Warnings.Clear();
                    Ignores.Clear();
                    Preprocessors.Clear();
                });
            }
            else
            {
                var detailRes = await client.GetModerationChatAsync(new NoxGetModerationChatRequest
                {
                    NodeId = node.Id,
                    ChatId = chatId
                }).ResponseAsync;

                if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                    return;

                if (!string.IsNullOrWhiteSpace(detailRes.Error))
                {
                    await DispatchUiAsync(() => StatusMessage = detailRes.Error);
                    return;
                }

                var rules = detailRes.Rules.Select(ModerationRuleRow.FromProto).ToList();
                var warnings = detailRes.Warnings.Select(ModerationWarningRow.FromProto).ToList();
                var ignores = detailRes.Ignores.Select(ModerationIgnoreRow.FromProto).ToList();
                var preprocessors = detailRes.Preprocessors.Select(ModerationPreprocessorRow.FromProto).ToList();

                await DispatchUiAsync(() =>
                {
                    if (detailGen != _detailGeneration || refreshGeneration != _refreshGeneration || !ReferenceEquals(node, SelectedNode))
                        return;

                    _allLoadedRules = rules;
                    ApplyRulesFilter();

                    Warnings.Clear();
                    foreach (var w in warnings) Warnings.Add(w);

                    Ignores.Clear();
                    foreach (var ig in ignores) Ignores.Add(ig);

                    Preprocessors.Clear();
                    foreach (var pp in preprocessors) Preprocessors.Add(pp);
                });
            }

            var logRes = await client.ListModerationLogAsync(new NoxListModerationLogRequest
            {
                NodeId = node.Id,
                ChatId = chatId,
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

            var mappedLog = logRes.Entries.Select(ModerationLogRow.FromProto).ToList();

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

    [RelayCommand]
    public async Task LoadMoreLogAsync()
    {
        var node = SelectedNode;
        long beforeId = _logNextBeforeId;
        if (node == null || beforeId == 0) return;

        long chatId = SelectedChat?.ChatId ?? 0;
        int refreshGen = _refreshGeneration;
        int detailGen = _detailGeneration;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ListModerationLogAsync(new NoxListModerationLogRequest
            {
                NodeId = node.Id,
                ChatId = chatId,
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

            var mapped = res.Entries.Select(ModerationLogRow.FromProto).ToList();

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
    public async Task ToggleEnabledAsync()
    {
        var chat = SelectedChat;
        if (chat == null) return;

        bool disabling = chat.Enabled;
        if (disabling)
        {
            string prompt = $"Disable moderation for {chat.ChatDisplay}?";
            if (ConfirmAction != null && !ConfirmAction(prompt))
            {
                return;
            }
        }

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxModerationAdminActionRequest
            {
                NodeId = node.Id,
                ChatId = chat.ChatId,
                Action = disabling ? "disable" : "enable"
            },
            disabling ? "Failed to disable moderation." : "Failed to enable moderation.");
    }

    [RelayCommand]
    public async Task SetAutonomyAsync(string autonomy)
    {
        var chat = SelectedChat;
        if (chat == null || string.IsNullOrWhiteSpace(autonomy)) return;

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxModerationAdminActionRequest
            {
                NodeId = node.Id,
                ChatId = chat.ChatId,
                Action = "set_autonomy",
                Value = autonomy
            },
            "Failed to set autonomy.");
    }

    [RelayCommand]
    public async Task ArchiveRuleAsync(ModerationRuleRow? rule)
    {
        var chat = SelectedChat;
        if (chat == null || rule == null) return;

        string prompt = $"Archive rule #{rule.Id}?";
        if (ConfirmAction != null && !ConfirmAction(prompt))
        {
            return;
        }

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxModerationAdminActionRequest
            {
                NodeId = node.Id,
                ChatId = chat.ChatId,
                Action = "archive_rule",
                RuleId = rule.Id
            },
            "Failed to archive rule.");
    }

    [RelayCommand]
    public async Task ClearWarningsAsync(ModerationWarningRow? w)
    {
        var chat = SelectedChat;
        if (chat == null || w == null) return;

        string prompt = $"Clear warnings for {w.UserDisplay}?";
        if (ConfirmAction != null && !ConfirmAction(prompt))
        {
            return;
        }

        var node = SelectedNode;
        if (node == null) return;

        await RunAdminActionAsync(
            node,
            new NoxModerationAdminActionRequest
            {
                NodeId = node.Id,
                ChatId = chat.ChatId,
                Action = "clear_warnings",
                UserId = w.UserId
            },
            "Failed to clear warnings.");
    }

    private async Task RunAdminActionAsync(
        NoxNodeModel node,
        NoxModerationAdminActionRequest request,
        string defaultError)
    {
        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ModerationAdminActionAsync(request).ResponseAsync;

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
        "Moderation unavailable: " + (!string.IsNullOrWhiteSpace(ex.Status.Detail) ? ex.Status.Detail : ex.Message);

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
