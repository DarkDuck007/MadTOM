using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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

public enum LabScoreTier
{
    Unscored,
    Low,
    Medium,
    High
}

public sealed record LabParseResult<T>(bool Ok, T? Data, string Error)
{
    public static LabParseResult<T> Success(T data) => new(true, data, string.Empty);
    public static LabParseResult<T> Fail(string error) => new(false, default, error);
}

public sealed record LabFlagBadge(string Name, bool Enabled)
{
    public string DisplayText => $"{Name}: {(Enabled ? "ON" : "OFF")}";
}

public sealed record LabScorerMeta(string Kind, int Version, string ModelPath, bool ModelFileExists)
{
    public string Summary => string.IsNullOrWhiteSpace(Kind) ? "—" : $"{Kind} v{Version.ToString(CultureInfo.InvariantCulture)}";
    public string ModelStatusText => ModelFileExists ? "model file present" : "fallback (model missing)";
}

public sealed record LabScorerInfoData(
    LabScorerMeta Scorer,
    IReadOnlyList<LabFlagBadge> Flags,
    int LabMaxMessages,
    int LabMaxTextChars);

public sealed record LabFeatureContribution(string Feature, double Weight)
{
    public string WeightText => (Weight >= 0 ? "+" : string.Empty) + Weight.ToString("0.000", CultureInfo.InvariantCulture);
    public bool IsPositive => Weight > 0;
    public bool IsNegative => Weight < 0;
}

public sealed record LabTextScoreData(
    LabScorerMeta? Scorer,
    double? Score,
    string ScoreText,
    double BarValue,
    LabScoreTier Tier,
    IReadOnlyList<string> FlagNames,
    string Rule,
    IReadOnlyList<LabFeatureContribution> TopFeatures,
    string Normalized,
    double ElapsedMs)
{
    public bool HasRule => !string.IsNullOrWhiteSpace(Rule);
    public bool HasFlags => FlagNames.Count > 0;
    public bool HasTopFeatures => TopFeatures.Count > 0;
    public bool IsScoreLow => Tier == LabScoreTier.Low;
    public bool IsScoreMid => Tier == LabScoreTier.Medium;
    public bool IsScoreHigh => Tier == LabScoreTier.High;
    public bool IsScoreNone => Tier == LabScoreTier.Unscored;
    public string ElapsedText => $"{ElapsedMs.ToString("0.##", CultureInfo.InvariantCulture)} ms";
}

public sealed record LabChatScoreItem(
    long RowId,
    long MessageId,
    long UserId,
    string Sender,
    bool IsBot,
    long Ts,
    string FullText,
    string PreviewText,
    double? Score,
    string ScoreText,
    LabScoreTier Tier,
    IReadOnlyList<string> FlagNames,
    string FlagsSummary,
    string Rule,
    IReadOnlyList<LabFeatureContribution> TopFeatures)
{
    public string DisplaySender => string.IsNullOrWhiteSpace(Sender) ? $"uid:{UserId.ToString(CultureInfo.InvariantCulture)}" : Sender;
    public bool HasFlags => FlagNames.Count > 0;
    public bool HasRule => !string.IsNullOrWhiteSpace(Rule);
    public bool HasTopFeatures => TopFeatures.Count > 0;
    public bool IsScoreLow => Tier == LabScoreTier.Low;
    public bool IsScoreMid => Tier == LabScoreTier.Medium;
    public bool IsScoreHigh => Tier == LabScoreTier.High;
    public bool IsScoreNone => Tier == LabScoreTier.Unscored;
}

public sealed record LabChatScoreSummary(
    int Messages,
    int Scored,
    int Unscored,
    double? Mean,
    int Kept,
    double InfoMass,
    double KeepThreshold,
    double BotKeepThreshold)
{
    public string SummaryLine
    {
        get
        {
            string meanText = Mean.HasValue ? Mean.Value.ToString("0.000", CultureInfo.InvariantCulture) : "—";
            return $"Messages: {Messages} ({Scored} scored, {Unscored} unscored) · Mean: {meanText} · Kept: {Kept} · Info mass: {InfoMass.ToString("0.000", CultureInfo.InvariantCulture)} · Thresholds: user≥{KeepThreshold.ToString("0.00", CultureInfo.InvariantCulture)}, bot≥{BotKeepThreshold.ToString("0.00", CultureInfo.InvariantCulture)}";
        }
    }
}

public sealed record LabChatScoresData(
    LabScorerMeta? Scorer,
    long ChatId,
    IReadOnlyList<LabChatScoreItem> Items,
    LabChatScoreSummary Summary,
    double ElapsedMs)
{
    public string ElapsedText => $"{ElapsedMs.ToString("0.##", CultureInfo.InvariantCulture)} ms";
}

public sealed record LabCountBadge(string Label, int Count, string KindKey)
{
    public string DisplayText => $"{Label}: {Count.ToString(CultureInfo.InvariantCulture)}";
    public bool IsHealthy => KindKey is "normal" or "member" or "join";
    public bool IsWarning => KindKey is "sparse" or "left";
    public bool IsCritical => KindKey is "oversized" or "kicked" or "leave";
    public bool IsMuted => !IsHealthy && !IsWarning && !IsCritical;
}

public sealed record LabSegmentCard(
    long FirstRowId,
    long LastRowId,
    long StartTs,
    long EndTs,
    string Kind,
    string CloseReason,
    double InfoMass,
    int OwnedCount,
    int ContextCount,
    string Rendered,
    bool IsArchived)
{
    public string RowsRangeText => $"rows {FirstRowId.ToString(CultureInfo.InvariantCulture)}..{LastRowId.ToString(CultureInfo.InvariantCulture)}";
    public string InfoMassText => $"mass {InfoMass.ToString("0.000", CultureInfo.InvariantCulture)}";
    public string CountsText => $"owned {OwnedCount.ToString(CultureInfo.InvariantCulture)} · ctx {ContextCount.ToString(CultureInfo.InvariantCulture)}";
    public bool HasRendered => !string.IsNullOrWhiteSpace(Rendered);
    public bool IsNormal => string.Equals(Kind, "normal", StringComparison.OrdinalIgnoreCase);
    public bool IsSparse => string.Equals(Kind, "sparse", StringComparison.OrdinalIgnoreCase);
    public bool IsSkipped => string.Equals(Kind, "skipped", StringComparison.OrdinalIgnoreCase);
    public bool IsOversized => string.Equals(Kind, "oversized", StringComparison.OrdinalIgnoreCase);
}

