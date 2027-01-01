using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MADTOM.Plugins.NoxAI.Services;

namespace MADTOM.Plugins.NoxAI.ViewModels;

/// <summary>One row of the Chats list: a Telegram chat/DM (or a bucket of calls without a chat).</summary>
public sealed partial class ChatGroupModel : ObservableObject
{
    public const long GuestChatIdMin = -9_000_000_000_000_000L;
    public const long GuestChatIdMax = -8_000_000_000_000_000L;

    public string Key { get; init; } = string.Empty;
    public long? ChatId { get; init; }
    [ObservableProperty][NotifyPropertyChangedFor(nameof(MetaLine))] private string _title = string.Empty;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(MetaLine), nameof(ChatTypeDisplay), nameof(IsGuest))] private string _chatType = string.Empty;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(CountText))] private int _callCount;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(LastActiveText))] private long _lastActiveUnixNano;

    public bool IsGuest =>
        ChatType.StartsWith("guest", StringComparison.OrdinalIgnoreCase) ||
        (ChatId.HasValue && ChatId.Value >= GuestChatIdMin && ChatId.Value <= GuestChatIdMax);

    public bool IsBale => ChatId.HasValue && NoxMessengers.IsBale(ChatId.Value);

    public bool HasChatId => ChatId.HasValue;
    public string ChatIdText => ChatId.HasValue ? ChatId.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
    public string ChatIdDisplay => ChatId.HasValue ? ChatId.Value.ToString(CultureInfo.InvariantCulture)
        : Key == RawLogsApiTabViewModel.NoChatKey ? "no chat id" : "name match only";
    public string ChatTypeDisplay => FormatChatType(ChatType, IsGuest);

    public string CountText => CallCount.ToString("N0", CultureInfo.InvariantCulture);
    public string MetaLine => $"{ChatTypeDisplay} · {ChatIdDisplay}";

    private static string FormatChatType(string chatType, bool isGuest)
    {
        if (string.IsNullOrEmpty(chatType)) return isGuest ? "guest" : "?";
        if (chatType.Equals("guest_private", StringComparison.OrdinalIgnoreCase)) return "guest · dm";
        if (chatType.Equals("guest_group", StringComparison.OrdinalIgnoreCase)) return "guest · group";
        return chatType;
    }

    public string LastActiveText => LastActiveUnixNano > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(LastActiveUnixNano / 1_000_000).ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
        : "—";
}

/// <summary>A non-call trace event (tool result, job event, …) shown inline in a chat's history.</summary>
public sealed record ChatDatabaseBoundary;

public sealed record ChatDatabaseRow(NoxMessageItem Message)
{
    public long Timestamp => Message.CreatedAtUnixSec;
    public long Id => Message.Id;
    public string Sender => !string.IsNullOrWhiteSpace(Message.SenderName) ? Message.SenderName
        : !string.IsNullOrWhiteSpace(Message.SenderUsername) ? "@" + Message.SenderUsername
        : Message.IsBot ? "Bot" : Message.UserId;
    public string Body => string.IsNullOrWhiteSpace(Message.MediaKind) ? Message.Text
        : string.IsNullOrWhiteSpace(Message.Text) ? $"[{Message.MediaKind}]" : $"{Message.Text}  [{Message.MediaKind}]";
    public string Time => Timestamp > 0
        ? DateTimeOffset.FromUnixTimeSeconds(Timestamp).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : string.Empty;
}

/// <summary>A non-call trace event shown inline in a chat's history.</summary>
public sealed class ChatTraceRowModel
{
    public string Key { get; init; } = string.Empty;
    public long TimestampUnixNano { get; init; }
    public string TimestampText { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;

    public static string FormatToolName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        const string vmPrefix = "vm:";
        if (name.StartsWith(vmPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string tool = name[vmPrefix.Length..].Trim();
            return tool.Length > 0 ? $"VM · {tool}" : name;
        }
        return name;
    }

    public string KindForegroundHex => Kind switch
    {
        "user_reaction" => "#F472B6",
        "bot_reaction" or "bot_message" or "bot_media" or "bot_message_edit" => "#34D399",
        "tool_error" or "bot_action_error" or "memory_error" or "operation_error" or "bot_action_cancelled" => "#F87171",
        "rag_result" => "#38BDF8",
        "discussion_hidden_followups" => "#FBBF24",
        _ when Content.StartsWith("VM · ", StringComparison.Ordinal) => "#2DD4BF",
        _ => "#A78BFA"
    };
}

/// <summary>
/// "Chats" sub-view: the Raw API Calls &amp; Payloads view grouped per chat. Chat identity comes from
/// the call's trace context (chat_id), then from the probe's chat registry by exact title. Prompt text
/// is never used to guess a chat: agy context-diff turns carry no chat header.
/// Inactive chats and off-window calls are stored exclusively in <see cref="NoxChatExplorerCache"/>
/// as merged Zstd blocks bounded by configurable memory (MiB) and Top-X chat limits.
/// </summary>
public sealed partial class RawLogsApiTabViewModel
{
    public const string NoChatKey = "none";
    public const int ChatViewCacheSize = NoxChatExplorerCache.DefaultMaxChats;
    private const int ChatInitialWindow = 150; // newest calls shown when a chat opens
    private const int ChatOlderStep = 100;     // added at the top when scrolling near it
    private const int ChatFirstDetailWaveSize = 12;

    private readonly Dictionary<long, NoxChatItem> _chatRegistry = new();
    private readonly Dictionary<string, long> _chatTitleToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChatGroupModel> _chatGroupsByKey = new(StringComparer.Ordinal);
    // Active chat's live trace rows only; inactive chats store compressed trace blocks in _chatCache
    private readonly Dictionary<long, List<ChatTraceRowModel>> _chatTraceRows = new();
    private readonly Dictionary<string, RawApiCallItemModel> _chatExtraCalls = new(StringComparer.Ordinal);
    private readonly HashSet<object> _chatHistoryMembers = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _chatContentSearchMatchCallIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _chatContentSearchMatchEventKeys = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _chatDetailSlots = new(4, 4);
    private readonly HashSet<RawApiCallItemModel> _chatDetailAttempted = new(ReferenceEqualityComparer.Instance);
    private CancellationTokenSource _chatCts = new();
    private CancellationTokenSource _chatSearchCts = new();
    private DispatcherTimer? _chatRefreshTimer;
    private bool _chatRefreshPending;
    private bool? _chatTraceSupported;
    private bool _suppressChatSelection;
    private int _chatVisibleLimit = ChatInitialWindow;
    private int _chatRegistryRevision;
    private bool _chatRegistryLoaded;
    private string? _chatTraceCursor;
    private long? _chatTraceFloor;
    private string? _chatDatabaseCursor;
    private long _chatDatabaseBefore;
    private readonly List<ChatDatabaseRow> _chatDatabaseRows = new();
    private readonly HashSet<string> _chatGroupsWithTraceSnapshot = new(StringComparer.Ordinal);
    private readonly HashSet<string> _chatTraceRowKeys = new(StringComparer.Ordinal);
    private static readonly ChatDatabaseBoundary DatabaseBoundary = new();
    private Task<bool>? _chatPageTask;
    private Task _chatCacheSelectionTask = Task.CompletedTask;
    private bool _hasMoreKnownChatCalls;
    private string _chatPageError = string.Empty;
    [ObservableProperty] private bool _isChatPageLoading;


    private readonly BulkObservableCollection<object> _chatHistory = new();
    public ObservableCollection<ChatGroupModel> ChatGroups { get; } = new();
    public ObservableCollection<object> ChatHistory => _chatHistory;
    public int ChatViewCacheCount => _chatCache.CachedChatCount;
    public int MaxCachedChats => _chatCache.MaxChats;

    [ObservableProperty] private string _chatFilter = string.Empty;
    [ObservableProperty] private ChatGroupModel? _selectedChatGroup;
    [ObservableProperty] private string _chatListStatus = "Open this tab to load chats.";
    [ObservableProperty] private string _chatHistoryStatus = "Select a chat.";
    [ObservableProperty] private bool _chatHasOlder;
    [ObservableProperty] private bool _chatShowTraceEvents = true;
    [ObservableProperty] private string _chatContentSearchQuery = string.Empty;
    [ObservableProperty] private string _chatContentSearchStatus = string.Empty;
    [ObservableProperty] private bool _isChatContentSearching;
    [ObservableProperty] private bool _isChatContentSearchActive;

