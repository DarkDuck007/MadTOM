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

/// <summary>Which messenger an id from NoxChat belongs to (NoxChat: src/messengers/ids.py).</summary>
public static class NoxMessengers
{
    private const long BaleMin = 100_000_000_000_000L;
    private const long GuestSessions = -8_000_000_000_000_000L; // and below: guest sessions on Telegram

    public static bool IsBale(long chatId) => chatId >= BaleMin || (chatId <= -BaleMin && chatId > GuestSessions);

    public static string Label(string name) => name switch { "telegram" => "Telegram", "bale" => "Bale", _ => name };
}

public sealed record MessengerRow(string Name, string State, string Username)
{
    public string Title => NoxMessengers.Label(Name) + (Username.Length > 0 ? $" @{Username}" : string.Empty);

    public string StateDisplay => State switch
    {
        "on" => "connected",
        "waiting" => "not reachable yet, retrying",
        "failed" => "token rejected",
        "off" => "off (no token, or switched off)",
        _ => State
    };

    public bool IsOn => State == "on";
    public bool IsProblem => State is "waiting" or "failed";
}

public sealed partial class ChatLinkRow : ObservableObject
{
    public long Id { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string Mode { get; init; } = string.Empty;
    public string TelegramDisplay { get; init; } = string.Empty;
    public string BaleDisplay { get; init; } = string.Empty;
    public string VmDisplay { get; init; } = string.Empty;
    public string CreatedDisplay { get; init; } = string.Empty;
    public string PeopleDisplay { get; init; } = string.Empty;

    [ObservableProperty] private bool _isConfirmingUnlink;

    public bool IsMerged => Mode == "merge";
    public string ModeDisplay => IsMerged ? "one conversation" : "separate conversations";
    public string ToggleModeText => IsMerged ? "Isolate" : "Merge";

    // The mark keeps a right-to-left name from reordering the id after it.
    private static string Chat(string name, long id) =>
        string.IsNullOrWhiteSpace(name) ? id.ToString(CultureInfo.InvariantCulture)
            : $"{name}\u200E ({id.ToString(CultureInfo.InvariantCulture)})";

    public static ChatLinkRow FromProto(NoxChatLink p) => new()
    {
        Id = p.Id,
        Kind = p.Kind,
        Mode = p.Mode,
        TelegramDisplay = Chat(p.TelegramName, p.TelegramChatId),
        BaleDisplay = Chat(p.BaleName, p.BaleChatId),
        VmDisplay = "VM: " + (p.VmHomeChatId == p.BaleChatId ? "Bale's" : "Telegram's")
            + (p.VmMerging ? ", Nox is still copying the other one's files" : string.Empty),
        CreatedDisplay = DateTimeOffset.TryParse(p.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : p.CreatedAt,
        PeopleDisplay = $"asked by {p.CreatedBy} · confirmed by {p.ConfirmedBy}"
    };
}

/// <summary>Debug → Links: the messengers Nox is on, and the chats linked over Telegram and Bale.</summary>
public sealed partial class LinksTabViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly NoxNodeManager _nodeManager;
    private int _generation;
    private CancellationTokenSource? _pollCts;
    private bool _disposed;

    public ObservableCollection<MessengerRow> Messengers { get; } = new();
    public ObservableCollection<ChatLinkRow> Links { get; } = new();

    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _note = string.Empty;

    public string TabHeader => Links.Count > 0 ? $"🔗 Links ({Links.Count})" : "🔗 Links";

    public LinksTabViewModel(NoxNodeManager nodeManager) => _nodeManager = nodeManager;

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        Interlocked.Increment(ref _generation);
        _ = DispatchUiAsync(() => Show(new List<MessengerRow>(), new List<ChatLinkRow>(), string.Empty, string.Empty));
        if (value != null && IsActive) _ = RefreshAsync();
    }