public sealed record LabSegmentsPreviewData(
    LabScorerMeta? Scorer,
    long ChatId,
    int Messages,
    IReadOnlyList<LabCountBadge> Kinds,
    IReadOnlyList<LabSegmentCard> Segments,
    long CursorRowId,
    int PendingCount,
    double ElapsedMs)
{
    public string MetaLine => $"{Messages} messages · {Segments.Count} segments · cursor {CursorRowId} · {ElapsedMs.ToString("0.##", CultureInfo.InvariantCulture)} ms";
}

public sealed record LabMembershipGroupRow(long ChatId, string Title, string BotStatus, string BotStatusAt)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? ChatId.ToString(CultureInfo.InvariantCulture) : Title;
    public bool IsMember => string.Equals(BotStatus, "member", StringComparison.OrdinalIgnoreCase);
    public bool IsLeft => string.Equals(BotStatus, "left", StringComparison.OrdinalIgnoreCase);
    public bool IsKicked => string.Equals(BotStatus, "kicked", StringComparison.OrdinalIgnoreCase);
    public bool IsUnknown => !IsMember && !IsLeft && !IsKicked;
}

public sealed record LabMembershipEventRow(
    long Id,
    long ChatId,
    long UserId,
    string Kind,
    string Source,
    long AtRowId,
    string AtTs)
{
    public bool IsJoin => string.Equals(Kind, "join", StringComparison.OrdinalIgnoreCase);
    public bool IsLeave => string.Equals(Kind, "leave", StringComparison.OrdinalIgnoreCase);
}

public sealed record LabMembershipData(
    IReadOnlyList<LabCountBadge> BotStatusCounts,
    IReadOnlyList<LabCountBadge> EventCounts,
    IReadOnlyList<LabMembershipGroupRow> Groups,
    IReadOnlyList<LabMembershipEventRow> Events);

public sealed record LabEvalStageRow(string Name, long Done, long Total, string State)
{
    public double ProgressFraction => Total > 0 ? Math.Clamp((double)Done / Total, 0.0, 1.0) : 0.0;
    public string ProgressText => Total > 0
        ? $"{Done.ToString(CultureInfo.InvariantCulture)} / {Total.ToString(CultureInfo.InvariantCulture)} ({Math.Round(ProgressFraction * 100.0).ToString("0", CultureInfo.InvariantCulture)}%)"
        : Done > 0 ? Done.ToString(CultureInfo.InvariantCulture) : string.Empty;
    public bool HasState => !string.IsNullOrWhiteSpace(State);
}

public sealed record LabEvalStatusData(
    bool Present,
    string Path,
    string Message,
    string UpdatedAtLocal,
    IReadOnlyList<LabEvalStageRow> Stages,
    string PrettyStatusJson)
{
    public bool HasStages => Stages.Count > 0;
    public bool HasPrettyJson => !string.IsNullOrWhiteSpace(PrettyStatusJson);
    public bool HasUpdatedAt => !string.IsNullOrWhiteSpace(UpdatedAtLocal);
}

