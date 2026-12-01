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

public sealed class DevNoteReplyRow
{
    public long Id { get; init; }
    public string CreatedAt { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Mode { get; init; } = string.Empty;
    public string DeliveredAt { get; init; } = string.Empty;

    public bool Delivered => !string.IsNullOrEmpty(DeliveredAt);
    public string StateDisplay => Delivered ? "seen by Nox" : "waiting for Nox";
    public string ModeDisplay => Mode == "wake" ? "woke Nox" : "next turn";

    public static DevNoteReplyRow FromProto(NoxDevNoteReply p)
    {
        if (p == null) return new DevNoteReplyRow();

        return new DevNoteReplyRow
        {
            Id = p.Id,
            CreatedAt = p.CreatedAt ?? string.Empty,
            Text = p.Text ?? string.Empty,
            Mode = p.Mode ?? string.Empty,
            DeliveredAt = p.DeliveredAt ?? string.Empty
        };
    }
}

public sealed class DevNoteRow
{
    public long Id { get; init; }
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;
    public long ChatId { get; init; }
    public string ChatTitle { get; init; } = string.Empty;
    public string ChatType { get; init; } = string.Empty;
    public long RequesterUserId { get; init; }
    public string RequesterName { get; init; } = string.Empty;
    public string RequesterUsername { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public bool TelegramSent { get; init; }
    public string TelegramError { get; init; } = string.Empty;
    public IReadOnlyList<DevNoteReplyRow> Replies { get; init; } = Array.Empty<DevNoteReplyRow>();

    public string ChatDisplay
    {
        get
        {
            if (ChatId == 0) return "Studio";
            string idText = ChatId.ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(ChatTitle)
                ? idText
                : $"{ChatTitle} ({idText})";
        }
    }

    public string RequesterDisplay
    {
        get
        {
            if (RequesterUserId == 0) return "Nox";
            string idText = RequesterUserId.ToString(CultureInfo.InvariantCulture);
            string name = RequesterName?.Trim() ?? string.Empty;
            string username = RequesterUsername?.Trim() ?? string.Empty;
            if (name.Length == 0 && username.Length == 0) return idText;

            var parts = new List<string>(3);
            if (name.Length > 0) parts.Add(name);
            if (username.Length > 0) parts.Add("@" + username);
            parts.Add($"({idText})");
            return string.Join(" ", parts);
        }
    }

    public string ReasonDisplay
    {
        get
        {
            string trimmed = Reason?.Trim() ?? string.Empty;
            return trimmed.Length > 0 ? trimmed : "note";
        }
    }

    public string Preview
    {
        get
        {
            if (string.IsNullOrEmpty(Text)) return string.Empty;
            int nl = Text.IndexOfAny(new[] { '\r', '\n' });
            string firstLine = (nl >= 0 ? Text[..nl] : Text).Trim();
            return firstLine.Length > 120 ? firstLine[..120] + "…" : firstLine;
        }
    }

    public string CreatedDisplay =>
        DateTimeOffset.TryParse(CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
            ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : CreatedAt ?? string.Empty;

    public bool IsOpen => string.Equals(Status, "open", StringComparison.OrdinalIgnoreCase);
    public bool IsReceived => string.Equals(Status, "received", StringComparison.OrdinalIgnoreCase);
    public bool IsClosed => string.Equals(Status, "closed", StringComparison.OrdinalIgnoreCase);

    public string TelegramDisplay
    {
        get
        {
            if (TelegramSent) return "sent to Telegram";
            if (!string.IsNullOrWhiteSpace(TelegramError)) return "Telegram failed: " + TelegramError;
            return "not sent to Telegram";
        }
    }

    public static DevNoteRow FromProto(NoxDevNote p)
    {
        if (p == null) return new DevNoteRow();

        return new DevNoteRow
        {
            Id = p.Id,
            CreatedAt = p.CreatedAt ?? string.Empty,
            UpdatedAt = p.UpdatedAt ?? string.Empty,
            ChatId = p.ChatId,
            ChatTitle = p.ChatTitle ?? string.Empty,
            ChatType = p.ChatType ?? string.Empty,
            RequesterUserId = p.RequesterUserId,
            RequesterName = p.RequesterName ?? string.Empty,
            RequesterUsername = p.RequesterUsername ?? string.Empty,
            Reason = p.Reason ?? string.Empty,
            Text = p.Text ?? string.Empty,
            Status = p.Status ?? string.Empty,
            TelegramSent = p.TelegramSent,
            TelegramError = p.TelegramError ?? string.Empty,
            Replies = p.Replies.Select(DevNoteReplyRow.FromProto).ToList()
        };
    }
}

public sealed partial class DevNotesTabViewModel : ObservableObject, IDisposable
{
    private const uint DefaultPageLimit = 50;
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly NoxNodeManager _nodeManager;
    private int _refreshGeneration;
    private long _nextBeforeId;
    private CancellationTokenSource? _pollCts;
    private bool _disposed;

    [ObservableProperty] private NoxNodeModel? _selectedNode;

    public ObservableCollection<DevNoteRow> Notes { get; } = new();

    public IReadOnlyList<string> StatusFilterOptions { get; } = new[] { "open", "received", "closed", "all" };

    [ObservableProperty] private string _statusFilter = "open";
    [ObservableProperty] private DevNoteRow? _selectedNote;
    [ObservableProperty] private string _replyText = string.Empty;
    [ObservableProperty] private bool _replyWake;
    [ObservableProperty] private bool _replyAndClose;
    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsDisplay))]
    [NotifyPropertyChangedFor(nameof(TabHeader))]
    private int _openCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsDisplay))]
    private int _receivedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsDisplay))]
    private int _closedCount;

    public string CountsDisplay => $"{OpenCount} open · {ReceivedCount} received · {ClosedCount} closed";
    public string TabHeader => OpenCount > 0 ? $"📨 Dev Notes ({OpenCount})" : "📨 Dev Notes";

    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isActive;

    public Func<string, bool>? ConfirmAction { get; set; }

    public DevNotesTabViewModel(NoxNodeManager nodeManager)
    {
        _nodeManager = nodeManager;
    }

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        Interlocked.Increment(ref _refreshGeneration);
        _nextBeforeId = 0;

        _ = DispatchUiAsync(() =>
        {
            Notes.Clear();
            SelectedNote = null;
            HasMore = false;
        });

        if (value != null)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnStatusFilterChanged(string value)
    {
        if (SelectedNode != null)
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

    private string EffectiveStatusFilter =>
        string.Equals(StatusFilter, "all", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : StatusFilter ?? string.Empty;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var node = SelectedNode;
        if (node == null) return;

        int generation = Interlocked.Increment(ref _refreshGeneration);

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ListDevNotesAsync(new NoxListDevNotesRequest
            {
                NodeId = node.Id,
                Status = EffectiveStatusFilter,
                Limit = DefaultPageLimit,
                BeforeId = 0,
                ChatId = 0
            }).ResponseAsync;

            if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => StatusMessage = res.Error);
                return;
            }

            var mapped = res.Notes.Select(DevNoteRow.FromProto).ToList();

            await DispatchUiAsync(() =>
            {
                if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

                long? prevSelectedId = SelectedNote?.Id;

                Notes.Clear();
                foreach (var row in mapped)
                {
                    Notes.Add(row);
                }

                SelectedNote = prevSelectedId.HasValue
                    ? Notes.FirstOrDefault(n => n.Id == prevSelectedId.Value)
                    : null;

                _nextBeforeId = res.NextBeforeId;
                HasMore = res.NextBeforeId != 0;
                OpenCount = (int)res.OpenCount;
                ReceivedCount = (int)res.ReceivedCount;
                ClosedCount = (int)res.ClosedCount;
                StatusMessage = Notes.Count == 0 ? "No notes." : string.Empty;
            });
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

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        var node = SelectedNode;
        long beforeId = _nextBeforeId;
        if (node == null || beforeId == 0) return;

        int generation = _refreshGeneration;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.ListDevNotesAsync(new NoxListDevNotesRequest
            {
                NodeId = node.Id,
                Status = EffectiveStatusFilter,
                Limit = DefaultPageLimit,
                BeforeId = beforeId,
                ChatId = 0
            }).ResponseAsync;

            if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

            if (!string.IsNullOrWhiteSpace(res.Error))
            {
                await DispatchUiAsync(() => StatusMessage = res.Error);
                return;
            }

            var mapped = res.Notes.Select(DevNoteRow.FromProto).ToList();

            await DispatchUiAsync(() =>
            {
                if (generation != _refreshGeneration || !ReferenceEquals(node, SelectedNode)) return;

                foreach (var row in mapped)
                {
                    if (!Notes.Any(n => n.Id == row.Id))
                    {
                        Notes.Add(row);
                    }
                }

                _nextBeforeId = res.NextBeforeId;
                HasMore = res.NextBeforeId != 0;
                OpenCount = (int)res.OpenCount;
                ReceivedCount = (int)res.ReceivedCount;
                ClosedCount = (int)res.ClosedCount;
            });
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

    [RelayCommand]
    public Task MarkReceivedAsync(DevNoteRow? row) =>
        SetStatusAsync(row, "received", "Failed to mark note as received.");

    [RelayCommand]
    public Task CloseNoteAsync(DevNoteRow? row) =>
        SetStatusAsync(row, "closed", "Failed to close note.");

    [RelayCommand]
    public Task ReopenNoteAsync(DevNoteRow? row) =>
        SetStatusAsync(row, "open", "Failed to reopen note.");

    [RelayCommand]
    public async Task DeleteNoteAsync(DevNoteRow? row)
    {
        if (row == null) return;

        string prompt = $"Delete dev note #{row.Id}?";
        if (ConfirmAction != null && !ConfirmAction(prompt))
        {
            return;
        }

        var node = SelectedNode;
        if (node == null) return;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.DevNoteActionAsync(new NoxDevNoteActionRequest
            {
                NodeId = node.Id,
                Id = row.Id,
                Action = "delete"
            }).ResponseAsync;

            if (!res.Ok)
            {
                string msg = !string.IsNullOrWhiteSpace(res.Error) ? res.Error : "Failed to delete dev note.";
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

    [RelayCommand]
    public async Task SendReplyAsync()
    {
        var note = SelectedNote;
        if (note == null || string.IsNullOrWhiteSpace(ReplyText)) return;

        var node = SelectedNode;
        if (node == null) return;

        string text = ReplyText.Trim();
        string mode = ReplyWake ? "wake" : "context";
        bool close = ReplyAndClose;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.DevNoteActionAsync(new NoxDevNoteActionRequest
            {
                NodeId = node.Id,
                Id = note.Id,
                Action = "reply",
                Text = text,
                Mode = mode,
                Close = close
            }).ResponseAsync;

            if (!res.Ok)
            {
                string msg = !string.IsNullOrWhiteSpace(res.Error) ? res.Error : "Failed to send reply.";
                await DispatchUiAsync(() => StatusMessage = msg);
                return;
            }

            await DispatchUiAsync(() => ReplyText = string.Empty);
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

    private async Task SetStatusAsync(DevNoteRow? row, string status, string defaultError)
    {
        if (row == null) return;

        var node = SelectedNode;
        if (node == null) return;

        try
        {
            var client = _nodeManager.GetClient(node);
            var res = await client.DevNoteActionAsync(new NoxDevNoteActionRequest
            {
                NodeId = node.Id,
                Id = row.Id,
                Action = "set_status",
                Status = status
            }).ResponseAsync;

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
        !string.IsNullOrWhiteSpace(ex.Status.Detail) ? ex.Status.Detail : ex.Message;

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