    partial void OnIsActiveChanged(bool value)
    {
        StopPolling();
        if (!value || _disposed) return;
        var cts = _pollCts = new CancellationTokenSource();
        _ = PollAsync(cts.Token);
    }

    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // A refresh would take away the "are you sure" that is open.
                if (!Links.Any(l => l.IsConfirmingUnlink)) await RefreshAsync();
                await Task.Delay(AutoRefreshInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var node = SelectedNode;
        if (node == null) return;
        int generation = Interlocked.Increment(ref _generation);

        try
        {
            var res = await _nodeManager.GetClient(node)
                .ListChatLinksAsync(new NoxListChatLinksRequest { NodeId = node.Id }).ResponseAsync;
            await DispatchUiAsync(() =>
            {
                if (generation != _generation) return;
                if (!string.IsNullOrWhiteSpace(res.Error))
                {
                    StatusMessage = res.Error;
                    return;
                }
                Show(res.Messengers.Select(m => new MessengerRow(m.Name, m.State, m.Username)).ToList(),
                    res.Links.Select(ChatLinkRow.FromProto).ToList(),
                    !res.LinksEnabled ? "Linking is off (links.enabled)."
                        : !res.CanMerge ? "Merging needs llm.history_mode: api_window. Until then merged chats stay separate." : string.Empty,
                    res.Links.Count == 0 ? "No linked chats. People link theirs with /sync." : string.Empty);
            });
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() =>
            {
                if (generation == _generation) StatusMessage = ErrorText(ex);
            });
        }
    }

    private void Show(List<MessengerRow> messengers, List<ChatLinkRow> links, string note, string status)
    {
        Messengers.Clear();
        foreach (var row in messengers) Messengers.Add(row);
        Links.Clear();
        foreach (var row in links) Links.Add(row);
        Note = note;
        StatusMessage = status;
        OnPropertyChanged(nameof(TabHeader));
    }

    [RelayCommand]
    public Task ToggleModeAsync(ChatLinkRow? row) =>
        row == null ? Task.CompletedTask : ActAsync(row, row.IsMerged ? "isolate" : "merge");

    /// <summary>The first press asks, the second unlinks.</summary>
    [RelayCommand]
    public Task UnlinkAsync(ChatLinkRow? row)
    {
        if (row == null) return Task.CompletedTask;
        if (row.IsConfirmingUnlink) return ActAsync(row, "unlink");
        row.IsConfirmingUnlink = true;
        return Task.CompletedTask;
    }

    [RelayCommand]
    public void CancelUnlink(ChatLinkRow? row)
    {
        if (row != null) row.IsConfirmingUnlink = false;
    }

    private async Task ActAsync(ChatLinkRow row, string action)
    {
        var node = SelectedNode;
        if (node == null) return;

        try
        {
            var res = await _nodeManager.GetClient(node)
                .ChatLinkActionAsync(new NoxChatLinkActionRequest { NodeId = node.Id, Id = row.Id, Action = action }).ResponseAsync;
            if (res.Ok)
            {
                await RefreshAsync();
                return;
            }
            await DispatchUiAsync(() =>
            {
                row.IsConfirmingUnlink = false;
                StatusMessage = string.IsNullOrWhiteSpace(res.Error) ? "That didn't work." : res.Error;
            });
        }
        catch (Exception ex)
        {
            await DispatchUiAsync(() =>
            {
                row.IsConfirmingUnlink = false;
                StatusMessage = ErrorText(ex);
            });
        }
    }

    private static string ErrorText(Exception ex) =>
        ex is RpcException { Status.Detail.Length: > 0 } rpc ? rpc.Status.Detail : ex.Message;

    private void StopPolling()
    {
        var cts = Interlocked.Exchange(ref _pollCts, null);
        if (cts == null) return;
        cts.Cancel();
        cts.Dispose();
    }

    public void Dispose()
    {
        _disposed = true;
        StopPolling();
    }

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