public sealed partial class SearchLabTabViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan EvalAutoRefreshInterval = TimeSpan.FromSeconds(60);

    private static readonly string[] KnownFlagOrder =
    {
        "info_score_enabled",
        "semantic_enabled",
        "semantic_serve",
        "group_to_dm_enabled"
    };

    private readonly NoxNodeManager _nodeManager;
    private readonly Func<long?>? _selectedChatIdProvider;
    private readonly object _timerLock = new();
    private Timer? _evalAutoRefreshTimer;
    private bool _disposed;
    private bool _nodeExplicitlyCleared;
    private string? _lastScorerLoadedNodeId;

    [ObservableProperty] private NoxNodeModel? _selectedNode;
    [ObservableProperty] private bool _isTabActive;

    // (a) Scorer header
    [ObservableProperty] private bool _isScorerLoading;
    [ObservableProperty] private string _scorerSummary = "Not loaded";
    [ObservableProperty] private string _scorerModelPath = "—";
    [ObservableProperty] private bool _scorerModelExists;
    [ObservableProperty] private string _scorerModelBadge = "—";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScorerError))]
    private string _scorerError = string.Empty;
    public bool HasScorerError => !string.IsNullOrWhiteSpace(ScorerError);
    public ObservableCollection<LabFlagBadge> FeatureFlags { get; } = new();

    // (b) Score text
    [ObservableProperty] private string _scoreInputText = string.Empty;
    [ObservableProperty] private bool _scoreInputIsBot;
    [ObservableProperty] private bool _isTextScoreLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTextScoreResult))]
    private LabTextScoreData? _textScoreResult;
    public bool HasTextScoreResult => TextScoreResult != null;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTextScoreError))]
    private string _textScoreError = string.Empty;
    public bool HasTextScoreError => !string.IsNullOrWhiteSpace(TextScoreError);

    // (c) Chat messages
    [ObservableProperty] private string _chatIdText = string.Empty;
    [ObservableProperty] private decimal? _chatLastN = 30;
    [ObservableProperty] private bool _chatExplain;
    [ObservableProperty] private bool _isChatScoreLoading;
    [ObservableProperty] private string _chatScoreSummaryLine = string.Empty;
    [ObservableProperty] private string _chatScoreElapsedText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedChatMessage))]
    private LabChatScoreItem? _selectedChatMessage;
    public bool HasSelectedChatMessage => SelectedChatMessage != null;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChatScoreError))]
    private string _chatScoreError = string.Empty;
    public bool HasChatScoreError => !string.IsNullOrWhiteSpace(ChatScoreError);
    public ObservableCollection<LabChatScoreItem> ChatScoreItems { get; } = new();
    public bool HasChatScoreItems => ChatScoreItems.Count > 0;
    public bool HasChatPicker => _selectedChatIdProvider != null;

    // (d) Segments preview
    [ObservableProperty] private decimal? _segmentsLastN = 80;
    [ObservableProperty] private bool _isSegmentsLoading;
    [ObservableProperty] private string _segmentsMetaLine = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSegmentsError))]
    private string _segmentsError = string.Empty;
    public bool HasSegmentsError => !string.IsNullOrWhiteSpace(SegmentsError);
    public ObservableCollection<LabCountBadge> SegmentKindCounts { get; } = new();
    public ObservableCollection<LabSegmentCard> Segments { get; } = new();
    public bool HasSegments => Segments.Count > 0;

    // (e) Membership
    [ObservableProperty] private bool _isMembershipLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMembershipError))]
    private string _membershipError = string.Empty;
    public bool HasMembershipError => !string.IsNullOrWhiteSpace(MembershipError);
    public ObservableCollection<LabCountBadge> MembershipStatusCounts { get; } = new();
    public ObservableCollection<LabCountBadge> MembershipEventCounts { get; } = new();
    public ObservableCollection<LabMembershipGroupRow> MembershipGroups { get; } = new();
    public ObservableCollection<LabMembershipEventRow> MembershipEvents { get; } = new();
    public bool HasMembershipGroups => MembershipGroups.Count > 0;
    public bool HasMembershipEvents => MembershipEvents.Count > 0;

    // (f) Eval progress (P0)
    [ObservableProperty] private bool _isEvalLoading;
    [ObservableProperty] private bool _evalAutoRefresh = true;
    [ObservableProperty] private bool _evalPresent;
    [ObservableProperty] private string _evalMessage = "Click Refresh to check P0 evaluation progress.";
    [ObservableProperty] private string _evalUpdatedAt = string.Empty;
    [ObservableProperty] private string _evalPrettyJson = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEvalError))]
    private string _evalError = string.Empty;
    public bool HasEvalError => !string.IsNullOrWhiteSpace(EvalError);
    public bool HasEvalUpdatedAt => !string.IsNullOrWhiteSpace(EvalUpdatedAt);
    public bool HasEvalPrettyJson => !string.IsNullOrWhiteSpace(EvalPrettyJson);
    public ObservableCollection<LabEvalStageRow> EvalStages { get; } = new();
    public bool HasEvalStages => EvalStages.Count > 0;

    public SearchLabTabViewModel(NoxNodeManager nodeManager, Func<long?>? selectedChatIdProvider = null)
    {
        _nodeManager = nodeManager;
        _selectedChatIdProvider = selectedChatIdProvider;
        ChatScoreItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasChatScoreItems));
        Segments.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSegments));
        MembershipGroups.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMembershipGroups));
        MembershipEvents.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMembershipEvents));
        EvalStages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasEvalStages));
    }

    partial void OnEvalUpdatedAtChanged(string value) => OnPropertyChanged(nameof(HasEvalUpdatedAt));
    partial void OnEvalPrettyJsonChanged(string value) => OnPropertyChanged(nameof(HasEvalPrettyJson));

    partial void OnEvalAutoRefreshChanged(bool value)
    {
        UpdateEvalAutoRefreshTimer();
    }

    partial void OnSelectedNodeChanged(NoxNodeModel? value)
    {
        if (value == null)
        {
            _nodeExplicitlyCleared = true;
            _lastScorerLoadedNodeId = null;
            UpdateEvalAutoRefreshTimer();
            _ = DispatchUiAsync(() =>
            {
                ScorerSummary = "No node selected";
                ScorerModelPath = "—";
                ScorerModelExists = false;
                ScorerModelBadge = "—";
                FeatureFlags.Clear();
                ScorerError = string.Empty;
            });
        }
        else
        {
            _nodeExplicitlyCleared = false;
            UpdateEvalAutoRefreshTimer();
            if (IsTabActive && !string.Equals(_lastScorerLoadedNodeId, value.Id, StringComparison.OrdinalIgnoreCase))
            {
                _ = RefreshScorerInfoAsync();
            }
        }
    }

    partial void OnIsTabActiveChanged(bool value)
    {
        UpdateEvalAutoRefreshTimer();
        if (value)
        {
            if (string.IsNullOrWhiteSpace(ChatIdText) && _selectedChatIdProvider?.Invoke() is long pickedChatId)
            {
                ChatIdText = pickedChatId.ToString(CultureInfo.InvariantCulture);
            }

            var node = GetActiveNode();
            if (node != null && !string.Equals(_lastScorerLoadedNodeId, node.Id, StringComparison.OrdinalIgnoreCase))
            {
                _ = RefreshScorerInfoAsync();
            }

            // Progress and membership are what this tab is opened for: load them without a click.
            if (node != null)
            {
                if (!IsEvalLoading) _ = RefreshEvalStatusAsync();
                if (!IsMembershipLoading) _ = RefreshMembershipAsync();
            }
        }
    }

    // -------------------------------------------------------------------------
    // Pure static formatting & JSON parsing helpers (unit-testable)
    // -------------------------------------------------------------------------

    public static LabScoreTier GetScoreTier(double? score)
    {
        if (!score.HasValue || double.IsNaN(score.Value))
        {
            return LabScoreTier.Unscored;
        }

        if (score.Value < 0.2)
        {
            return LabScoreTier.Low;
        }

        if (score.Value < 0.45)
        {
            return LabScoreTier.Medium;
        }

        return LabScoreTier.High;
    }

    public static string FormatScore(double? score) =>
        score.HasValue && !double.IsNaN(score.Value)
            ? score.Value.ToString("0.00", CultureInfo.InvariantCulture)
            : "—";

    public static LabParseResult<LabScorerInfoData> ParseScorerInfo(string? resultJson, string? transportError = null)
    {
        if (!TryOpenLabEnvelope(resultJson, transportError, out var doc, out string err))
        {
            return LabParseResult<LabScorerInfoData>.Fail(err);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var scorer = ParseScorerMeta(root.TryGetProperty("scorer", out var sEl) ? sEl : default)
                ?? new LabScorerMeta("unknown", 0, string.Empty, false);

            var flags = new List<LabFlagBadge>();
            if (root.TryGetProperty("flags", out var fEl) && fEl.ValueKind == JsonValueKind.Object)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in KnownFlagOrder)
                {
                    if (fEl.TryGetProperty(key, out var val))
                    {
                        flags.Add(new LabFlagBadge(key, ReadBool(val)));
                        seen.Add(key);
                    }
                }

                foreach (var prop in fEl.EnumerateObject())
                {
                    if (seen.Add(prop.Name))
                    {
                        flags.Add(new LabFlagBadge(prop.Name, ReadBool(prop.Value)));
                    }
                }
            }

            int maxMessages = 2000;
            int maxChars = 8000;
            if (root.TryGetProperty("limits", out var limEl) && limEl.ValueKind == JsonValueKind.Object)
            {
                maxMessages = (int)ReadInt64(limEl, "lab_max_messages", 2000);
                maxChars = (int)ReadInt64(limEl, "lab_max_text_chars", 8000);
            }

            return LabParseResult<LabScorerInfoData>.Success(new LabScorerInfoData(scorer, flags, maxMessages, maxChars));
        }
    }

    public static LabParseResult<LabTextScoreData> ParseScoreText(string? resultJson, string? transportError = null)
    {
        if (!TryOpenLabEnvelope(resultJson, transportError, out var doc, out string err))
        {
            return LabParseResult<LabTextScoreData>.Fail(err);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("result", out var resEl) || resEl.ValueKind != JsonValueKind.Object)
            {
                return LabParseResult<LabTextScoreData>.Fail("Missing 'result' object in lab_info_score response.");
            }

            var scorer = root.TryGetProperty("scorer", out var sEl) ? ParseScorerMeta(sEl) : null;
            double? score = ReadNullableDouble(resEl, "score");
            var tier = GetScoreTier(score);
            double barValue = score.HasValue && !double.IsNaN(score.Value) ? Math.Clamp(score.Value, 0.0, 1.0) : 0.0;
            var flagNames = ReadStringList(resEl, "flag_names");
            string rule = ReadString(resEl, "rule");
            var topFeatures = ReadTopFeatures(resEl);
            string normalized = ReadString(resEl, "normalized");
            double elapsedMs = ReadDouble(root, "elapsed_ms");

            return LabParseResult<LabTextScoreData>.Success(new LabTextScoreData(
                scorer,
                score,
                FormatScore(score),
                barValue,
                tier,
                flagNames,
                rule,
                topFeatures,
                normalized,
                elapsedMs));
        }
    }

    public static LabParseResult<LabChatScoresData> ParseChatScores(string? resultJson, string? transportError = null)
    {
        if (!TryOpenLabEnvelope(resultJson, transportError, out var doc, out string err))
        {
            return LabParseResult<LabChatScoresData>.Fail(err);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var scorer = root.TryGetProperty("scorer", out var sEl) ? ParseScorerMeta(sEl) : null;
            long chatId = ReadInt64(root, "chat_id");
            double elapsedMs = ReadDouble(root, "elapsed_ms");

            var items = new List<LabChatScoreItem>();
            if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in itemsEl.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    double? score = ReadNullableDouble(el, "score");
                    string fullText = ReadString(el, "text");
                    string preview = CollapseWhitespacePreview(fullText);
                    var flagNames = ReadStringList(el, "flag_names");

                    items.Add(new LabChatScoreItem(
                        RowId: ReadInt64(el, "row_id"),
                        MessageId: ReadInt64(el, "message_id"),
                        UserId: ReadInt64(el, "user_id"),
                        Sender: ReadString(el, "sender"),
                        IsBot: ReadBoolProp(el, "is_bot"),
                        Ts: ReadInt64(el, "ts"),
                        FullText: fullText,
                        PreviewText: preview,
                        Score: score,
                        ScoreText: FormatScore(score),
                        Tier: GetScoreTier(score),
                        FlagNames: flagNames,
                        FlagsSummary: string.Join(", ", flagNames),
                        Rule: ReadString(el, "rule"),
                        TopFeatures: ReadTopFeatures(el)));
                }
            }

            LabChatScoreSummary summary;
            if (root.TryGetProperty("summary", out var sumEl) && sumEl.ValueKind == JsonValueKind.Object)
            {
                summary = new LabChatScoreSummary(
                    Messages: (int)ReadInt64(sumEl, "messages", items.Count),
                    Scored: (int)ReadInt64(sumEl, "scored"),
                    Unscored: (int)ReadInt64(sumEl, "unscored"),
                    Mean: ReadNullableDouble(sumEl, "mean"),
                    Kept: (int)ReadInt64(sumEl, "kept"),
                    InfoMass: ReadDouble(sumEl, "info_mass"),
                    KeepThreshold: ReadDouble(sumEl, "keep_threshold"),
                    BotKeepThreshold: ReadDouble(sumEl, "bot_keep_threshold"));
            }
            else
            {
                summary = new LabChatScoreSummary(items.Count, 0, items.Count, null, 0, 0.0, 0.0, 0.0);
            }

            return LabParseResult<LabChatScoresData>.Success(new LabChatScoresData(scorer, chatId, items, summary, elapsedMs));
        }
    }

    public static LabParseResult<LabSegmentsPreviewData> ParseSegmentsPreview(string? resultJson, string? transportError = null)
    {
        if (!TryOpenLabEnvelope(resultJson, transportError, out var doc, out string err))
        {
            return LabParseResult<LabSegmentsPreviewData>.Fail(err);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var scorer = root.TryGetProperty("scorer", out var sEl) ? ParseScorerMeta(sEl) : null;
            long chatId = ReadInt64(root, "chat_id");
            int messages = (int)ReadInt64(root, "messages");
            long cursorRowId = ReadInt64(root, "cursor_row_id");
            double elapsedMs = ReadDouble(root, "elapsed_ms");

            int pendingCount = 0;
            if (root.TryGetProperty("pending_row_ids", out var pendEl) && pendEl.ValueKind == JsonValueKind.Array)
            {
                pendingCount = pendEl.GetArrayLength();
            }

            var kinds = ReadCountMap(root, "kinds");
            var segments = new List<LabSegmentCard>();
            if (root.TryGetProperty("segments", out var segsEl) && segsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in segsEl.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    int ownedCount = el.TryGetProperty("owned", out var oEl) && oEl.ValueKind == JsonValueKind.Array ? oEl.GetArrayLength() : 0;
                    int contextCount = el.TryGetProperty("context", out var cEl) && cEl.ValueKind == JsonValueKind.Array ? cEl.GetArrayLength() : 0;

                    segments.Add(new LabSegmentCard(
                        FirstRowId: ReadInt64(el, "first_row_id"),
                        LastRowId: ReadInt64(el, "last_row_id"),
                        StartTs: ReadInt64(el, "start_ts"),
                        EndTs: ReadInt64(el, "end_ts"),
                        Kind: ReadString(el, "kind"),
                        CloseReason: ReadString(el, "close_reason"),
                        InfoMass: ReadDouble(el, "info_mass"),
                        OwnedCount: ownedCount,
                        ContextCount: contextCount,
                        Rendered: ReadString(el, "rendered"),
                        IsArchived: ReadBoolProp(el, "is_archived")));
                }
            }

            return LabParseResult<LabSegmentsPreviewData>.Success(
                new LabSegmentsPreviewData(scorer, chatId, messages, kinds, segments, cursorRowId, pendingCount, elapsedMs));
        }
    }

    public static LabParseResult<LabMembershipData> ParseMembership(string? resultJson, string? transportError = null)
    {
        if (!TryOpenLabEnvelope(resultJson, transportError, out var doc, out string err))
        {
            return LabParseResult<LabMembershipData>.Fail(err);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var statusCounts = ReadCountMap(root, "counts");
            var eventCounts = ReadCountMap(root, "event_counts");

            var groups = new List<LabMembershipGroupRow>();
            if (root.TryGetProperty("groups", out var gEl) && gEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in gEl.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    groups.Add(new LabMembershipGroupRow(
                        ChatId: ReadInt64(el, "chat_id"),
                        Title: ReadString(el, "title"),
                        BotStatus: ReadString(el, "bot_status", "unknown"),
                        BotStatusAt: ReadString(el, "bot_status_at")));
                }
            }

            var events = new List<LabMembershipEventRow>();
            if (root.TryGetProperty("events", out var eEl) && eEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in eEl.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    events.Add(new LabMembershipEventRow(
                        Id: ReadInt64(el, "id"),
                        ChatId: ReadInt64(el, "chat_id"),
                        UserId: ReadInt64(el, "user_id"),
                        Kind: ReadString(el, "kind"),
                        Source: ReadString(el, "source"),
                        AtRowId: ReadInt64(el, "at_row_id"),
                        AtTs: ReadString(el, "at_ts")));
                }
            }

            return LabParseResult<LabMembershipData>.Success(new LabMembershipData(statusCounts, eventCounts, groups, events));
        }
    }

    public static LabParseResult<LabEvalStatusData> ParseEvalStatus(
        string? resultJson,
        string? transportError = null,
        TimeZoneInfo? localTimeZone = null)
    {
        if (!TryOpenLabEnvelope(resultJson, transportError, out var doc, out string err))
        {
            return LabParseResult<LabEvalStatusData>.Fail(err);
        }

        using (doc)
        {
            var root = doc.RootElement;
            bool present = ReadBoolProp(root, "present");
            string path = ReadString(root, "path");

            if (!present)
            {
                return LabParseResult<LabEvalStatusData>.Success(new LabEvalStatusData(
                    Present: false,
                    Path: path,
                    Message: "Evaluation not started (no eval_status.json)",
                    UpdatedAtLocal: string.Empty,
                    Stages: Array.Empty<LabEvalStageRow>(),
                    PrettyStatusJson: string.Empty));
            }

            string updatedAtLocal = string.Empty;
            double? updatedUnix = ReadNullableDouble(root, "updated_at");
            if (updatedUnix.HasValue && updatedUnix.Value > 0)
            {
                long unixMs = (long)Math.Round(updatedUnix.Value * 1000.0);
                var utc = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
                var local = TimeZoneInfo.ConvertTime(utc, localTimeZone ?? TimeZoneInfo.Local);
                updatedAtLocal = local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }

            var stages = new List<LabEvalStageRow>();
            string prettyJson = string.Empty;
            if (root.TryGetProperty("status", out var statusEl))
            {
                prettyJson = JsonSerializer.Serialize(statusEl, NoxJsonContext.Display.JsonElement);
                ExtractEvalStages(statusEl, stages);
            }

            string summaryMessage = stages.Count > 0
                ? $"Active ({stages.Count} stage{(stages.Count == 1 ? string.Empty : "s")})"
                : "Status file loaded";

            return LabParseResult<LabEvalStatusData>.Success(new LabEvalStatusData(
                Present: true,
                Path: path,
                Message: summaryMessage,
                UpdatedAtLocal: updatedAtLocal,
                Stages: stages,
                PrettyStatusJson: prettyJson));
        }
    }

    private static void ExtractEvalStages(JsonElement statusEl, List<LabEvalStageRow> stages)
    {
        if (statusEl.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (statusEl.TryGetProperty("stages", out var stagesEl))
        {
            if (stagesEl.ValueKind == JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var item in stagesEl.EnumerateArray())
                {
                    idx++;
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string name = ReadString(item, "name");
                    if (string.IsNullOrWhiteSpace(name)) name = ReadString(item, "stage");
                    if (string.IsNullOrWhiteSpace(name)) name = $"stage-{idx.ToString(CultureInfo.InvariantCulture)}";
                    long done = ReadInt64(item, "done");
                    long total = ReadInt64(item, "total");
                    string state = ReadString(item, "state");
                    if (string.IsNullOrWhiteSpace(state)) state = ReadString(item, "status");
                    stages.Add(new LabEvalStageRow(name, done, total, state));
                }
                return;
            }

            if (stagesEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in stagesEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    long done = ReadInt64(prop.Value, "done");
                    long total = ReadInt64(prop.Value, "total");
                    string state = ReadString(prop.Value, "state");
                    if (string.IsNullOrWhiteSpace(state)) state = ReadString(prop.Value, "status");
                    stages.Add(new LabEvalStageRow(prop.Name, done, total, state));
                }
                return;
            }
        }

        if (statusEl.TryGetProperty("done", out _) || statusEl.TryGetProperty("total", out _))
        {
            string name = ReadString(statusEl, "stage");
            if (string.IsNullOrWhiteSpace(name)) name = ReadString(statusEl, "name");
            if (string.IsNullOrWhiteSpace(name)) name = "eval";
            string state = ReadString(statusEl, "state");
            if (string.IsNullOrWhiteSpace(state)) state = ReadString(statusEl, "status");
            stages.Add(new LabEvalStageRow(name, ReadInt64(statusEl, "done"), ReadInt64(statusEl, "total"), state));
            return;
        }

        // eval/chat_search/status.py shape: one object per step ("snapshot", "sample", "labels", "training", ...).
        // A step with done/total is a progress row; one whose children carry done/total (labels -> gemini/claude,
        // embedding workers) gives a row per child; any other step object has finished and shows as complete.
        foreach (var prop in statusEl.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
            if (HasProgress(prop.Value))
            {
                stages.Add(ProgressRow(prop.Name, prop.Value));
                continue;
            }

            bool nested = false;
            foreach (var child in prop.Value.EnumerateObject())
            {
                if (child.Value.ValueKind == JsonValueKind.Object && HasProgress(child.Value))
                {
                    stages.Add(ProgressRow($"{prop.Name}/{child.Name}", child.Value));
                    nested = true;
                }
            }

            if (!nested)
            {
                stages.Add(new LabEvalStageRow(prop.Name, 0, 0, "complete"));
            }
        }
    }

    // "done" marks progress; a bare "total" is usually a size (the sample's 5,000 rows), not a counter.
    private static bool HasProgress(JsonElement el) => el.TryGetProperty("done", out _);

    private static LabEvalStageRow ProgressRow(string name, JsonElement el)
    {
        string state = ReadString(el, "state");
        if (string.IsNullOrWhiteSpace(state)) state = ReadString(el, "status");
        return new LabEvalStageRow(name, ReadInt64(el, "done"), ReadInt64(el, "total"), state);
    }

    private static bool TryOpenLabEnvelope(string? resultJson, string? transportError, out JsonDocument doc, out string error)
    {
        doc = null!;
        if (!string.IsNullOrWhiteSpace(transportError))
        {
            error = transportError;
            return false;
        }

        if (string.IsNullOrWhiteSpace(resultJson))
        {
            error = "Empty response from lab RPC.";
            return false;
        }

        try
        {
            doc = JsonDocument.Parse(resultJson);
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON response: {ex.Message}";
            return false;
        }

        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            doc.Dispose();
            doc = null!;
            error = "Unexpected non-object JSON response.";
            return false;
        }

        if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False)
        {
            string msg = ReadString(doc.RootElement, "error");
            doc.Dispose();
            doc = null!;
            error = string.IsNullOrWhiteSpace(msg) ? "Lab RPC returned ok=false." : msg;
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static LabScorerMeta? ParseScorerMeta(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        return new LabScorerMeta(
            Kind: ReadString(el, "kind", "unknown"),
            Version: (int)ReadInt64(el, "version"),
            ModelPath: ReadString(el, "model_path"),
            ModelFileExists: ReadBoolProp(el, "model_file_exists"));
    }

    private static IReadOnlyList<LabFeatureContribution> ReadTopFeatures(JsonElement parent)
    {
        if (!parent.TryGetProperty("top_features", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LabFeatureContribution>();
        }

        var list = new List<LabFeatureContribution>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            list.Add(new LabFeatureContribution(ReadString(el, "feature"), ReadDouble(el, "weight")));
        }
        return list;
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString();
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
        }
        return list;
    }

    private static IReadOnlyList<LabCountBadge> ReadCountMap(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<LabCountBadge>();
        }

        var list = new List<LabCountBadge>();
        foreach (var prop in obj.EnumerateObject())
        {
            int count = (int)ReadInt64(prop.Value);
            list.Add(new LabCountBadge(prop.Name, count, prop.Name.ToLowerInvariant()));
        }
        return list;
    }

    private static string CollapseWhitespacePreview(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Trim();
    }

    private static string ReadString(JsonElement obj, string name, string fallback = "")
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el))
        {
            return fallback;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? fallback,
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    private static bool ReadBool(JsonElement el) =>
        el.ValueKind == JsonValueKind.True || (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long n) && n != 0);

    private static bool ReadBoolProp(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var el) && ReadBool(el);

    private static long ReadInt64(JsonElement el, long fallback = 0)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt64(out long v)) return v;
            if (el.TryGetDouble(out double d)) return (long)Math.Round(d);
        }
        else if (el.ValueKind == JsonValueKind.String &&
                 long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static long ReadInt64(JsonElement obj, string name, long fallback = 0) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var el)
            ? ReadInt64(el, fallback)
            : fallback;

    private static double ReadDouble(JsonElement obj, string name, double fallback = 0.0) =>
        ReadNullableDouble(obj, name) ?? fallback;

    private static double? ReadNullableDouble(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Null || el.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d))
        {
            return d;
        }

        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            return parsed;
        }

        return null;
    }

    // -------------------------------------------------------------------------
    // Commands
    // -------------------------------------------------------------------------

    [RelayCommand]
    public void UseSelectedChat()
    {
        if (_selectedChatIdProvider?.Invoke() is long chatId)
        {
            ChatIdText = chatId.ToString(CultureInfo.InvariantCulture);
            ChatScoreError = string.Empty;
            SegmentsError = string.Empty;
        }
        else
        {
            ChatScoreError = "No chat is currently selected in Raw Logs & API.";
        }
    }

    [RelayCommand]
    public async Task RefreshScorerInfoAsync()
    {
        if (IsScorerLoading) return;
        var node = GetActiveNode();
        if (node == null)
        {
            await DispatchUiAsync(() => ScorerError = "No node selected.");
            return;
        }

        await DispatchUiAsync(() =>
        {
            IsScorerLoading = true;
            ScorerError = string.Empty;
        });

        try
        {
            var resp = await CallLabAsync(node, "lab_scorer_info", "{}");
            var parsed = ParseScorerInfo(resp.ResultJson, resp.Error);
            await DispatchUiAsync(() =>
            {
                if (!parsed.Ok || parsed.Data == null)
                {
                    ScorerError = parsed.Error;
                    return;
                }

                _lastScorerLoadedNodeId = node.Id;
                ApplyScorerMeta(parsed.Data.Scorer);
                FeatureFlags.Clear();
                foreach (var flag in parsed.Data.Flags)
                {
                    FeatureFlags.Add(flag);
                }
            });
        }
        catch (Exception ex)
        {
            string msg = FormatException(ex);
            await DispatchUiAsync(() => ScorerError = msg);
        }
        finally
        {
            await DispatchUiAsync(() => IsScorerLoading = false);
        }
    }

    [RelayCommand]
    public async Task ScoreTextAsync()
    {
        if (IsTextScoreLoading) return;
        var node = GetActiveNode();
        if (node == null)
        {
            await DispatchUiAsync(() => TextScoreError = "No node selected.");
            return;
        }

        await DispatchUiAsync(() =>
        {
            IsTextScoreLoading = true;
            TextScoreError = string.Empty;
        });

        try
        {
            string payload = new JsonObject
            {
                ["text"] = ScoreInputText ?? string.Empty,
                ["is_bot"] = ScoreInputIsBot
            }.ToJsonString();
            var resp = await CallLabAsync(node, "lab_info_score", payload);
            var parsed = ParseScoreText(resp.ResultJson, resp.Error);
            await DispatchUiAsync(() =>
            {
                if (!parsed.Ok || parsed.Data == null)
                {
                    TextScoreError = parsed.Error;
                    return;
                }

                if (parsed.Data.Scorer != null) ApplyScorerMeta(parsed.Data.Scorer);
                TextScoreResult = parsed.Data;
            });
        }
        catch (Exception ex)
        {
            string msg = FormatException(ex);
            await DispatchUiAsync(() => TextScoreError = msg);
        }
        finally
        {
            await DispatchUiAsync(() => IsTextScoreLoading = false);
        }
    }

    [RelayCommand]
    public async Task ScoreChatMessagesAsync()
    {
        if (IsChatScoreLoading) return;
        var node = GetActiveNode();
        if (node == null)
        {
            await DispatchUiAsync(() => ChatScoreError = "No node selected.");
            return;
        }

        if (!TryParseChatId(ChatIdText, out long chatId))
        {
            await DispatchUiAsync(() => ChatScoreError = "Enter a valid integer chat_id (negative IDs allowed).");
            return;
        }

        int lastN = Math.Clamp((int)(ChatLastN ?? 30), 1, 2000);

        await DispatchUiAsync(() =>
        {
            IsChatScoreLoading = true;
            ChatScoreError = string.Empty;
        });

        try
        {
            string payload = new JsonObject
            {
                ["chat_id"] = chatId,
                ["last_n"] = lastN,
                ["explain"] = ChatExplain
            }.ToJsonString();
            var resp = await CallLabAsync(node, "lab_info_score", payload);
            var parsed = ParseChatScores(resp.ResultJson, resp.Error);
            await DispatchUiAsync(() =>
            {
                if (!parsed.Ok || parsed.Data == null)
                {
                    ChatScoreError = parsed.Error;
                    return;
                }

                if (parsed.Data.Scorer != null) ApplyScorerMeta(parsed.Data.Scorer);
                ChatScoreSummaryLine = parsed.Data.Summary.SummaryLine;
                ChatScoreElapsedText = parsed.Data.ElapsedText;
                SelectedChatMessage = null;
                ChatScoreItems.Clear();
                foreach (var item in parsed.Data.Items)
                {
                    ChatScoreItems.Add(item);
                }
            });
        }
        catch (Exception ex)
        {
            string msg = FormatException(ex);
            await DispatchUiAsync(() => ChatScoreError = msg);
        }
        finally
        {
            await DispatchUiAsync(() => IsChatScoreLoading = false);
        }
    }

    [RelayCommand]
    public async Task PreviewSegmentsAsync()
    {
        if (IsSegmentsLoading) return;
        var node = GetActiveNode();
        if (node == null)
        {
            await DispatchUiAsync(() => SegmentsError = "No node selected.");
            return;
        }

        if (!TryParseChatId(ChatIdText, out long chatId))
        {
            await DispatchUiAsync(() => SegmentsError = "Enter a valid integer chat_id (negative IDs allowed).");
            return;
        }

        int lastN = Math.Clamp((int)(SegmentsLastN ?? 80), 1, 2000);

        await DispatchUiAsync(() =>
        {
            IsSegmentsLoading = true;
            SegmentsError = string.Empty;
        });

        try
        {
            string payload = new JsonObject
            {
                ["chat_id"] = chatId,
                ["last_n"] = lastN
            }.ToJsonString();
            var resp = await CallLabAsync(node, "lab_segments_preview", payload);
            var parsed = ParseSegmentsPreview(resp.ResultJson, resp.Error);
            await DispatchUiAsync(() =>
            {
                if (!parsed.Ok || parsed.Data == null)
                {
                    SegmentsError = parsed.Error;
                    return;
                }

                if (parsed.Data.Scorer != null) ApplyScorerMeta(parsed.Data.Scorer);
                SegmentsMetaLine = parsed.Data.MetaLine;
                SegmentKindCounts.Clear();
                foreach (var k in parsed.Data.Kinds)
                {
                    SegmentKindCounts.Add(k);
                }
                Segments.Clear();
                foreach (var seg in parsed.Data.Segments)
                {
                    Segments.Add(seg);
                }
            });
        }
        catch (Exception ex)
        {
            string msg = FormatException(ex);
            await DispatchUiAsync(() => SegmentsError = msg);
        }
        finally
        {
            await DispatchUiAsync(() => IsSegmentsLoading = false);
        }
    }

    [RelayCommand]
    public async Task RefreshMembershipAsync()
    {
        if (IsMembershipLoading) return;
        var node = GetActiveNode();
        if (node == null)
        {
            await DispatchUiAsync(() => MembershipError = "No node selected.");
            return;
        }

        await DispatchUiAsync(() =>
        {
            IsMembershipLoading = true;
            MembershipError = string.Empty;
        });

        try
        {
            var resp = await CallLabAsync(node, "lab_membership", "{\"limit\":100}");
            var parsed = ParseMembership(resp.ResultJson, resp.Error);
            await DispatchUiAsync(() =>
            {
                if (!parsed.Ok || parsed.Data == null)
                {
                    MembershipError = parsed.Error;
                    return;
                }

                MembershipStatusCounts.Clear();
                foreach (var c in parsed.Data.BotStatusCounts)
                {
                    MembershipStatusCounts.Add(c);
                }
                MembershipEventCounts.Clear();
                foreach (var c in parsed.Data.EventCounts)
                {
                    MembershipEventCounts.Add(c);
                }
                MembershipGroups.Clear();
                foreach (var g in parsed.Data.Groups)
                {
                    MembershipGroups.Add(g);
                }
                MembershipEvents.Clear();
                foreach (var ev in parsed.Data.Events)
                {
                    MembershipEvents.Add(ev);
                }
            });
        }
        catch (Exception ex)
        {
            string msg = FormatException(ex);
            await DispatchUiAsync(() => MembershipError = msg);
        }
        finally
        {
            await DispatchUiAsync(() => IsMembershipLoading = false);
        }
    }

    [RelayCommand]
    public async Task RefreshEvalStatusAsync()
    {
        if (IsEvalLoading) return;
        var node = GetActiveNode();
        if (node == null)
        {
            await DispatchUiAsync(() => EvalError = "No node selected.");
            return;
        }

        await DispatchUiAsync(() =>
        {
            IsEvalLoading = true;
            EvalError = string.Empty;
        });

        try
        {
            var resp = await CallLabAsync(node, "lab_eval_status", "{}");
            var parsed = ParseEvalStatus(resp.ResultJson, resp.Error);
            await DispatchUiAsync(() =>
            {
                if (!parsed.Ok || parsed.Data == null)
                {
                    EvalError = parsed.Error;
                    return;
                }

                EvalPresent = parsed.Data.Present;
                EvalMessage = parsed.Data.Message;
                EvalUpdatedAt = parsed.Data.UpdatedAtLocal;
                EvalPrettyJson = parsed.Data.PrettyStatusJson;
                EvalStages.Clear();
                foreach (var stage in parsed.Data.Stages)
                {
                    EvalStages.Add(stage);
                }
            });
        }
        catch (Exception ex)
        {
            string msg = FormatException(ex);
            await DispatchUiAsync(() => EvalError = msg);
        }
        finally
        {
            await DispatchUiAsync(() => IsEvalLoading = false);
        }
    }

    private void ApplyScorerMeta(LabScorerMeta scorer)
    {
        ScorerSummary = scorer.Summary;
        ScorerModelPath = string.IsNullOrWhiteSpace(scorer.ModelPath) ? "—" : scorer.ModelPath;
        ScorerModelExists = scorer.ModelFileExists;
        ScorerModelBadge = scorer.ModelStatusText;
    }

    private async Task<NoxLabCallResponse> CallLabAsync(NoxNodeModel node, string method, string payloadJson)
    {
        var client = _nodeManager.GetClient(node);
        return await client.NoxLabCallAsync(
            new NoxLabCallRequest { Method = method, PayloadJson = payloadJson },
            deadline: DateTime.UtcNow.AddSeconds(35)).ResponseAsync;
    }

    private static bool TryParseChatId(string? raw, out long chatId) =>
        long.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out chatId);

    private static string FormatException(Exception ex) =>
        ex is RpcException rpc && !string.IsNullOrWhiteSpace(rpc.Status.Detail)
            ? rpc.Status.Detail
            : ex.Message;

    private void UpdateEvalAutoRefreshTimer()
    {
        lock (_timerLock)
        {
            bool shouldRun = !_disposed && IsTabActive && EvalAutoRefresh && GetActiveNode() != null;
            if (shouldRun)
            {
                _evalAutoRefreshTimer ??= new Timer(
                    _ => OnEvalAutoRefreshTick(),
                    null,
                    EvalAutoRefreshInterval,
                    EvalAutoRefreshInterval);
            }
            else
            {
                _evalAutoRefreshTimer?.Dispose();
                _evalAutoRefreshTimer = null;
            }
        }
    }

    private void OnEvalAutoRefreshTick()
    {
        if (_disposed || !IsTabActive || !EvalAutoRefresh || GetActiveNode() == null)
        {
            return;
        }

        _ = RefreshEvalStatusAsync();
    }

    private NoxNodeModel? GetActiveNode()
    {
        if (SelectedNode != null) return SelectedNode;
        if (_nodeExplicitlyCleared) return null;
        return _nodeManager.Nodes.FirstOrDefault();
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

    public void Dispose()
    {
        lock (_timerLock)
        {
            _disposed = true;
            _evalAutoRefreshTimer?.Dispose();
            _evalAutoRefreshTimer = null;
        }
    }
}