    private bool IsChatsViewActive => IsTabActive && SelectedSubViewIndex == 2;

    /// <summary>Raised when a chat is (re)opened: the view jumps to the bottom (newest call).</summary>
    public event Action? ChatHistoryReset;

    partial void OnChatFilterChanged(string value) => ApplyChatGroupFilter();
    partial void OnChatShowTraceEventsChanged(bool value) => RebuildChatHistory(resetLimit: false);
    partial void OnChatContentSearchQueryChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            CancelChatContentSearch();
            _chatContentSearchMatchCallIds.Clear();
            _chatContentSearchMatchEventKeys.Clear();
            IsChatContentSearchActive = false;
            ChatContentSearchStatus = string.Empty;
            if (SelectedNode != null && SelectedChatGroup != null)
            {
                _chatCache.FlushDecodedBlocks(SelectedNode.Id, SelectedChatGroup.Key);
            }
            RebuildChatHistory(resetLimit: false);
        }
        else
        {
            // Immediate fast local filter across Zstd-cached chat blocks & metadata
            RunLocalChatContentFilter(value);
            RebuildChatHistory(resetLimit: false);
        }
    }

    partial void OnSelectedChatGroupChanged(ChatGroupModel? oldValue, ChatGroupModel? newValue)
    {
        if (_suppressChatSelection) return;
        CancelChatLoads();
        CancelChatContentSearch();
        _chatContentSearchMatchCallIds.Clear();
        _chatContentSearchMatchEventKeys.Clear();

        // Compress loaded calls & trace events of the previous chat into merged Zstd blocks in _chatCache,
        // then unload all uncompressed JSON strings, ParsedTurns, Bitmaps, and trace rows from heap memory.
        UpdateCachedChatSelection(oldValue, newValue);
        ResetChatPaging();

        IsChatContentSearchActive = !string.IsNullOrWhiteSpace(ChatContentSearchQuery);
        if (IsChatContentSearchActive)
        {
            RunLocalChatContentFilter(ChatContentSearchQuery);
        }
        else
        {
            ChatContentSearchStatus = string.Empty;
        }

        RebuildChatHistory(resetLimit: true);
        ChatHistoryReset?.Invoke();
        if (newValue != null && newValue.Key != NoChatKey)
            _ = StartChatPageAsync();
    }

    private void ClearChatViewCache()
    {
        _chatTraceRows.Clear();
        _chatTraceRowKeys.Clear();
        _chatCache.FlushDecodedBlocks();
    }

    private void UpdateCachedChatSelection(ChatGroupModel? previous, ChatGroupModel? current)
    {
        string? nodeId = SelectedNode?.Id;
        var pending = new List<RawApiCallItemModel>();
        ChatTraceRowModel[]? traceSnapshot = null;
        bool traceComplete = false;
        if (nodeId != null && previous != null && previous != current)
        {
            foreach (var call in AllKnownCalls())
            {
                if (!call.IsDetailsLoaded || ReferenceEquals(call, SelectedApiCall) || ChatKeyOf(call) != previous.Key)
                    continue;
                var snapshot = new RawApiCallItemModel
                {
                    CallId = call.CallId, TimestampUnixNano = call.TimestampUnixNano,
                    ChatName = call.ChatName, IsAgentMode = call.IsAgentMode,
                    RequestJson = call.RequestJson, ResponseJson = call.ResponseJson
                };
                snapshot.ReplaceImages(call.Images.ToArray());
                snapshot.ReplaceParsedTurns(call.ParsedTurns.ToArray());
                pending.Add(snapshot);
                call.DetachDetailsWithoutDisposing();
            }

            if (previous.ChatId is long id)
            {
                _chatTraceRows.Remove(id, out var rows);
                traceComplete = _chatTraceSupported == true && _chatTraceCursor == string.Empty &&
                    (rows == null || rows.Count <= 2000);
                traceSnapshot = rows?.OrderByDescending(row => row.TimestampUnixNano).Take(2000).ToArray();
                if ((traceSnapshot?.Length ?? 0) > 0 || traceComplete)
                    _chatGroupsWithTraceSnapshot.Add(previous.Key);
                if (traceComplete) traceSnapshot ??= Array.Empty<ChatTraceRowModel>();
            }
            _chatTraceRowKeys.Clear();
        }

        var priorSelection = _chatCacheSelectionTask;
        _chatCacheSelectionTask = Task.Run(async () =>
        {
            await priorSelection.ConfigureAwait(false);
            _chatCache.SetActiveChat(current == null ? null : nodeId, current?.Key);
            if (nodeId == null || previous == null || (pending.Count == 0 && traceSnapshot == null)) return;
            try
            {
                var uncached = pending.Where(call => !_chatCache.HasCall(nodeId, previous.Key, call.CallId)).ToArray();
                _chatCache.PutChatCalls(nodeId, previous.Key, uncached, traceSnapshot, traceComplete);
            }
            catch (InvalidOperationException) { /* The cache is optional for displaying history. */ }
            finally
            {
                foreach (var call in pending) DisposeImages(call);
            }
        });
    }

    // ------------------------------------------------------------------ identity

    private static string ChatKey(long chatId) => "id:" + chatId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Chat a call belongs to: trace chat ID first, then a unique registry title match.</summary>
    public string ChatKeyOf(RawApiCallItemModel call)
    {
        if (call.TraceContext?.HasChatId == true) return ChatKey(call.TraceContext.ChatId);
        string name = call.ChatName?.Trim() ?? string.Empty;
        if (name.Length == 0) return NoChatKey;
        if (_chatTitleToId.TryGetValue(name, out long id)) return ChatKey(id);
        return "name:" + name;
    }

    /// <summary>Authoritative display name for a call (registry title by chat_id when known).</summary>
    private void ResolveChatName(RawApiCallItemModel call)
    {
        if (call.TraceContext?.HasChatId == true && _chatRegistry.TryGetValue(call.TraceContext.ChatId, out var chat) &&
            !string.IsNullOrWhiteSpace(chat.Title) && call.ChatName != chat.Title)
            call.ChatName = chat.Title;
    }

    // ------------------------------------------------------------------ activation / live updates

    private void OnChatsViewActivityChanged()
    {
        if (!IsChatsViewActive) { CancelChatLoads(); return; }
        if (!_chatRegistryLoaded) _ = RefreshChatsAsync();
        else if (SelectedChatGroup is { Key: not NoChatKey } && _chatTraceCursor == null) _ = StartChatPageAsync();
        RebuildChatGroups();
        RebuildChatHistory(resetLimit: false);
        ChatHistoryReset?.Invoke();
    }

    /// <summary>Called after new API call summaries were added to <see cref="RecentApiCalls"/>.</summary>
    private void OnApiCallsAddedForChats(IReadOnlyList<RawApiCallItemModel> added)
    {
        foreach (var call in added) ResolveChatName(call);
        if (!IsChatsViewActive) return;
        // Coalesce bursts (spool loading delivers thousands of calls) into one refresh per second.
        _chatRefreshPending = true;
        _chatRefreshTimer ??= CreateChatRefreshTimer();
        if (!_chatRefreshTimer.IsEnabled) _chatRefreshTimer.Start();
    }

    private DispatcherTimer CreateChatRefreshTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_chatRefreshPending || !IsChatsViewActive) return;
            _chatRefreshPending = false;
            RebuildChatGroups();
            RebuildChatHistory(resetLimit: false);
        };
        return timer;
    }

    private void IngestChatTraceEvent(NoxChatTraceEvent trace)
    {
        if (trace.TraceContext?.HasChatId != true || string.IsNullOrEmpty(trace.EventId)) return;
        long chatId = trace.TraceContext.ChatId;

        if (SelectedChatGroup?.ChatId == chatId)
        {
            if (AddTraceRow(chatId, trace) && IsChatsViewActive)
            {
                OnApiCallsAddedForChats(Array.Empty<RawApiCallItemModel>());
            }
            return;
        }

        // Inactive chat: update compressed Zstd trace block in _chatCache if cached, without retaining raw rows
        var node = SelectedNode;
        string chatKey = ChatKey(chatId);
        if (node != null && _chatCache.TryGetTraceRows(node.Id, chatKey, out var cachedRows, out bool traceLoaded))
        {
            if (AppendTraceRowToList(cachedRows, trace))
            {
                _chatCache.PutTraceRows(node.Id, chatKey, cachedRows, traceLoaded);
            }
        }
    }

    private static bool AppendTraceRowToList(List<ChatTraceRowModel> rows, NoxChatTraceEvent trace, bool checkDuplicate = true)
    {
        string key = "event:" + trace.EventId;
        if (checkDuplicate && rows.Any(r => r.Key == key)) return false;
        string content = trace.Content ?? string.Empty;
        string? vmToolLabel = null;
        if (trace.Attributes.Count > 0)
        {
            var attrs = new List<string>(trace.Attributes.Count);
            foreach (var a in trace.Attributes)
            {
                if (string.Equals(a.Key, "name", StringComparison.Ordinal) &&
                    a.Value.StartsWith("vm:", StringComparison.OrdinalIgnoreCase))
                {
                    vmToolLabel = ChatTraceRowModel.FormatToolName(a.Value);
                    continue;
                }
                attrs.Add($"{a.Key}={a.Value}");
            }
            if (attrs.Count > 0)
                content += (content.Length > 0 ? "  " : string.Empty) + string.Join("  ", attrs);
        }
        if (!string.IsNullOrEmpty(vmToolLabel))
            content = content.Length > 0 ? $"{vmToolLabel}  {content}" : vmToolLabel;
        rows.Add(new ChatTraceRowModel
        {
            Key = key,
            TimestampUnixNano = trace.TimestampUnixNano,
            Kind = trace.Kind,
            TimestampText = FormatLocalTime(trace.TimestampUnixNano),
            Content = content.Length > 4000 ? content[..4000] + " …" : content,
        });
        return true;
    }

    private bool AddTraceRow(long chatId, NoxChatTraceEvent trace)
    {
        if (!_chatTraceRowKeys.Add("event:" + trace.EventId)) return false;
        if (!_chatTraceRows.TryGetValue(chatId, out var rows)) _chatTraceRows[chatId] = rows = new();
        return AppendTraceRowToList(rows, trace, checkDuplicate: false);
    }

    [RelayCommand]
    private Task OpenCallInRawAsync(RawApiCallItemModel? call) =>
        call == null ? Task.CompletedTask : OpenChatCallInRawAsync(call.CallId);

    private void ResetChatsState()
    {
        CancelChatLoads();
        CancelChatContentSearch();
        ClearChatViewCache();
        UpdateCachedChatSelection(null, null);
        _chatRegistry.Clear(); _chatTitleToId.Clear(); _chatGroupsByKey.Clear();
        _chatTraceRows.Clear(); _chatExtraCalls.Clear(); _chatHistoryMembers.Clear();
        _chatContentSearchMatchCallIds.Clear(); _chatContentSearchMatchEventKeys.Clear();
        ChatContentSearchQuery = string.Empty;
        ChatContentSearchStatus = string.Empty;
        IsChatContentSearchActive = false;
        _chatTraceSupported = null;
        _chatRegistryLoaded = false;
        _chatGroupsWithTraceSnapshot.Clear();
        ResetChatPaging();
        ++_chatRegistryRevision;
        _chatHistory.ReplaceAll(Array.Empty<object>()); ChatGroups.Clear();
        SelectedChatGroup = null;
        ChatListStatus = "Open this tab to load chats.";
        ChatHistoryStatus = "Select a chat.";
    }

    private void CancelChatLoads()
    {
        _chatCts.Cancel(); _chatCts.Dispose(); _chatCts = new();
        _chatDetailAttempted.Clear();
        _chatPageTask = null;
        IsChatPageLoading = false;
    }

    private void CancelChatContentSearch()
    {
        _chatSearchCts.Cancel(); _chatSearchCts.Dispose(); _chatSearchCts = new();
        IsChatContentSearching = false;
    }

    // ------------------------------------------------------------------ chat list

    [RelayCommand]
    public async Task RefreshChatsAsync()
    {
        await LoadChatRegistryCoreAsync();
        RebuildChatGroups();
        RebuildChatHistory(resetLimit: false);
        if (SelectedChatGroup != null && SelectedChatGroup.Key != NoChatKey)
        {
            CancelChatLoads();
            _chatGroupsWithTraceSnapshot.Remove(SelectedChatGroup.Key);
            ResetChatPaging();
            RebuildChatHistory(resetLimit: true);
            ChatHistoryReset?.Invoke();
            await StartChatPageAsync();
        }
    }

    internal async Task<int> LoadAllChatsAsync()
    {
        if (!await LoadChatRegistryCoreAsync())
            throw new InvalidOperationException(ChatListStatus);
        return _chatRegistry.Count;
    }

    private async Task<bool> LoadChatRegistryCoreAsync()
    {
        var node = SelectedNode;
        if (node == null) return false;
        var token = _historyCts.Token;
        int revision = ++_chatRegistryRevision;
        ChatListStatus = "Loading chat list…";
        try
        {
            var client = _nodeManager.GetClient(node);
            var chats = new Dictionary<long, NoxChatItem>();
            string cursor = string.Empty;
            var seenCursors = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                var response = await client.ListChatsAsync(new NoxListChatsRequest { NodeId = node.Id, Limit = 200, Cursor = cursor },
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token);
                if (token.IsCancellationRequested || SelectedNode != node || revision != _chatRegistryRevision) return false;
                foreach (var chat in response.Chats) chats[chat.ChatId] = chat;
                if (!response.PaginationSupported || response.NextCursor.Length == 0) break;
                if (!seenCursors.Add(response.NextCursor))
                    throw new InvalidOperationException("The chat list returned a repeated cursor.");
                cursor = response.NextCursor;
            }
            if (SelectedNode != node || revision != _chatRegistryRevision) return false;
            _chatRegistry.Clear();
            foreach (var pair in chats) _chatRegistry[pair.Key] = pair.Value;
            _chatTitleToId.Clear();
            foreach (var group in chats.Values.Where(c => !string.IsNullOrWhiteSpace(c.Title))
                         .GroupBy(c => c.Title.Trim(), StringComparer.OrdinalIgnoreCase))
                if (group.Count() == 1) _chatTitleToId[group.Key] = group.First().ChatId;
            foreach (var call in AllKnownCalls()) ResolveChatName(call);
            _chatRegistryLoaded = true;
            RebuildChatGroups();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (SelectedNode == node && revision == _chatRegistryRevision)
                ChatListStatus = $"Chat list unavailable ({ex.Message}); showing chats seen in loaded API calls.";
            return false;
        }
    }

    private IEnumerable<RawApiCallItemModel> AllKnownCalls() =>
        _chatExtraCalls.Count == 0 ? RecentApiCalls : RecentApiCalls.Concat(_chatExtraCalls.Values.Where(c => !_seenApiCallIds.Contains(c.CallId)));

    public void RebuildChatGroups()
    {
        var stats = new Dictionary<string, (int Count, long Last, string Name)>(StringComparer.Ordinal);
        foreach (var call in AllKnownCalls())
        {
            string key = ChatKeyOf(call);
            stats.TryGetValue(key, out var s);
            stats[key] = (s.Count + 1, Math.Max(s.Last, call.TimestampUnixNano), s.Name ?? call.ChatName);
        }
        var keys = new HashSet<string>(stats.Keys, StringComparer.Ordinal);
        foreach (long id in _chatRegistry.Keys) keys.Add(ChatKey(id));
        foreach (long id in _chatTraceRows.Keys) keys.Add(ChatKey(id));

        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            live.Add(key);
            stats.TryGetValue(key, out var s);
            long? chatId = key.StartsWith("id:", StringComparison.Ordinal) && long.TryParse(key.AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : null;
            NoxChatItem? reg = chatId.HasValue && _chatRegistry.TryGetValue(chatId.Value, out var r) ? r : null;
            string title = reg != null && !string.IsNullOrWhiteSpace(reg.Title) ? reg.Title
                : key == NoChatKey ? "(no chat — background calls)"
                : key.StartsWith("name:", StringComparison.Ordinal) ? key[5..] + "  (unverified)"
                : !string.IsNullOrWhiteSpace(s.Name) ? s.Name : "Chat " + chatId;

            // Count reflects loaded calls, probe's retained WAL per-chat call index, or SQLite bot message count
            int callCount = s.Count;
            if (reg != null)
            {
                if (reg.ApiCallCount > callCount) callCount = (int)reg.ApiCallCount;
                else if (callCount == 0 && reg.BotMessageCount > 0) callCount = (int)reg.BotMessageCount;
            }

            // Timestamp at the top must reflect the final message/call sent by the agent (never passive group message arrivals)
            long last = s.Last;
            if (reg != null && reg.LastAgentCallUnixNano > last)
            {
                last = reg.LastAgentCallUnixNano;
            }
            if (chatId.HasValue && _chatTraceRows.TryGetValue(chatId.Value, out var rows) && rows.Count > 0)
            {
                last = Math.Max(last, rows.Max(row => row.TimestampUnixNano));
            }
            // Only fall back to SQLite LastActiveUnixSec when no nanosecond agent call/trace timestamp is known
            if (last == 0 && reg != null && reg.LastActiveUnixSec > 0)
            {
                last = reg.LastActiveUnixSec * 1_000_000_000L;
            }

            if (!_chatGroupsByKey.TryGetValue(key, out var group))
                _chatGroupsByKey[key] = group = new ChatGroupModel { Key = key, ChatId = chatId };
            group.Title = title;
            group.ChatType = reg?.ChatType ?? (key == NoChatKey ? "system" : string.Empty);
            group.CallCount = callCount;
            group.LastActiveUnixNano = last;
        }
        foreach (string stale in _chatGroupsByKey.Keys.Where(k => !live.Contains(k)).ToList()) _chatGroupsByKey.Remove(stale);
        int totalKnownCalls = AllKnownCalls().Count();
        ChatListStatus = $"{_chatGroupsByKey.Count(g => g.Key != NoChatKey):N0} chats · {totalKnownCalls:N0} API calls indexed" +
            (_chatRegistry.Count == 0 ? " · chat list not loaded" : string.Empty);
        ApplyChatGroupFilter();
    }

    private void ApplyChatGroupFilter()
    {
        lock (ChatGroups)
        {
            string q = ChatFilter.Trim();
            var desired = _chatGroupsByKey.Values
                .Where(g => q.Length == 0 || g.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || g.MetaLine.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderBy(g => g.Key == NoChatKey) // background calls last
                .ThenByDescending(g => g.LastActiveUnixNano)
                .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var selected = SelectedChatGroup;
            var wanted = new HashSet<ChatGroupModel>(desired);
            // Reordering makes the ListBox drop/re-set its selection; that must not reload the inspected chat.
            _suppressChatSelection = true;
            try
            {
                for (int i = ChatGroups.Count - 1; i >= 0; i--)
                    if (!wanted.Contains(ChatGroups[i])) ChatGroups.RemoveAt(i);
                for (int i = 0; i < desired.Count; i++)
                {
                    if (i < ChatGroups.Count && ReferenceEquals(ChatGroups[i], desired[i])) continue;
                    int old = ChatGroups.IndexOf(desired[i]);
                    if (old >= 0) ChatGroups.Move(old, i); else ChatGroups.Insert(i, desired[i]);
                }
                if (selected != null && wanted.Contains(selected)) SelectedChatGroup = selected;
            }
            finally { _suppressChatSelection = false; }
            if (selected != null && !wanted.Contains(selected)) SelectedChatGroup = null; // filtered out: normal change
        }
    }

    // ------------------------------------------------------------------ history of the selected chat

    /// <summary>Raised right before older calls are prepended, so the view can keep its scroll position.</summary>
    public event Action? ChatOlderPrepending;

    [RelayCommand]
    private void LoadOlderChat() => LoadOlderChatHistory();

    /// <summary>Extends the window upwards; returns false when everything is already shown.</summary>
    public bool LoadOlderChatHistory()
    {
        if (!ChatHasOlder) return false;
        if (_hasMoreKnownChatCalls)
        {
            ChatOlderPrepending?.Invoke();
            _chatVisibleLimit += ChatOlderStep;
            RebuildChatHistory(resetLimit: false);
        }
        else
        {
            if (IsChatPageLoading) return false;
            _ = StartChatPageAsync(prepend: true);
        }
        return true;
    }

    private void RebuildChatHistory(bool resetLimit)
    {
        if (resetLimit) _chatVisibleLimit = ChatInitialWindow;
        var group = SelectedChatGroup;
        var node = SelectedNode;
        if (group == null || node == null)
        {
            ChatHistory.Clear(); _chatHistoryMembers.Clear(); ChatHasOlder = false;
            ChatHistoryStatus = "Select a chat.";
            return;
        }
        var allChatCalls = AllKnownCalls().Where(c => ChatKeyOf(c) == group.Key)
            .Where(c => _chatTraceFloor == null || c.TimestampUnixNano >= _chatTraceFloor || IsChatContentSearching)
            .OrderByDescending(c => c.TimestampUnixNano).ThenByDescending(c => c.CallId, StringComparer.Ordinal).ToList();

        bool filterBySearch = IsChatContentSearchActive && !string.IsNullOrWhiteSpace(ChatContentSearchQuery);
        var calls = filterBySearch
            ? allChatCalls.Where(c => _chatContentSearchMatchCallIds.Contains(c.CallId)).ToList()
            : allChatCalls;

        // Once database history is visible, retain all the intervening calls as live calls arrive.
        var shown = !filterBySearch && _chatDatabaseRows.Count > 0 ? calls : calls.Take(_chatVisibleLimit).ToList();
        _hasMoreKnownChatCalls = calls.Count > shown.Count;
        ChatHasOlder = _hasMoreKnownChatCalls || (!filterBySearch &&
            (HasMoreChatTrace(group) || (HasDatabaseHistory(group) && _chatDatabaseCursor != string.Empty)));
        var entries = new List<(long Ts, object Item)>(shown.Count);
        entries.AddRange(shown.Select(c => (c.TimestampUnixNano, (object)c)));
        int eventCount = 0;
        if (ChatShowTraceEvents && group.ChatId is long chatId && _chatTraceRows.TryGetValue(chatId, out var rows))
        {
            // Only events inside the time span of the visible calls (or all, when every call is shown).
            long floor = _chatTraceFloor ?? long.MinValue;
            if (!filterBySearch && _hasMoreKnownChatCalls && shown.Count > 0)
                floor = Math.Max(floor, shown[^1].TimestampUnixNano);
            foreach (var row in rows.Where(r => r.TimestampUnixNano >= floor))
            {
                if (filterBySearch && !_chatContentSearchMatchEventKeys.Contains(row.Key)) continue;
                entries.Add((row.TimestampUnixNano, row));
                eventCount++;
            }
        }
        // Chronological, like a chat: oldest at the top, newest at the bottom (the view opens at the bottom).
        var ordered = entries.OrderBy(e => e.Ts)
            .ThenBy(e => e.Item is RawApiCallItemModel call ? call.CallId : ((ChatTraceRowModel)e.Item).Key, StringComparer.Ordinal)
            .Select(e => e.Item).ToList();
        if (!filterBySearch && !_hasMoreKnownChatCalls && !HasMoreChatTrace(group) && _chatDatabaseRows.Count > 0)
        {
            if (ordered.Count > 0) ordered.Insert(0, DatabaseBoundary);
            ordered.InsertRange(0, _chatDatabaseRows);
        }
        SyncChatHistory(ordered, reset: resetLimit);
        ApplyReactionDiffsToChatBubbles();

        string trace = _chatTraceSupported == false ? " · probe has no per-chat trace index (only loaded calls shown)" : string.Empty;
        if (filterBySearch)
        {
            ChatHistoryStatus = $"Search matches: {shown.Count:N0} of {allChatCalls.Count:N0} calls" + (eventCount > 0 ? $" · {eventCount:N0} trace events" : string.Empty) + trace;
        }
        else
        {
            ChatHistoryStatus = $"{shown.Count:N0} of {calls.Count:N0} calls" + (eventCount > 0 ? $" · {eventCount:N0} trace events" : string.Empty) + trace;
        }
        if (_chatDatabaseRows.Count > 0 && !filterBySearch)
            ChatHistoryStatus += $" · {_chatDatabaseRows.Count:N0} database messages";
        if (_chatPageError.Length > 0)
            ChatHistoryStatus += " · " + _chatPageError;
    }

    // ------------------------------------------------------------------ chat content search

    private void RunLocalChatContentFilter(string rawQuery)
    {
        _chatContentSearchMatchCallIds.Clear();
        _chatContentSearchMatchEventKeys.Clear();
        string q = NormalizeApiFilter(rawQuery);
        if (string.IsNullOrEmpty(q))
        {
            IsChatContentSearchActive = false;
            ChatContentSearchStatus = string.Empty;
            return;
        }

        IsChatContentSearchActive = true;
        var group = SelectedChatGroup;
        var node = SelectedNode;
        if (group == null || node == null) return;

        var cachedPayloads = _chatCache.ReadCachedCallPayloads(node.Id, group.Key);
        int uncachedCount = 0;
        foreach (var call in AllKnownCalls().Where(c => ChatKeyOf(c) == group.Key))
        {
            if (MatchesChatCallQuery(node.Id, group.Key, call, q, cachedPayloads, out bool hadPayload))
            {
                _chatContentSearchMatchCallIds.Add(call.CallId);
            }
            else if (!hadPayload)
            {
                uncachedCount++;
            }
        }

        if (group.ChatId is long chatId && _chatTraceRows.TryGetValue(chatId, out var rows))
        {
            foreach (var row in rows)
            {
                if (FindLiteral(NormalizeApiFilter(row.Kind), q, false).Start >= 0 ||
                    FindLiteral(NormalizeApiFilter(row.Content), q, false).Start >= 0)
                {
                    _chatContentSearchMatchEventKeys.Add(row.Key);
                }
            }
        }

        int totalMatches = _chatContentSearchMatchCallIds.Count + _chatContentSearchMatchEventKeys.Count;
        ChatContentSearchStatus = uncachedCount > 0
            ? $"{totalMatches:N0} match(es) in Zstd cache ({uncachedCount:N0} uncached calls on probe — press Enter to search all)"
            : $"{totalMatches:N0} match(es) for \"{rawQuery.Trim()}\"";
    }

    private bool MatchesChatCallQuery(
        string nodeId,
        string groupKey,
        RawApiCallItemModel call,
        string normalizedQuery,
        IReadOnlyDictionary<string, (string RequestJson, string ResponseJson)>? predecodedChatPayloads,
        out bool hadPayload)
    {
        hadPayload = false;
        if (MatchesApiFilter(call, normalizedQuery))
        {
            hadPayload = true;
            return true;
        }

        if (call.IsDetailsLoaded && (!string.IsNullOrEmpty(call.RequestJson) || !string.IsNullOrEmpty(call.ResponseJson)))
        {
            hadPayload = true;
            if (FindLiteral(NormalizeApiFilter(call.RequestJson), normalizedQuery, false).Start >= 0 ||
                FindLiteral(NormalizeApiFilter(call.ResponseJson), normalizedQuery, false).Start >= 0)
                return true;
            if (call.HasParsedTurns && MatchesParsedTurns(call.ParsedTurns, normalizedQuery))
                return true;
            return false;
        }

        if (predecodedChatPayloads != null && predecodedChatPayloads.TryGetValue(call.CallId, out var cachedPair))
        {
            hadPayload = true;
            return MatchesRawOrToolCallPayloads(cachedPair.RequestJson, cachedPair.ResponseJson, normalizedQuery);
        }

        if (_chatCache.TryGetCallPlaintext(nodeId, groupKey, call.CallId, out string cachedReq, out string cachedResp))
        {
            hadPayload = true;
            return MatchesRawOrToolCallPayloads(cachedReq, cachedResp, normalizedQuery);
        }

        var record = _apiCache.GetRecord(nodeId, call.CallId);
        if (record != null && (!string.IsNullOrEmpty(record.RawRequestJson) || !string.IsNullOrEmpty(record.RawResponseJson)))
        {
            hadPayload = true;
            string reqText = FormatJsonForDisplay(record.RawRequestJson);
            string respText = FormatJsonForDisplay(record.RawResponseJson);
            if (MatchesRawOrToolCallPayloads(reqText, respText, normalizedQuery))
                return true;
        }

        return false;
    }

    internal static bool MatchesParsedTurns(IReadOnlyList<ParsedTurnItemModel> turns, string normalizedQuery)
    {
        for (int i = 0; i < turns.Count; i++)
        {
            var turn = turns[i];
            if (!string.IsNullOrEmpty(turn.ThoughtText) &&
                FindLiteral(NormalizeApiFilter(turn.ThoughtText), normalizedQuery, false).Start >= 0)
                return true;
            if (turn.HasChatEntries)
            {
                for (int j = 0; j < turn.ChatEntries.Count; j++)
                {
                    if (FindLiteral(NormalizeApiFilter(turn.ChatEntries[j].FullText), normalizedQuery, false).Start >= 0)
                        return true;
                }
            }
            else if (!string.IsNullOrEmpty(turn.Text) &&
                     FindLiteral(NormalizeApiFilter(turn.Text), normalizedQuery, false).Start >= 0)
                return true;
        }
        return false;
    }

    internal static bool MatchesRawOrToolCallPayloads(string? requestJson, string? responseJson, string normalizedQuery)
    {
        if (!string.IsNullOrEmpty(requestJson) &&
            FindLiteral(NormalizeApiFilter(requestJson), normalizedQuery, false).Start >= 0)
            return true;
        if (!string.IsNullOrEmpty(responseJson) &&
            FindLiteral(NormalizeApiFilter(responseJson), normalizedQuery, false).Start >= 0)
            return true;

        bool hasToolCalls = (!string.IsNullOrEmpty(requestJson) && requestJson.Contains("\"tool_calls\"", StringComparison.Ordinal)) ||
                            (!string.IsNullOrEmpty(responseJson) && responseJson.Contains("\"tool_calls\"", StringComparison.Ordinal));
        if (!hasToolCalls) return false;

        var parsed = NoxChatSessionParser.Parse(new RawApiCallItemModel
        {
            RequestJson = requestJson ?? string.Empty,
            ResponseJson = responseJson ?? string.Empty
        });
        return MatchesParsedTurns(parsed, normalizedQuery);
    }

    [RelayCommand]
    public async Task SearchChatHistoryAsync()
    {
        var group = SelectedChatGroup;
        var node = SelectedNode;
        string rawQuery = ChatContentSearchQuery?.Trim() ?? string.Empty;
        if (group == null || node == null || string.IsNullOrEmpty(rawQuery))
        {
            ClearChatHistorySearch();
            return;
        }

        CancelChatContentSearch();
        var token = _chatSearchCts.Token;
        IsChatContentSearching = true;
        IsChatContentSearchActive = true;

        try
        {
            // Ensure all retained trace summaries for this chat are loaded first
            if (group.Key != NoChatKey)
            {
                if (_chatPageTask != null) await _chatPageTask;
                while (!token.IsCancellationRequested && SelectedChatGroup == group && HasMoreChatTrace(group))
                    if (!await StartChatPageAsync(traceOnly: true)) break;
            }
            if (token.IsCancellationRequested || SelectedNode != node || SelectedChatGroup != group) return;

            string q = NormalizeApiFilter(rawQuery);
            var chatCalls = AllKnownCalls().Where(c => ChatKeyOf(c) == group.Key)
                .OrderByDescending(c => c.TimestampUnixNano).ToList();

            _chatContentSearchMatchCallIds.Clear();
            _chatContentSearchMatchEventKeys.Clear();

            if (group.ChatId is long chatId && _chatTraceRows.TryGetValue(chatId, out var rows))
            {
                foreach (var row in rows)
                {
                    if (FindLiteral(NormalizeApiFilter(row.Kind), q, false).Start >= 0 ||
                        FindLiteral(NormalizeApiFilter(row.Content), q, false).Start >= 0)
                    {
                        _chatContentSearchMatchEventKeys.Add(row.Key);
                    }
                }
            }

            int scanned = 0;
            var client = _nodeManager.GetClient(node);
            var zstdBatch = new List<RawApiCallItemModel>(16);
            var predecodedChatPayloads = _chatCache.ReadCachedCallPayloads(node.Id, group.Key);

            void FlushSearchBatch()
            {
                if (zstdBatch.Count == 0) return;
                _chatCache.PutChatCalls(node.Id, group.Key, zstdBatch);
                foreach (var prepared in zstdBatch) DisposeImages(prepared);
                zstdBatch.Clear();
            }

            foreach (var call in chatCalls)
            {
                token.ThrowIfCancellationRequested();
                scanned++;
                if (MatchesChatCallQuery(node.Id, group.Key, call, q, predecodedChatPayloads, out bool hadPayload))
                {
                    _chatContentSearchMatchCallIds.Add(call.CallId);
                    continue;
                }

                if (!hadPayload)
                {
                    try
                    {
                        var fullRec = await Task.Run(async () =>
                            await client.GetApiCallDetailAsync(
                                new NoxApiCallDetailRequest { NodeId = node.Id, CallId = call.CallId },
                                deadline: DateTime.UtcNow.AddSeconds(10),
                                cancellationToken: token).ResponseAsync.ConfigureAwait(false), token);
                        if (fullRec != null && !string.IsNullOrEmpty(fullRec.CallId))
                        {
                            var prepared = await Task.Run(() => PrepareDetails(call, fullRec, token), token);
                            zstdBatch.Add(prepared);
                            if (zstdBatch.Count >= 16)
                            {
                                await Task.Run(FlushSearchBatch, token);
                            }

                            if (FindLiteral(NormalizeApiFilter(prepared.RequestJson), q, false).Start >= 0 ||
                                FindLiteral(NormalizeApiFilter(prepared.ResponseJson), q, false).Start >= 0 ||
                                FindLiteral(NormalizeApiFilter(fullRec.ErrorMessage), q, false).Start >= 0 ||
                                (prepared.HasParsedTurns && MatchesParsedTurns(prepared.ParsedTurns, q)))
                            {
                                _chatContentSearchMatchCallIds.Add(call.CallId);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        foreach (var p in zstdBatch) DisposeImages(p);
                        zstdBatch.Clear();
                        throw;
                    }
                    catch { }
                }

                if (scanned % 16 == 0)
                {
                    await Task.Run(FlushSearchBatch, token);
                    int currentMatches = _chatContentSearchMatchCallIds.Count + _chatContentSearchMatchEventKeys.Count;
                    ChatContentSearchStatus = $"Searching {scanned:N0}/{chatCalls.Count:N0} calls ({currentMatches:N0} matches)…";
                    RebuildChatHistory(resetLimit: false);
                }
            }

            await Task.Run(FlushSearchBatch, token);
            _chatCache.FlushDecodedBlocks(node.Id, group.Key);

            int finalMatches = _chatContentSearchMatchCallIds.Count + _chatContentSearchMatchEventKeys.Count;
            ChatContentSearchStatus = $"Found {finalMatches:N0} match(es) across {chatCalls.Count:N0} calls for \"{rawQuery}\".";
            RebuildChatHistory(resetLimit: true);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsChatContentSearching = false;
            }
        }
    }

    [RelayCommand]
    public void ClearChatHistorySearch()
    {
        CancelChatContentSearch();
        ChatContentSearchQuery = string.Empty;
        _chatContentSearchMatchCallIds.Clear();
        _chatContentSearchMatchEventKeys.Clear();
        IsChatContentSearchActive = false;
        ChatContentSearchStatus = string.Empty;
        if (SelectedNode != null && SelectedChatGroup != null)
        {
            _chatCache.FlushDecodedBlocks(SelectedNode.Id, SelectedChatGroup.Key);
        }
        RebuildChatHistory(resetLimit: false);
    }

    /// <summary>
    /// Batched update of ChatHistory so switching chats fires 1 Reset, prepending older items fires 1
    /// range Add at index 0, and appending live items fires 1 range Add at the end.
    /// </summary>
    private void SyncChatHistory(List<object> desired, bool reset = false)
    {
        if (reset || _chatHistory.Count == 0 || desired.Count == 0)
        {
            _chatHistoryMembers.Clear();
            foreach (var item in desired) _chatHistoryMembers.Add(item);
            _chatHistory.ReplaceAll(desired);
            return;
        }

        // Fast path 1: pure prepend at index 0 (LoadOlderChatHistory) — existing items are a contiguous suffix of desired
        if (desired.Count > _chatHistory.Count)
        {
            int prependCount = desired.Count - _chatHistory.Count;
            bool isPurePrepend = true;
            for (int i = 0; i < _chatHistory.Count; i++)
            {
                if (!ReferenceEquals(_chatHistory[i], desired[prependCount + i]))
                {
                    isPurePrepend = false;
                    break;
                }
            }
            if (isPurePrepend)
            {
                var prefix = desired.GetRange(0, prependCount);
                foreach (var item in prefix) _chatHistoryMembers.Add(item);
                _chatHistory.InsertRange(0, prefix);
                return;
            }

            // Fast path 2: pure append at the end (live arrivals) — existing items are a contiguous prefix of desired
            bool isPureAppend = true;
            for (int i = 0; i < _chatHistory.Count; i++)
            {
                if (!ReferenceEquals(_chatHistory[i], desired[i]))
                {
                    isPureAppend = false;
                    break;
                }
            }
            if (isPureAppend)
            {
                var suffix = desired.GetRange(_chatHistory.Count, desired.Count - _chatHistory.Count);
                foreach (var item in suffix) _chatHistoryMembers.Add(item);
                _chatHistory.AddRange(suffix);
                return;
            }
        }

        // Check if already identical
        if (desired.Count == _chatHistory.Count)
        {
            bool identical = true;
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(_chatHistory[i], desired[i])) { identical = false; break; }
            }
            if (identical) return;
        }

        // If the diff is large (e.g. switching chats without resetLimit or toggling search/trace), bulk replace in 1 pass
        var wanted = new HashSet<object>(desired, ReferenceEqualityComparer.Instance);
        int changes = 0;
        for (int i = 0; i < _chatHistory.Count; i++)
            if (!wanted.Contains(_chatHistory[i])) changes++;
        for (int i = 0; i < desired.Count; i++)
            if (!_chatHistoryMembers.Contains(desired[i])) changes++;
        if (changes > 16)
        {
            _chatHistoryMembers.Clear();
            foreach (var item in desired) _chatHistoryMembers.Add(item);
            _chatHistory.ReplaceAll(desired);
            return;
        }

        for (int i = _chatHistory.Count - 1; i >= 0; i--)
            if (!wanted.Contains(_chatHistory[i])) { _chatHistoryMembers.Remove(_chatHistory[i]); _chatHistory.RemoveAt(i); }
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < _chatHistory.Count && ReferenceEquals(_chatHistory[i], desired[i])) continue;
            if (_chatHistoryMembers.Contains(desired[i]))
            {
                int old = _chatHistory.IndexOf(desired[i]);
                if (old >= 0) { _chatHistory.Move(old, i); continue; }
            }
            _chatHistory.Insert(i, desired[i]);
            _chatHistoryMembers.Add(desired[i]);
        }
    }

    private static Task RunOnUiAsync(Action action, DispatcherPriority priority = default)
    {
        if (Dispatcher.UIThread.CheckAccess() || Avalonia.Application.Current == null)
        {
            action();
            return Task.CompletedTask;
        }
        return Dispatcher.UIThread.InvokeAsync(action, priority).GetTask();
    }

    public void LoadRealizedChatCalls(IEnumerable<RawApiCallItemModel> calls)
    {
        if (!IsChatsViewActive || SelectedNode is not { } node || SelectedChatGroup is not { } group) return;
        var pending = calls.Where(c => !c.IsDetailsLoaded && _chatHistoryMembers.Contains(c) && _chatDetailAttempted.Add(c))
            .ToArray();
        if (pending.Length > 0) _ = LoadChatCallDetailsAsync(node, group, pending, _chatCts.Token);
    }

    private async Task LoadChatCallDetailsAsync(NoxNodeModel node, ChatGroupModel group,
        RawApiCallItemModel[] pending, CancellationToken token)
    {
        foreach (var wave in pending.Chunk(ChatFirstDetailWaveSize))
        {
            if (token.IsCancellationRequested) return;
            var prepared = await Task.WhenAll(wave.Select(call => Task.Run(async () =>
            {
                bool entered = false;
                try
                {
                    await _chatDetailSlots.WaitAsync(token).ConfigureAwait(false);
                    entered = true;
                    await _chatCacheSelectionTask.WaitAsync(token).ConfigureAwait(false);
                    var restored = new RawApiCallItemModel { CallId = call.CallId };
                    if (_chatCache.TryRestoreSingleCall(node.Id, group.Key, restored))
                        return (call, restored, true);

                    var record = _apiCache.GetRecord(node.Id, call.CallId);
                    if (record == null || (string.IsNullOrWhiteSpace(record.RawRequestJson) && string.IsNullOrWhiteSpace(record.RawResponseJson)))
                    {
                        record = await _nodeManager.GetClient(node).GetApiCallDetailAsync(
                            new NoxApiCallDetailRequest { NodeId = node.Id, CallId = call.CallId },
                            deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync.ConfigureAwait(false);
                    }
                    if (record?.CallId != call.CallId) return (call, (RawApiCallItemModel?)null, false);
                    return (call, PrepareDetails(call, record, token), false);
                }
                catch (Exception) { return (call, (RawApiCallItemModel?)null, false); }
                finally { if (entered) _chatDetailSlots.Release(); }
            }))).ConfigureAwait(false);

            await RunOnUiAsync(() =>
            {
                bool current = !token.IsCancellationRequested && SelectedNode == node && SelectedChatGroup == group;
                bool changed = current && prepared.Any(pair => pair.Item2 != null &&
                    !pair.Item1.IsDetailsLoaded && _chatHistoryMembers.Contains(pair.Item1));
                if (changed) ChatDetailsChanging?.Invoke();
                foreach (var (target, details, _) in prepared)
                {
                    if (details == null)
                    {
                        if (current) target.IsChatPayloadUnavailable = true;
                        continue;
                    }
                    if (!current || target.IsDetailsLoaded || !_chatHistoryMembers.Contains(target))
                    {
                        if (current && !target.IsDetailsLoaded) _chatDetailAttempted.Remove(target);
                        DisposeImages(details);
                        continue;
                    }
                    ApplyPreparedDetails(target, details);
                }
                if (changed) ApplyReactionDiffsToChatBubbles();
            }, DispatcherPriority.Background).ConfigureAwait(false);

            // Prepared models share image bytes with the displayed rows. Compression only
            // reads those bytes, including when the user has since left the chat.
            var cacheable = prepared.Where(pair => !pair.Item3 && pair.Item2 != null).Select(pair => pair.Item2!).ToArray();
            if (cacheable.Length > 0 && !token.IsCancellationRequested)
                await Task.Run(() => _chatCache.PutChatCalls(node.Id, group.Key, cacheable)).ConfigureAwait(false);
        }
    }

    public event Action? ChatDetailsChanging;

    /// <summary>Formats JSON, decodes images and parses turns on a detached copy (safe off the UI thread).</summary>
    internal static RawApiCallItemModel PrepareDetails(RawApiCallItemModel call, NoxRawApiCallRecord record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var copy = new RawApiCallItemModel
        {
            CallId = call.CallId, Caller = call.Caller, Model = call.Model, ChatName = call.ChatName,
            TimestampText = call.TimestampText, TimestampUnixNano = call.TimestampUnixNano, DurationMs = call.DurationMs,
            PromptTokens = call.PromptTokens, CompletionTokens = call.CompletionTokens, CachedTokens = call.CachedTokens,
            BaseUrl = call.BaseUrl, Temperature = call.Temperature, ErrorMessage = call.ErrorMessage,
            TraceContext = call.TraceContext,
        };
        PopulateItemDetails(copy, record);
        token.ThrowIfCancellationRequested();
        return copy;
    }

    internal static void ApplyPreparedDetails(RawApiCallItemModel target, RawApiCallItemModel prepared)
    {
        target.RequestJson = prepared.RequestJson;
        target.ResponseJson = prepared.ResponseJson;
        target.ReplaceImages(prepared.Images.ToArray());
        target.ReplaceParsedTurns(prepared.ParsedTurns.ToArray());
        target.IsAgentMode = prepared.IsAgentMode;
        if (string.IsNullOrEmpty(target.ChatName) && !string.IsNullOrEmpty(prepared.ChatName)) target.ChatName = prepared.ChatName;
        target.IsDetailsLoaded = true;
    }

    /// <summary>
    /// Propagates chronological <c>[REACTIONS #ID]</c> diff entries (from later agy warm turns) onto
    /// matching message bubbles in the visible chat history while keeping the diff entries intact.
    /// </summary>
    internal void ApplyReactionDiffsToChatBubbles()
    {
        Dictionary<long, string>? latestByMsgId = null;
        foreach (var item in _chatHistory)
        {
            if (item is not RawApiCallItemModel call || !call.HasParsedTurns) continue;
            foreach (var turn in call.ParsedTurns)
            {
                if (!turn.HasChatEntries) continue;
                foreach (var entry in turn.ChatEntries)
                {
                    if (entry.MessageId is long mid && entry.HasReactions)
                    {
                        (latestByMsgId ??= new())[mid] = entry.ReactionsText;
                    }
                    else if (string.Equals(entry.Header, "[CONTEXT DIFF]", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var (diffMid, rxText) in NoxChatSessionParser.ExtractReactionDiffs(entry.Body))
                        {
                            (latestByMsgId ??= new())[diffMid] = rxText;
                        }
                    }
                    else if (entry.IsBot && !entry.IsFailed &&
                             string.Equals(entry.ActionKind, "react", StringComparison.Ordinal) &&
                             entry.TargetMessageId is long targetId &&
                             !string.IsNullOrWhiteSpace(entry.Body))
                    {
                        latestByMsgId ??= new();
                        latestByMsgId.TryGetValue(targetId, out var existing);
                        latestByMsgId[targetId] = MergeBotReaction(existing, entry.Body.Trim());
                    }
                }
            }
        }

        if (latestByMsgId == null || latestByMsgId.Count == 0) return;

        foreach (var item in _chatHistory)
        {
            if (item is not RawApiCallItemModel call || !call.HasParsedTurns) continue;
            foreach (var turn in call.ParsedTurns)
            {
                if (!turn.HasChatEntries) continue;
                foreach (var entry in turn.ChatEntries)
                {
                    if (entry.MessageId is long mid && latestByMsgId.TryGetValue(mid, out var rxText))
                    {
                        entry.SetReactions(rxText);
                    }
                }
            }
        }
    }

    private static string MergeBotReaction(string? existing, string emoji)
    {
        if (string.IsNullOrWhiteSpace(existing))
            return $"{emoji} Nox (You)";

        var parts = existing.Split(';', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].Trim();
            if (part.StartsWith(emoji, StringComparison.Ordinal) &&
                (part.Length == emoji.Length || char.IsWhiteSpace(part[emoji.Length])))
            {
                if (part.Contains("(You)", StringComparison.OrdinalIgnoreCase))
                    return existing;
                parts[i] = part.Length == emoji.Length ? $"{emoji} Nox (You)" : $"{part}, Nox (You)";
                return string.Join("; ", parts.Select(p => p.Trim()));
            }
        }
        return $"{existing.TrimEnd(';', ' ')}; {emoji} Nox (You)";
    }

    private static void DisposeImages(RawApiCallItemModel prepared)
    {
        foreach (var img in prepared.Images) img.Preview?.Dispose();
    }

    private void ResetChatPaging()
    {
        _chatTraceCursor = null;
        _chatTraceFloor = null;
        _chatDatabaseCursor = null;
        _chatDatabaseBefore = 0;
        _chatDatabaseRows.Clear();
        _chatPageTask = null;
        _chatPageError = string.Empty;
        IsChatPageLoading = false;
    }

    private bool HasMoreChatTrace(ChatGroupModel group) =>
        group.Key != NoChatKey && _chatTraceSupported != false && _chatTraceCursor != string.Empty;

    private bool HasDatabaseHistory(ChatGroupModel group) =>
        group.ChatId is long id && (!_chatRegistryLoaded || _chatRegistry.ContainsKey(id));

    private Task<bool> StartChatPageAsync(bool prepend = false, bool traceOnly = false)
    {
        if (_chatPageTask is { IsCompleted: false }) return _chatPageTask;
        if (SelectedNode is not { } node || SelectedChatGroup is not { } group)
            return Task.FromResult(false);
        return _chatPageTask = LoadChatPageAsync(node, group, prepend, traceOnly, _chatCts.Token);
    }

    private async Task<bool> LoadChatPageAsync(NoxNodeModel node, ChatGroupModel group, bool prepend,
        bool traceOnly, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && SelectedNode == node && SelectedChatGroup == group;
        IsChatPageLoading = true;
        _chatPageError = string.Empty;
        try
        {
            var client = _nodeManager.GetClient(node);
            bool traceRequested = HasMoreChatTrace(group);
            if (traceRequested && _chatTraceCursor == null && group.ChatId is long cachedChatId &&
                _chatGroupsWithTraceSnapshot.Contains(group.Key))
            {
                var snapshot = await Task.Run(async () =>
                {
                    await _chatCacheSelectionTask.WaitAsync(token).ConfigureAwait(false);
                    bool found = _chatCache.TryGetTraceRows(node.Id, group.Key, out var rows, out bool complete);
                    return (Rows: rows, Complete: found && complete);
                }, token);
                if (!Current()) return false;
                if (snapshot.Rows.Count > 0)
                {
                    if (!_chatTraceRows.TryGetValue(cachedChatId, out var rows))
                        _chatTraceRows[cachedChatId] = rows = new();
                    foreach (var row in snapshot.Rows)
                        if (_chatTraceRowKeys.Add(row.Key)) rows.Add(row);
                }
                if (snapshot.Complete)
                {
                    _chatTraceCursor = string.Empty;
                    RebuildChatHistory(resetLimit: false);
                }
            }
            if (HasMoreChatTrace(group))
            {
                // ID-bearing calls are isolated by ID. Include legacy title-only calls only
                // when the full registry establishes an unambiguous match.
                string title = group.Key.StartsWith("name:", StringComparison.Ordinal) ? group.Key[5..]
                    : _chatTitleToId.TryGetValue(group.Title.Trim(), out long id) && id == group.ChatId
                        ? group.Title : string.Empty;
                string cursor = _chatTraceCursor ?? string.Empty;
                var calls = new List<NoxRawApiCallRecord>();
                var events = new List<NoxChatTraceEvent>();
                NoxChatTraceResponse? response = null;
                try
                {
                    do
                    {
                        var request = new NoxChatTraceRequest
                        {
                            NodeId = node.Id, ChatName = title, Cursor = cursor,
                            Limit = ChatOlderStep, NewestFirst = true
                        };
                        if (group.ChatId is long chatId) request.ChatId = chatId;
                        response = await client.QueryChatTraceAsync(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token);
                        if (!Current()) return false;
                        calls.AddRange(response.Calls);
                        events.AddRange(response.Events);
                        cursor = NextChatCursor(cursor, response.NextCursor);
                        // Older probes send ascending pages. Collect their summaries before showing any.
                    } while (!response.NewestFirst && cursor.Length > 0);
                    _chatTraceSupported = true;
                }
                catch (RpcException ex) when (ex.StatusCode == StatusCode.Unimplemented)
                {
                    if (!Current()) return false;
                    _chatTraceSupported = false;
                    cursor = string.Empty;
                }

                var models = calls.Count == 0 ? Array.Empty<RawApiCallItemModel>()
                    : await Task.Run(() => calls.Select(record => BuildApiCallItemModel(record)).ToArray(), token);
                if (!Current()) return false;
                if (prepend && (models.Length > 0 || events.Count > 0)) ChatOlderPrepending?.Invoke();
                foreach (var item in models)
                {
                    if (string.IsNullOrEmpty(item.CallId) || _seenApiCallIds.Contains(item.CallId) ||
                        _chatExtraCalls.ContainsKey(item.CallId) || ChatKeyOf(item) != group.Key) continue;
                    ResolveChatName(item);
                    _chatExtraCalls[item.CallId] = item;
                }
                foreach (var ev in events)
                    if (group.ChatId is long chatId && ev.TraceContext?.HasChatId == true &&
                        ev.TraceContext.ChatId == chatId && ev.EventId.Length > 0)
                        AddTraceRow(chatId, ev);
                _chatTraceCursor = cursor;
                _chatTraceFloor = cursor.Length > 0
                    ? calls.Select(c => c.TimestampUnixNano).Concat(events.Select(e => e.TimestampUnixNano)).DefaultIfEmpty().Min()
                    : null;
                if (prepend && (models.Length > 0 || events.Count > 0)) _chatVisibleLimit += ChatOlderStep;
                if (models.Length > 0 || events.Count > 0) RebuildChatGroups();
                RebuildChatHistory(resetLimit: false);
            }

            if (!traceOnly && HasDatabaseHistory(group) && group.ChatId is long databaseChatId && !HasMoreChatTrace(group) &&
                !_hasMoreKnownChatCalls && _chatDatabaseCursor != string.Empty &&
                (!traceRequested || ChatHistory.Count == 0))
            {
                if (_chatDatabaseCursor == null)
                {
                    long firstCall = AllKnownCalls().Where(call => ChatKeyOf(call) == group.Key && call.TimestampUnixNano > 0)
                        .Select(call => call.TimestampUnixNano).DefaultIfEmpty().Min();
                    _chatDatabaseBefore = firstCall / 1_000_000_000L;
                }
                var cursor = _chatDatabaseCursor ?? string.Empty;
                var rows = new List<ChatDatabaseRow>();
                NoxChatHistoryResponse response;
                do
                {
                    response = await client.GetChatHistoryAsync(new NoxChatHistoryRequest
                    {
                        NodeId = node.Id, ChatId = databaseChatId, Limit = ChatOlderStep,
                        Paged = true, IncludeArchived = true, NewestFirst = true,
                        BeforeUnixSec = _chatDatabaseBefore, Cursor = cursor
                    }, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token);
                    if (!Current()) return false;
                    rows.AddRange(response.Messages.Where(m => m.ChatId == databaseChatId &&
                        (_chatDatabaseBefore == 0 || m.CreatedAtUnixSec < _chatDatabaseBefore)).Select(m => new ChatDatabaseRow(m)));
                    cursor = NextChatCursor(cursor, response.NextCursor);
                } while (!response.NewestFirst && cursor.Length > 0);
                if (prepend && rows.Count > 0) ChatOlderPrepending?.Invoke();
                _chatDatabaseRows.InsertRange(0, rows.OrderBy(m => m.Id));
                _chatDatabaseCursor = cursor;
                RebuildChatHistory(resetLimit: false);
            }
            return Current();
        }
        catch (OperationCanceledException) { return false; }
        catch (RpcException ex) when (Current())
        {
            _chatPageError = ex.StatusCode == StatusCode.Unimplemented
                ? "Database history is unavailable on this probe." : $"History load failed ({ex.Status.Detail}). Use Refresh to restart paging.";
            if (ex.StatusCode == StatusCode.Unimplemented) _chatDatabaseCursor = string.Empty;
            RebuildChatHistory(resetLimit: false);
            return false;
        }
        catch (Exception ex)
        {
            if (Current())
            {
                _chatPageError = $"History unavailable ({ex.Message}).";
                _chatDatabaseCursor = string.Empty;
                RebuildChatHistory(resetLimit: false);
            }
            return false;
        }
        finally
        {
            if (Current()) IsChatPageLoading = false;
        }
    }

    private static string NextChatCursor(string current, string next) =>
        current == next ? string.Empty : next;

    private static string FormatLocalTime(long unixNano) => unixNano > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(unixNano / 1_000_000).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
        : string.Empty;
}
