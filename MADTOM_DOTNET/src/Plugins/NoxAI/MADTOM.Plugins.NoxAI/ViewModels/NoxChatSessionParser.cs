using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MADTOM.Plugins.NoxAI.ViewModels;

public sealed class ParsedSystemSectionModel
{
    public string Header { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string BadgeColor { get; init; } = "#A855F7";
    public string SectionIcon { get; init; } = "⚙";

    private bool? _isContentRtl;
    private bool IsContentRtl => _isContentRtl ??= NoxChatSessionParser.IsRtl(Content);

    public Avalonia.Media.FlowDirection FlowDirection => IsContentRtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
    public Avalonia.Media.TextAlignment TextAlignment => IsContentRtl ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left;
}

public sealed class ParsedToolCallModel
{
    public string Name { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;

    private string? _summary;
    public string Summary => _summary ??= NoxChatSessionParser.SummarizeToolCall(Name, Arguments);
    public bool HasSummary => !string.IsNullOrEmpty(Summary);
}

public sealed class ParsedReactionChipModel
{
    public string Emoji { get; init; } = string.Empty;
    public string Reactors { get; init; } = string.Empty;
    public bool IsBotInvolved { get; init; }

    public bool HasReactors => !string.IsNullOrWhiteSpace(Reactors);
    public string PillBackgroundHex => IsBotInvolved ? "#064E3B" : "#1E293B";
    public string PillBorderHex => IsBotInvolved ? "#10B981" : "#334155";
    public string ReactorsForegroundHex => IsBotInvolved ? "#A7F3D0" : "#CBD5E1";
}

public sealed partial class ParsedChatEntryModel : ObservableObject
{
    public string Header { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public long? MessageId { get; init; }
    public long? TargetMessageId { get; init; }
    public string ActionKind { get; init; } = string.Empty;
    public string WarningBadge { get; init; } = string.Empty;
    public bool HasWarning => !string.IsNullOrEmpty(WarningBadge);
    public bool HasBody => !string.IsNullOrEmpty(Body);
    public bool IsFailed { get; private set; }
    public string ErrorText { get; private set; } = string.Empty;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string ReactionsText { get; private set; } = string.Empty;
    public ObservableCollection<ParsedReactionChipModel> Reactions { get; } = new();
    public bool HasReactions => Reactions.Count > 0;

    public string FullText
    {
        get
        {
            string baseText = string.IsNullOrEmpty(Header) ? Body
                : string.IsNullOrEmpty(Body) ? Header
                : $"{Header} {Body}";
            if (IsFailed)
            {
                string err = string.IsNullOrWhiteSpace(ErrorText) ? "Failed" : $"Failed: {ErrorText}";
                baseText = string.IsNullOrEmpty(baseText) ? $"[{err}]" : $"{baseText} [{err}]";
            }
            return HasReactions ? $"{baseText} [Reactions: {ReactionsText}]" : baseText;
        }
    }

    public string Sender { get; init; } = string.Empty;
    public bool IsBot { get; init; }
    public bool IsMember { get; init; }
    public bool IsEvent { get; init; }
    public bool IsBanned { get; init; }  // NoxChat tags globally banned senders " [banned]"

    public void SetFailed(string? errorText)
    {
        string normalized = (errorText ?? string.Empty).Trim();
        if (IsFailed && string.Equals(ErrorText, normalized, StringComparison.Ordinal))
            return;
        IsFailed = true;
        ErrorText = normalized;
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(FullText));
        OnPropertyChanged(nameof(CardBackgroundHex));
        OnPropertyChanged(nameof(BorderBrushHex));
        OnPropertyChanged(nameof(HeaderForegroundHex));
        OnPropertyChanged(nameof(TextForegroundHex));
        OnPropertyChanged(nameof(BadgeBackgroundHex));
        OnPropertyChanged(nameof(BadgeForegroundHex));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(BadgeIcon));
        OnPropertyChanged(nameof(HasBadge));
    }

    public void SetReactions(string? reactionsText)
    {
        string normalized = (reactionsText ?? string.Empty).Trim();
        if (string.Equals(normalized, "(cleared)", StringComparison.OrdinalIgnoreCase))
            normalized = string.Empty;
        if (string.Equals(ReactionsText, normalized, StringComparison.Ordinal))
            return;

        ReactionsText = normalized;
        Reactions.Clear();
        foreach (var chip in NoxChatSessionParser.ParseReactionChips(normalized))
        {
            Reactions.Add(chip);
        }
        OnPropertyChanged(nameof(ReactionsText));
        OnPropertyChanged(nameof(HasReactions));
        OnPropertyChanged(nameof(FullText));
    }

    private bool? _isBodyRtl;
    private bool IsBodyRtl => _isBodyRtl ??= NoxChatSessionParser.IsRtl(Body);

    public Avalonia.Media.FlowDirection FlowDirection => IsBodyRtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
    public Avalonia.Media.TextAlignment TextAlignment => IsBodyRtl ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left;

    public bool HasHeader => !string.IsNullOrWhiteSpace(Header);

    // Dynamic color coding: Failed actions are red, Bot messages are emerald/mint, distinct from user messages
    public string CardBackgroundHex => IsFailed ? "#2B1215" : (IsEvent ? "#2A1F0A" : (IsBot ? "#0D281E" : "#10192A"));
    public string BorderBrushHex => IsFailed ? "#DC2626" : (IsEvent ? "#D97706" : (IsBot ? "#059669" : "#1E293B"));
    public string HeaderForegroundHex => IsFailed ? "#FCA5A5" : (IsEvent ? "#FBBF24" : (IsBot ? "#34D399" : "#38BDF8"));
    public string TextForegroundHex => IsFailed ? "#FECACA" : (IsEvent ? "#FEF3C7" : (IsBot ? "#ECFDF5" : "#E2E8F0"));
    public string BadgeBackgroundHex => IsFailed ? "#7F1D1D" : (IsEvent ? "#78350F" : (IsBot ? "#064E3B" : "#0C4A6E"));
    public string BadgeForegroundHex => IsFailed ? "#FCA5A5" : (IsEvent ? "#FCD34D" : (IsBot ? "#6EE7B7" : "#7DD3FC"));
    public string BadgeText => IsFailed ? "FAILED" : (IsEvent ? "EVENT" : (IsBot ? "BOT" : (IsBanned ? "BANNED" : (IsMember ? "MEMBER" : "USER"))));
    public string BadgeIcon => IsFailed ? "⚠" : (IsEvent ? "📌" : "🤖");
    public bool HasBadge => IsFailed || IsEvent || IsBot || IsBanned || IsMember;
}

public sealed partial class ParsedTurnItemModel : ObservableObject
{
    public string Role { get; init; } = "user"; // "system", "user", "bot"
    public string HeaderTitle { get; init; } = string.Empty;
    public string TimestampText { get; init; } = string.Empty;
    public string HeaderBadgeBackground { get; init; } = "#1E293B";
    public string HeaderBadgeForeground { get; init; } = "#38BDF8";
    public string BorderBrushHex { get; init; } = "#334155";
    public string Text { get; init; } = string.Empty;
    public string? ThoughtText { get; init; }
    public bool HasThought => !string.IsNullOrWhiteSpace(ThoughtText);

    private bool? _isTextRtl;
    private bool IsTextRtl => _isTextRtl ??= NoxChatSessionParser.IsRtl(Text);

    public Avalonia.Media.FlowDirection FlowDirection => IsTextRtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
    public Avalonia.Media.TextAlignment TextAlignment => IsTextRtl ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left;

    private bool? _isThoughtRtl;
    private bool IsThoughtRtl => _isThoughtRtl ??= NoxChatSessionParser.IsRtl(ThoughtText);

    public Avalonia.Media.FlowDirection ThoughtFlowDirection => IsThoughtRtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
    public Avalonia.Media.TextAlignment ThoughtTextAlignment => IsThoughtRtl ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left;

    public ObservableCollection<ParsedSystemSectionModel> SystemSections { get; } = new();
    public bool HasSystemSections => SystemSections.Count > 0;

    public ObservableCollection<ParsedChatEntryModel> ChatEntries { get; } = new();
    public bool HasChatEntries => ChatEntries.Count > 0;
    public bool ShowFallbackText => !HasChatEntries && !HasSystemSections && !string.IsNullOrEmpty(Text);

    public ObservableCollection<RawApiCallImageItem> MediaAttachments { get; } = new();
    public bool HasMediaAttachments => MediaAttachments.Count > 0;

    public ObservableCollection<ParsedToolCallModel> ToolCalls { get; } = new();
    public bool HasToolCalls => ToolCalls.Count > 0;
}

public static class NoxChatSessionParser
{
    /// <summary>
    /// Determines whether the base direction of text should be Right-To-Left (RTL)
    /// based on the Unicode Bidirectional Algorithm (UAX #9) and dominant script analysis.
    /// Handles mixed LTR/RTL, emoji prefixes, username/handle prefixes, and line-level BiDi.
    /// Accurately classifies Persian, Arabic, Hebrew, Urdu, and other RTL scripts.
    /// </summary>
    public static bool IsRtl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Strip sender prefixes like "[2026/11/11 19:00:01 UTC] [#1234 Alice [member]]: ", "[#1234 Alice]: ", "[Alice -> #5678]: ", "Alice: ", "@alice: "
        int startIndex = 0;
        var prefixMatch = IsRtlPrefixRegex.Match(text);
        if (prefixMatch.Success)
        {
            startIndex = prefixMatch.Length;
        }
        else
        {
            var colonMatch = IsRtlColonPrefixRegex.Match(text);
            if (colonMatch.Success && colonMatch.Length < 30)
            {
                startIndex = colonMatch.Length;
            }
        }

        int rtlChars = 0;
        int ltrChars = 0;
        bool? firstStrongIsRtl = null;

        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];

            // Skip surrogate pairs (emojis like 👨‍💻, 💻, 🇮🇷, 💬)
            if (char.IsSurrogate(c))
            {
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                continue;
            }

            // Skip whitespaces, digits, punctuation, and symbols
            if (char.IsWhiteSpace(c) || char.IsDigit(c) || char.IsPunctuation(c) || char.IsSymbol(c))
            {
                continue;
            }

            // Arabic / Persian / Urdu: 0x0600 - 0x06FF, 0x0750 - 0x077F, 0x08A0 - 0x08FF, 0xFB50 - 0xFDFF, 0xFE70 - 0xFEFF
            // Hebrew: 0x0590 - 0x05FF, 0xFB1D - 0xFB4F
            // Syriac / Thaana / Samaritan / Mandaic: 0x0700 - 0x074F, 0x0780 - 0x07BF, 0x0800 - 0x083F
            if ((c >= 0x0590 && c <= 0x05FF) ||
                (c >= 0x0600 && c <= 0x06FF) ||
                (c >= 0x0700 && c <= 0x08FF) ||
                (c >= 0xFB1D && c <= 0xFDFF) ||
                (c >= 0xFE70 && c <= 0xFEFF))
            {
                rtlChars++;
                firstStrongIsRtl ??= true;
            }
            else if (char.IsLetter(c))
            {
                ltrChars++;
                firstStrongIsRtl ??= false;
            }
        }

        if (rtlChars > 0)
        {
            // 1. Equal or majority RTL characters
            if (rtlChars >= ltrChars) return true;

            // 2. First strong character after any metadata prefix was RTL
            if (firstStrongIsRtl == true) return true;

            // 3. Significant RTL content in mixed text (at least 3 RTL letters and represents 25%+ of all letters)
            if (rtlChars >= 3 && (double)rtlChars / (rtlChars + ltrChars) >= 0.25) return true;
        }

        return false;
    }

    private static readonly Regex IsRtlPrefixRegex = new(
        @"^(?:\[\d{4}[/-]\d{2}[/-]\d{2}\s+\d{2}:\d{2}:\d{2}(?:\s*(?:UTC|GMT|Z|[+-]\d{2}:?\d{2}))?\]\s*)?\[(?:(?:EDIT\s+)?#\d+\s+)?[^\r\n]+?(?:\s+\[(?:member|banned|warned\s+\d+/\d+|rule\s+warnings\s+\d+)\])*(?:\s+->\s+#\d+)?\]:\s*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IsRtlColonPrefixRegex = new(
        @"^[A-Za-z0-9_.\-@]+\s*:\s*",
        RegexOptions.Compiled);

    private static readonly Regex UnicodeEscapeRegex = new(
        @"\\u([0-9a-fA-F]{4})",
        RegexOptions.Compiled);

    private static readonly Regex PersonaNameRegex = new(
        @"^\s*You are ([^.\r\n]{1,40})\.",
        RegexOptions.Compiled);

    private static readonly Regex ThoughtRegex = new(@"<thought>(.*?)</thought>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex BotActionTagRegex = new(
        @"<(?<tag>reply|msg|react|sticker|gif|image|document|doc|remember|forget|hot|caption|save_gif|pin|unpin)\b(?<attrs>[^>]*?)(?:\s*/>|>(?<body>.*?)</\k<tag>>)",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TagToAttrRegex = new(
        @"\bto\s*=\s*[""']?(?<id>\d+)[""']?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SectionHeaderRegex = new(
        @"(?m)^(?:YOUR IDENTITY:|IDENTITY & ROLE:|YOUR VOICE & STYLE:|YOUR BACKGROUND & PERSPECTIVES:|CONVERSATION GUIDELINES:|TOOL USE PROTOCOL:|COMMUNICATION PROTOCOL:|PINNED FAVORITE STICKERS:|PINNED FAVORITE GIFS:|RELEVANT MEDIA CANDIDATES:|RELEVANT STICKERS:|RELEVANT GIFS:|PARTICIPANTS' STICKER PREFERENCES:|PARTICIPANTS' PROFILES:|USER PROFILES:|PARTICIPANTS' USER PROFILES:|CALLER PROFILE:|RELEVANT RECALLED MEMORIES:|HOT CONVERSATION MEMORY:|BACKGROUND TASK RESULTS:|ACTIVE BACKGROUND JOBS[^\r\n]*:|ACTIVE PREPROCESSORS & CRONS[^\r\n]*:|MESSAGE REACTIONS[^\r\n]*:|EDITED MESSAGES[^\r\n]*:|TIPS FOR THIS MOMENT[^\r\n]*:|STUDIO QUESTIONS WAITING FOR YOUR ANSWER[^\r\n]*:|SANDBOX DISK[^\r\n]*:|Your VM /data[^\r\n]*:|CURRENT CHAT CONTEXT:|STATEFUL SESSION PROTOCOL:|TELEGRAM GUEST MODE ACTIVE:|Current Time:|(?:\A|(?<=\r?\n[ \t]*\r?\n))(?:[A-Z][A-Z0-9 _\-'&/]{2,48}(?:\s*\([^)\r\n]*\))?:|#{1,3}\s+[^\r\n]+))",
        RegexOptions.Compiled);

    private static readonly Regex GroupChatRegex = new(
        @"Group\s+Chat:\s*['""]?([^'""\r\n]+)['""]?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PrivateChatRegex = new(
        @"Private\s+Chat:\s*['""]?([^'""\r\n]+)['""]?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ContextGroupChatRegex = new(
        @"Type:\s*Group\s+Chat\s*\(\s*['""]?([^'"")\r\n]+)['""]?\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ContextPrivateChatRegex = new(
        @"Type:\s*1-on-1\s+Private\s+Chat\s*\(\s*Direct\s+Message\s+with\s+([^)\r\n]+)\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ContextChannelChatRegex = new(
        @"Type:\s*Telegram\s+Channel\s*\(\s*['""]?([^'"")\r\n]+)['""]?\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExplicitChatRegex = new(
        @"(?:^|[\r\n])Chat:\s*['""]?([^'""\r\n]+)['""]?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SenderLineRegex = new(
        @"\[(?:EDIT\s+)?#(?<mid>\d+)\s+(?<sender>[^\r\n]+?)(?<tags>(?:\s+\[(?:member|banned|warned\s+\d+/\d+|rule\s+warnings\s+\d+)\])*)(?:\s+->\s+#\d+)?\]:",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SenderTagTokenRegex = new(
        @"\[(?<tok>member|banned|warned\s+\d+/\d+|rule\s+warnings\s+\d+)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TrailingReactionsRegex = new(
        @"[ \t]*\[Reactions:\s*(?<rx>[^\]\r\n]+)\][ \t]*$",
        RegexOptions.Compiled);

    private static readonly Regex ReactionDiffLineRegex = new(
        @"(?m)^[ \t]*(?:•[ \t]*)?\[REACTIONS\s+#(?<mid>\d+)(?:\s*\(""[^""\r\n]*""\))?\][ \t]*(?<rx>[^\r\n]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex EarlierReactionLineRegex = new(
        @"(?m)^[ \t]*(?:•[ \t]*)?#(?<mid>\d+):[ \t]*(?<rx>[^\r\n]+)$",
        RegexOptions.Compiled);

    private static readonly Regex ChatEntryHeaderRegex = new(
        @"(?m)^(?:((?:\[\d{4}[/-]\d{2}[/-]\d{2}\s+\d{2}:\d{2}:\d{2}(?:\s*(?:UTC|GMT|Z|[+-]\d{2}:?\d{2}))?\]\s*)?\[(?:EDIT\s+)?#\d+\s+[^\r\n]+?(?:\s+\[(?:member|banned|warned\s+\d+/\d+|rule\s+warnings\s+\d+)\])*(?:\s+->\s+#\d+)?\]:|\[CHAT EVENT[^\]\r\n]*\]|\[CHAT:\s*new messages while you work\]|\[BACKGROUND RESULTS\]|\[For you:[^\]\r\n]*\]|\[Nobody addressed you\.[^\]\r\n]*\]|\[CONTEXT DIFF\]|\[NEW MESSAGES\]|\[Your previous reply was assigned message ID\(s\):[^\]]*\]|\[Ambient Check:[^\]]*\]|\[Respond to this merged batch of message IDs:[^\]]*\]|\[Replied-to message[^\]]*\]:?|\[Quoted section[^\]]*\]:?|\[Attached [^\]]+\]|===\s*ARCHIVED CONVERSATION HISTORY\s*===|===\s*CONVERSATION HISTORY\s*===|===\s*LIVE CONTEXT & RECALLED KNOWLEDGE\s*===|===\s*LIVE CONTEXT\s*===|===\s*RECENT MESSAGES & CURRENT TURN\s*===|===\s*THIS TURN\s*===|===\s*GUEST SESSION HISTORY\s*===|PINNED FAVORITE STICKERS:|PINNED FAVORITE GIFS:|RELEVANT MEDIA CANDIDATES:|RELEVANT STICKERS:|RELEVANT GIFS:|PARTICIPANTS' STICKER PREFERENCES:|PARTICIPANTS' PROFILES:|USER PROFILES:|PARTICIPANTS' USER PROFILES:|CALLER PROFILE:|RELEVANT RECALLED MEMORIES:|HOT CONVERSATION MEMORY:|BACKGROUND TASK RESULTS:|ACTIVE BACKGROUND JOBS[^\r\n]*:|ACTIVE PREPROCESSORS & CRONS[^\r\n]*:|MESSAGE REACTIONS[^\r\n]*:|EDITED MESSAGES[^\r\n]*:|TIPS FOR THIS MOMENT[^\r\n]*:|STUDIO QUESTIONS WAITING FOR YOUR ANSWER[^\r\n]*:|SANDBOX DISK[^\r\n]*:|Your VM /data[^\r\n]*:|\[Current request[^\]]*\]:?|\[Incoming[^\]]*\]:|(?:Group|Private)?\s*Chat:\s*['""][^'""\r\n]+['""])[ \t]*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string NormalizeEscapedNewlines(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Contains('\n') || !text.Contains("\\n", StringComparison.Ordinal))
        {
            return text;
        }
        return text.Replace("\\r\\n", "\n", StringComparison.Ordinal)
                   .Replace("\\n", "\n", StringComparison.Ordinal);
    }

    private static string? ExtractPersonaName(string systemText)
    {
        if (string.IsNullOrWhiteSpace(systemText)) return null;
        var m = PersonaNameRegex.Match(systemText);
        if (!m.Success) return null;
        string candidate = m.Groups[1].Value.Trim();
        if (string.IsNullOrEmpty(candidate) ||
            candidate.StartsWith("a ", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("an ", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return candidate;
    }

    private static string UnescapeJsonSnippetForChatName(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        string s = raw.Replace("\\r\\n", "\n", StringComparison.Ordinal)
                      .Replace("\\n", "\n", StringComparison.Ordinal)
                      .Replace("\\\"", "\"", StringComparison.Ordinal)
                      .Replace("\\'", "'", StringComparison.Ordinal);
        if (s.Contains(@"\u", StringComparison.Ordinal))
        {
            s = UnicodeEscapeRegex.Replace(s, m =>
            {
                int code = int.Parse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber);
                return ((char)code).ToString();
            });
        }
        return s;
    }

    private static string CleanExtractedChatTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        int nl = raw.IndexOf(@"\n", StringComparison.Ordinal);
        if (nl >= 0) raw = raw[..nl];
        int cr = raw.IndexOf(@"\r", StringComparison.Ordinal);
        if (cr >= 0) raw = raw[..cr];
        return raw.Trim(' ', '\t', '\'', '"', '\\', '.');
    }

    public static string ExtractChatName(string? requestJson, string? caller)
    {
        if (string.IsNullOrWhiteSpace(requestJson)) return string.Empty;
        string snippet = UnescapeJsonSnippetForChatName(requestJson);

        // 1. Check for Group Chat: 'Title'
        var mGroup = GroupChatRegex.Match(snippet);
        if (mGroup.Success)
        {
            string title = CleanExtractedChatTitle(mGroup.Groups[1].Value);
            if (!string.IsNullOrEmpty(title)) return title;
        }

        // 2. Check for Private Chat: 'Title'
        var mPriv = PrivateChatRegex.Match(snippet);
        if (mPriv.Success)
        {
            string title = CleanExtractedChatTitle(mPriv.Groups[1].Value);
            if (!string.IsNullOrEmpty(title)) return title;
        }

        // 3. Check for CURRENT CHAT CONTEXT: Type: Group Chat ('Title') or Direct Message with Title
        var mCtxGroup = ContextGroupChatRegex.Match(snippet);
        if (mCtxGroup.Success)
        {
            string title = CleanExtractedChatTitle(mCtxGroup.Groups[1].Value);
            if (!string.IsNullOrEmpty(title)) return title;
        }

        var mCtxPriv = ContextPrivateChatRegex.Match(snippet);
        if (mCtxPriv.Success)
        {
            string title = CleanExtractedChatTitle(mCtxPriv.Groups[1].Value);
            if (!string.IsNullOrEmpty(title)) return title;
        }

        var mCtxChan = ContextChannelChatRegex.Match(snippet);
        if (mCtxChan.Success)
        {
            string title = CleanExtractedChatTitle(mCtxChan.Groups[1].Value);
            if (!string.IsNullOrEmpty(title)) return title;
        }

        // 4. Check for Chat: 'Title'
        var mChat = ExplicitChatRegex.Match(snippet);
        if (mChat.Success)
        {
            string title = CleanExtractedChatTitle(mChat.Groups[1].Value);
            if (!string.IsNullOrEmpty(title)) return title;
        }

        // No fallback to sender names: a sender is not a chat (agy context diffs carry no chat
        // header, so this used to label group calls with whoever spoke). Chat identity comes from
        // the call's trace chat_id / NoxChat's chat_name instead.
        return string.Empty;
    }

    private static string CleanSenderName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        int parenIdx = raw.IndexOf('(');
        if (parenIdx > 0)
        {
            return raw[..parenIdx].Trim();
        }
        return raw.Trim();
    }

    public static List<ParsedTurnItemModel> Parse(RawApiCallItemModel callItem)
    {
        var turns = new List<ParsedTurnItemModel>();
        if (callItem == null) return turns;

        var availableImages = new List<RawApiCallImageItem>(callItem.Images);
        bool requestParsed = false;
        bool seenAgentModeCall = false;
        bool isAgentMode = false;
        string? botPersonaName = null;

        // 1. Parse Request JSON (messages array or prompt)
        try
        {
            if (!string.IsNullOrWhiteSpace(callItem.RequestJson))
            {
                using var doc = JsonDocument.Parse(callItem.RequestJson);
                var root = doc.RootElement;

                JsonElement messagesArray = default;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    messagesArray = root;
                }
                else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
                {
                    messagesArray = msgs;
                }

                if (messagesArray.ValueKind == JsonValueKind.Array)
                {
                    requestParsed = true;
                    var (sentFrom, toolStep) = AgySentSlice(root, messagesArray);
                    Dictionary<string, ParsedChatEntryModel>? actionEntriesById = null;
                    HashSet<string>? skippedActionIds = null;
                    int index = -1;
                    foreach (var m in messagesArray.EnumerateArray())
                    {
                        index++;
                        int firstTurn = turns.Count;
                        string role = m.TryGetProperty("role", out var r) ? (r.GetString() ?? "user") : "user";
                        string textContent = string.Empty;
                        var inlineImages = new List<RawApiCallImageItem>();

                        if (m.TryGetProperty("content", out var c))
                        {
                            if (c.ValueKind == JsonValueKind.String)
                            {
                                textContent = c.GetString() ?? string.Empty;
                            }
                            else if (c.ValueKind == JsonValueKind.Array)
                            {
                                var textParts = new List<string>();
                                foreach (var part in c.EnumerateArray())
                                {
                                    if (part.ValueKind == JsonValueKind.String)
                                    {
                                        textParts.Add(part.GetString() ?? "");
                                    }
                                    else if (part.ValueKind == JsonValueKind.Object)
                                    {
                                        string pType = part.TryGetProperty("type", out var pt) ? pt.GetString() ?? "" : "";
                                        if ((pType is "text" or "input_text" or "") && part.TryGetProperty("text", out var txtVal) && txtVal.ValueKind == JsonValueKind.String)
                                        {
                                            textParts.Add(txtVal.GetString() ?? "");
                                        }
                                        else if (pType == "image_url" && part.TryGetProperty("image_url", out var iu))
                                        {
                                            string url = iu.ValueKind == JsonValueKind.String ? iu.GetString() ?? ""
                                                : iu.ValueKind == JsonValueKind.Object && iu.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                                            var img = ResolveInlineImage(url, callItem, availableImages);
                                            if (img != null)
                                            {
                                                inlineImages.Add(img);
                                            }
                                        }
                                    }
                                }
                                textContent = string.Join("\n", textParts);
                            }
                            else if (c.ValueKind == JsonValueKind.Object)
                            {
                                textContent = c.GetRawText();
                            }
                        }

                        // Already sent in an earlier step of this turn: the bridge does not send it again.
                        if (index < sentFrom)
                        {
                            if (role == "assistant" &&
                                m.TryGetProperty("tool_calls", out var skippedTools) &&
                                skippedTools.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var tool in skippedTools.EnumerateArray())
                                {
                                    if (TryExtractToolCall(tool, out string id, out string name, out _, out _))
                                    {
                                        if (string.Equals(name, "agent_mode", StringComparison.Ordinal))
                                        {
                                            seenAgentModeCall = true;
                                        }
                                        if (!string.IsNullOrEmpty(id) && IsActionToolName(name))
                                        {
                                            (skippedActionIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(id);
                                        }
                                    }
                                }
                            }
                            continue;
                        }

                        if (role is "system" or "developer")
                        {
                            botPersonaName ??= ExtractPersonaName(textContent);
                            var sysTurn = new ParsedTurnItemModel
                            {
                                Role = "system",
                                HeaderTitle = "SYSTEM PROMPT // INSTRUCTIONS & CONTEXT",
                                TimestampText = callItem.TimestampText,
                                HeaderBadgeBackground = "#3B0764",
                                HeaderBadgeForeground = "#C084FC",
                                BorderBrushHex = "#9333EA",
                                Text = textContent
                            };

                            var sections = ParseSystemSections(textContent);
                            foreach (var s in sections)
                            {
                                sysTurn.SystemSections.Add(s);
                            }
                            turns.Add(sysTurn);
                        }
                        else if (role == "user")
                        {
                            if (IsUntrustedVmText(textContent))
                            {
                                turns.Add(new ParsedTurnItemModel
                                {
                                    Role = "note",
                                    HeaderTitle = "UNTRUSTED NOTE (NOT FROM CHAT)",
                                    TimestampText = callItem.TimestampText,
                                    HeaderBadgeBackground = "#7F1D1D",
                                    HeaderBadgeForeground = "#FCA5A5",
                                    BorderBrushHex = "#DC2626",
                                    Text = textContent
                                });
                            }
                            else if (IsSyntheticSystemNote(textContent))
                            {
                                turns.Add(new ParsedTurnItemModel
                                {
                                    Role = "note",
                                    HeaderTitle = "SYSTEM NOTE",
                                    TimestampText = callItem.TimestampText,
                                    HeaderBadgeBackground = "#1E293B",
                                    HeaderBadgeForeground = "#CBD5E1",
                                    BorderBrushHex = "#475569",
                                    Text = textContent
                                });
                            }
                            else if (IsAgentModeTaskPrompt(textContent))
                            {
                                isAgentMode = true;
                                turns.Add(new ParsedTurnItemModel
                                {
                                    Role = "agent_task",
                                    HeaderTitle = "AGENT TASK",
                                    TimestampText = callItem.TimestampText,
                                    HeaderBadgeBackground = "#134E4A",
                                    HeaderBadgeForeground = "#2DD4BF",
                                    BorderBrushHex = "#14B8A6",
                                    Text = textContent
                                });
                            }
                            else if (IsAgentInterruptPrompt(textContent))
                            {
                                var interruptTurn = new ParsedTurnItemModel
                                {
                                    Role = "user",
                                    HeaderTitle = "NEW MESSAGES (WHILE WORKING)",
                                    TimestampText = callItem.TimestampText,
                                    HeaderBadgeBackground = "#082F49",
                                    HeaderBadgeForeground = "#38BDF8",
                                    BorderBrushHex = "#0284C7",
                                    Text = textContent
                                };

                                var chatEntries = ParseChatEntries(textContent, botPersonaName);
                                foreach (var e in chatEntries)
                                {
                                    interruptTurn.ChatEntries.Add(e);
                                }

                                turns.Add(interruptTurn);
                            }
                            else
                            {
                                var userTurn = new ParsedTurnItemModel
                                {
                                    Role = "user",
                                    HeaderTitle = "USER MESSAGE",
                                    TimestampText = callItem.TimestampText,
                                    HeaderBadgeBackground = "#082F49",
                                    HeaderBadgeForeground = "#38BDF8",
                                    BorderBrushHex = "#0284C7",
                                    Text = textContent
                                };

                                var chatEntries = ParseChatEntries(textContent, botPersonaName);
                                foreach (var e in chatEntries)
                                {
                                    userTurn.ChatEntries.Add(e);
                                }

                                turns.Add(userTurn);
                            }
                        }
                        else if (role is "tool" or "function")
                        {
                            string name = m.TryGetProperty("name", out var toolName) ? toolName.GetString() ?? "" : "";
                            string id = m.TryGetProperty("tool_call_id", out var toolId) ? toolId.GetString() ?? "" : "";

                            if (seenAgentModeCall && IsAgentModeRulesResult(textContent))
                            {
                                isAgentMode = true;
                            }

                            if (actionEntriesById != null && !string.IsNullOrEmpty(id) &&
                                actionEntriesById.TryGetValue(id, out var matchedAction))
                            {
                                if (TryParseActionToolResult(textContent, out bool isError, out string? errorText))
                                {
                                    if (isError)
                                    {
                                        matchedAction.SetFailed(errorText);
                                    }
                                    continue;
                                }
                            }
                            else if (skippedActionIds != null && !string.IsNullOrEmpty(id) &&
                                     skippedActionIds.Contains(id) &&
                                     TryParseActionToolResult(textContent, out bool skippedError, out _) &&
                                     !skippedError)
                            {
                                continue;
                            }

                            turns.Add(new ParsedTurnItemModel
                            {
                                Role = "tool",
                                HeaderTitle = $"TOOL RESULT {name} {id}".Trim(),
                                TimestampText = callItem.TimestampText,
                                Text = textContent,
                                HeaderBadgeBackground = "#422006",
                                HeaderBadgeForeground = "#FBBF24",
                                BorderBrushHex = "#A16207"
                            });
                        }
                        else if (role == "assistant")
                        {
                            bool hasToolCalls = m.TryGetProperty("tool_calls", out var historyTools) &&
                                                historyTools.ValueKind == JsonValueKind.Array &&
                                                historyTools.GetArrayLength() > 0;

                            if (!hasToolCalls)
                            {
                                var (botContent, thought) = ExtractThoughts(textContent);
                                var asstTurn = new ParsedTurnItemModel
                                {
                                    Role = "bot",
                                    HeaderTitle = "BOT (HISTORY)",
                                    TimestampText = callItem.TimestampText,
                                    HeaderBadgeBackground = "#064E3B",
                                    HeaderBadgeForeground = "#34D399",
                                    BorderBrushHex = "#059669",
                                    Text = botContent,
                                    ThoughtText = thought
                                };
                                foreach (var botEntry in ParseBotResponseEntries(botContent))
                                {
                                    asstTurn.ChatEntries.Add(botEntry);
                                }
                                turns.Add(asstTurn);
                            }
                            else
                            {
                                var asstTurn = BuildAssistantTurnWithToolCalls(
                                    headerTitle: "BOT (HISTORY)",
                                    timestampText: callItem.TimestampText,
                                    borderBrushHex: "#059669",
                                    rawContent: textContent,
                                    toolCallsArray: historyTools,
                                    actionEntriesById: ref actionEntriesById);
                                if (asstTurn.ToolCalls.Any(tc => string.Equals(tc.Name, "agent_mode", StringComparison.Ordinal)))
                                {
                                    seenAgentModeCall = true;
                                }
                                turns.Add(asstTurn);
                            }
                        }
                        if (turns.Count > firstTurn)
                            foreach (var image in inlineImages) turns[^1].MediaAttachments.Add(image);
                    }
                    if (sentFrom > 0)
                    {
                        turns.Insert(0, new ParsedTurnItemModel
                        {
                            Role = "note",
                            HeaderTitle = $"TOOL STEP {toolStep} // {sentFrom} EARLIER MESSAGE{(sentFrom == 1 ? "" : "S")} OF THIS TURN NOT RESENT",
                            TimestampText = callItem.TimestampText,
                            HeaderBadgeBackground = "#1E293B",
                            HeaderBadgeForeground = "#94A3B8",
                            BorderBrushHex = "#475569",
                            Text = "The request repeats the whole turn, but the agy bridge sends the model only what follows " +
                                   "its previous reply. The context diff and new messages were sent once, in step 0 of this turn."
                        });
                    }
                }
            }
        }
        catch { }

        // 2. Parse Response JSON (current bot completion)
        bool responseParsed = false;
        try
        {
            if (!string.IsNullOrWhiteSpace(callItem.ResponseJson))
            {
                using var respDoc = JsonDocument.Parse(callItem.ResponseJson);
                responseParsed = true;
                var respRoot = respDoc.RootElement;
                string botReply = string.Empty;
                JsonElement responseToolCalls = default;
                bool hasResponseToolCalls = false;

                if (respRoot.TryGetProperty("content", out var cVal))
                {
                    if (cVal.ValueKind == JsonValueKind.String)
                        botReply = cVal.GetString() ?? string.Empty;
                }
                else if (respRoot.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var firstChoice = choices[0];
                    if (firstChoice.TryGetProperty("message", out var msgObj) && msgObj.ValueKind == JsonValueKind.Object)
                    {
                        if (msgObj.TryGetProperty("content", out var c2) && c2.ValueKind == JsonValueKind.String)
                        {
                            botReply = c2.GetString() ?? string.Empty;
                        }
                        if (msgObj.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array && tc.GetArrayLength() > 0)
                        {
                            responseToolCalls = tc;
                            hasResponseToolCalls = true;
                        }
                    }
                }

                if (!hasResponseToolCalls &&
                    respRoot.TryGetProperty("tool_calls", out var directTc) &&
                    directTc.ValueKind == JsonValueKind.Array &&
                    directTc.GetArrayLength() > 0)
                {
                    responseToolCalls = directTc;
                    hasResponseToolCalls = true;
                }

                string headerTitle = $"BOT RESPONSE // {callItem.Model} ({callItem.DurationMs}ms · {callItem.CompletionTokens} tok)";
                if (!hasResponseToolCalls)
                {
                    (botReply, var botThought) = ExtractThoughts(botReply);
                    var botTurn = new ParsedTurnItemModel
                    {
                        Role = "bot",
                        HeaderTitle = headerTitle,
                        TimestampText = callItem.TimestampText,
                        HeaderBadgeBackground = "#064E3B",
                        HeaderBadgeForeground = "#34D399",
                        BorderBrushHex = "#10B981",
                        Text = botReply,
                        ThoughtText = botThought
                    };
                    foreach (var botEntry in ParseBotResponseEntries(botReply))
                    {
                        botTurn.ChatEntries.Add(botEntry);
                    }
                    turns.Add(botTurn);
                }
                else
                {
                    Dictionary<string, ParsedChatEntryModel>? unusedActionMap = null;
                    turns.Add(BuildAssistantTurnWithToolCalls(
                        headerTitle: headerTitle,
                        timestampText: callItem.TimestampText,
                        borderBrushHex: "#10B981",
                        rawContent: botReply,
                        toolCallsArray: responseToolCalls,
                        actionEntriesById: ref unusedActionMap,
                        trackActionIds: false));
                }
            }
        }
        catch { }

        // 3. Attach any remaining images to the last user message, or to a dedicated turn
        if (availableImages.Count > 0)
        {
            var userTurn = turns.LastOrDefault(t => t.Role == "user");
            if (userTurn != null)
            {
                foreach (var image in availableImages) userTurn.MediaAttachments.Add(image);
            }
            else
            {
                var mediaTurn = new ParsedTurnItemModel
                {
                    Role = "user",
                    HeaderTitle = "ATTACHED MULTIMODAL MEDIA",
                    TimestampText = callItem.TimestampText,
                    HeaderBadgeBackground = "#1E1B4B",
                    HeaderBadgeForeground = "#818CF8",
                    BorderBrushHex = "#4F46E5",
                    Text = "Multimodal images intercepted with this API prompt:"
                };
                foreach (var image in availableImages) mediaTurn.MediaAttachments.Add(image);
                turns.Insert(Math.Min(1, turns.Count), mediaTurn);
            }
        }

        // 4. Fallback if request/response JSON could not be parsed or no structured turns were extracted
        if (!requestParsed && !string.IsNullOrWhiteSpace(callItem.RequestJson))
        {
            var rawUserTurn = new ParsedTurnItemModel
            {
                Role = "user",
                HeaderTitle = $"RAW REQUEST // {callItem.Caller}",
                TimestampText = callItem.TimestampText,
                HeaderBadgeBackground = "#1E293B",
                HeaderBadgeForeground = "#94A3B8",
                BorderBrushHex = "#475569",
                Text = callItem.RequestJson
            };
            // Never split malformed/truncated JSON payloads into line-by-line chat bubbles.
            var trimmedReq = callItem.RequestJson.AsSpan().TrimStart();
            if (trimmedReq.IsEmpty || (trimmedReq[0] != '{' && trimmedReq[0] != '['))
            {
                var rawEntries = ParseChatEntries(callItem.RequestJson, botPersonaName);
                foreach (var e in rawEntries)
                {
                    rawUserTurn.ChatEntries.Add(e);
                }
            }
            turns.Insert(0, rawUserTurn);
        }

        if (!responseParsed && !string.IsNullOrWhiteSpace(callItem.ResponseJson))
        {
            turns.Add(new ParsedTurnItemModel
            {
                Role = "bot",
                HeaderTitle = $"RAW RESPONSE // {callItem.Model}",
                TimestampText = callItem.TimestampText,
                HeaderBadgeBackground = "#064E3B",
                HeaderBadgeForeground = "#34D399",
                BorderBrushHex = "#10B981",
                Text = callItem.ResponseJson
            });
        }

        if (turns.Count == 0)
        {
            var rawUserTurn = new ParsedTurnItemModel
            {
                Role = "user",
                HeaderTitle = $"RAW REQUEST // {callItem.Caller}",
                TimestampText = callItem.TimestampText,
                HeaderBadgeBackground = "#1E293B",
                HeaderBadgeForeground = "#94A3B8",
                BorderBrushHex = "#475569",
                Text = callItem.RequestJson
            };
            turns.Add(rawUserTurn);
        }

        callItem.IsAgentMode = isAgentMode;

        // 5. Ensure ChatName is populated on callItem if detected from unescaped turns
        if (string.IsNullOrEmpty(callItem.ChatName))
        {
            foreach (var t in turns)
            {
                if (t.Role == "user")
                {
                    string found = ExtractChatName(t.Text, callItem.Caller);
                    if (!string.IsNullOrEmpty(found))
                    {
                        callItem.ChatName = found;
                        break;
                    }
                }
            }
        }

        return turns;
    }

    /// <summary>
    /// For agy stateful sessions a tool step (<c>agy_session.tool_step</c> &gt; 0) carries the whole turn again,
    /// but the bridge sends only the messages after the last assistant message (see the bridge's
    /// <c>_slice_active_messages</c>). Returns the index of the first message actually sent (0: all) and the step.
    /// </summary>
    public static (int SentFrom, int ToolStep) AgySentSlice(JsonElement root, JsonElement messages)
    {
        if (root.ValueKind != JsonValueKind.Object || messages.ValueKind != JsonValueKind.Array) return (0, 0);
        if (!TryGetAgySession(root, out var session) &&
            !(root.TryGetProperty("extra_body", out var extra) && TryGetAgySession(extra, out session)))
            return (0, 0);
        if (!session.TryGetProperty("tool_step", out var ts) || ts.ValueKind != JsonValueKind.Number ||
            !ts.TryGetInt32(out int step) || step <= 0)
            return (0, 0);
        int last = -1, count = 0;
        foreach (var m in messages.EnumerateArray())
        {
            if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty("role", out var r) &&
                r.ValueKind == JsonValueKind.String && r.GetString() == "assistant")
                last = count;
            count++;
        }
        return (last >= 0 && last + 1 < count ? last + 1 : 0, step);
    }

    private static bool TryGetAgySession(JsonElement obj, out JsonElement session)
    {
        session = default;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty("agy_session", out session) &&
               session.ValueKind == JsonValueKind.Object;
    }

    public static List<ParsedSystemSectionModel> ParseSystemSections(string systemPrompt)
    {
        var sections = new List<ParsedSystemSectionModel>();
        if (string.IsNullOrWhiteSpace(systemPrompt)) return sections;
        systemPrompt = NormalizeEscapedNewlines(systemPrompt);

        var matches = SectionHeaderRegex.Matches(systemPrompt);
        if (matches.Count == 0)
        {
            // If no regex match, split by double newlines
            var blocks = systemPrompt.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < blocks.Length; i++)
            {
                string b = blocks[i].Trim();
                sections.Add(ClassifySection($"SECTION {i + 1}", b));
            }
            return sections;
        }

        // If there is preamble before first match
        if (matches[0].Index > 0)
        {
            string pre = systemPrompt[..matches[0].Index].Trim();
            if (!string.IsNullOrWhiteSpace(pre))
            {
                sections.Add(ClassifySection("IDENTITY & ROLE", pre));
            }
        }

        for (int i = 0; i < matches.Count; i++)
        {
            int start = matches[i].Index;
            int length = (i + 1 < matches.Count) ? matches[i + 1].Index - start : systemPrompt.Length - start;
            string slice = systemPrompt.Substring(start, length).Trim();

            string header = matches[i].Value.Trim().TrimEnd(':').TrimStart('#').Trim();
            string content = slice[matches[i].Value.Length..].Trim();

            sections.Add(ClassifySection(header, content));
        }

        return sections;
    }

    private static (string CleanReply, string? Thought) ExtractThoughts(string text)
    {
        if (string.IsNullOrEmpty(text)) return (string.Empty, null);
        var matches = ThoughtRegex.Matches(text);
        if (matches.Count == 0) return (text, null);

        var thoughts = new List<string>(matches.Count);
        foreach (Match m in matches)
        {
            string val = m.Groups[1].Value.Trim();
            if (!string.IsNullOrEmpty(val)) thoughts.Add(val);
        }
        string cleaned = ThoughtRegex.Replace(text, string.Empty).Trim();
        return (cleaned, thoughts.Count > 0 ? string.Join("\n\n", thoughts) : null);
    }

    public static List<ParsedChatEntryModel> ParseBotResponseEntries(string botReply)
    {
        var entries = new List<ParsedChatEntryModel>();
        if (string.IsNullOrWhiteSpace(botReply)) return entries;

        var matches = BotActionTagRegex.Matches(botReply);
        if (matches.Count == 0) return entries;

        int cursor = 0;
        foreach (Match m in matches)
        {
            if (m.Index > cursor)
            {
                string between = botReply[cursor..m.Index].Trim();
                if (!string.IsNullOrWhiteSpace(between))
                {
                    entries.Add(new ParsedChatEntryModel
                    {
                        Header = "[BOT TEXT]",
                        Body = between,
                        Sender = "Nox",
                        IsBot = true
                    });
                }
            }

            string tag = m.Groups["tag"].Value.ToLowerInvariant();
            string actionKind = tag == "doc" ? "document" : tag;
            string attrs = m.Groups["attrs"].Value.Trim();
            string body = m.Groups["body"].Success ? m.Groups["body"].Value.Trim() : string.Empty;
            string header = string.IsNullOrEmpty(attrs) ? $"<{tag}>" : $"<{tag} {attrs}>";

            entries.Add(new ParsedChatEntryModel
            {
                Header = header,
                Body = body,
                TargetMessageId = TryExtractTargetMessageId(attrs),
                ActionKind = actionKind,
                Sender = "Nox",
                IsBot = true
            });

            cursor = m.Index + m.Length;
        }

        if (cursor < botReply.Length)
        {
            string tail = botReply[cursor..].Trim();
            if (!string.IsNullOrWhiteSpace(tail))
            {
                entries.Add(new ParsedChatEntryModel
                {
                    Header = "[BOT TEXT]",
                    Body = tail,
                    Sender = "Nox",
                    IsBot = true
                });
            }
        }

        return entries;
    }

    public static bool IsActionToolName(string? toolName) => toolName switch
    {
        "send_message" or "reply_message" or "react_message" or
        "send_sticker" or "send_gif" or "send_image" or "send_document" or
        "remember" or "forget_memory" or "set_hot_memory" or
        "caption_media" or "save_gif" or "pin_media" or "unpin_media" => true,
        _ => false
    };

    public static bool TryParseActionToolCall(string toolName, string? argumentsJson, out ParsedChatEntryModel? entry)
    {
        entry = null;
        if (!IsActionToolName(toolName)) return false;

        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            using var emptyDoc = JsonDocument.Parse("{}");
            return TryParseActionToolCallObject(toolName, emptyDoc.RootElement, out entry);
        }

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            return TryParseActionToolCallObject(toolName, doc.RootElement, out entry);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSyntheticSystemNote(string text) =>
        !string.IsNullOrEmpty(text) && text.AsSpan().TrimStart().StartsWith("[System: ", StringComparison.Ordinal);

    private static bool IsUntrustedVmText(string text) =>
        !string.IsNullOrEmpty(text) && text.AsSpan().TrimStart().StartsWith("[Not from the chat:", StringComparison.Ordinal);

    private static bool IsAgentModeTaskPrompt(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var trimmed = text.AsSpan().TrimStart();
        return trimmed.StartsWith("[AGENT MODE]", StringComparison.Ordinal) ||
               trimmed.StartsWith("[AGENT MODE (", StringComparison.Ordinal);
    }

    private static bool IsAgentModeRulesResult(string text) =>
        !string.IsNullOrEmpty(text) && text.AsSpan().TrimStart().StartsWith("You are now in agent mode", StringComparison.Ordinal);

    private static bool IsAgentInterruptPrompt(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var trimmed = text.AsSpan().TrimStart();
        return trimmed.StartsWith("[CHAT: new messages while you work]", StringComparison.Ordinal) ||
               trimmed.StartsWith("[BACKGROUND RESULTS]", StringComparison.Ordinal);
    }

    public static string SummarizeToolCall(string? toolName, string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(toolName) || string.IsNullOrWhiteSpace(argumentsJson))
            return string.Empty;

        string normalized = toolName.Trim().ToLowerInvariant();
        if (normalized is not ("bash" or "read" or "edit" or "write" or "glob" or "grep"))
            return string.Empty;

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return string.Empty;

            string summary = normalized switch
            {
                "bash" => FirstNonEmptyString(root, "command"),
                "read" or "edit" or "write" => FirstNonEmptyString(root, "filePath", "file_path", "path"),
                "glob" or "grep" => FormatPatternAndPath(
                    FirstNonEmptyString(root, "pattern"),
                    FirstNonEmptyString(root, "path")),
                _ => string.Empty
            };
            return CollapseAndTruncateSummary(summary, 140);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FirstNonEmptyString(JsonElement obj, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (obj.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
            {
                string s = (el.GetString() ?? string.Empty).Trim();
                if (s.Length > 0) return s;
            }
        }
        return string.Empty;
    }

    private static string FormatPatternAndPath(string pattern, string path) =>
        string.IsNullOrEmpty(pattern) ? path
        : string.IsNullOrEmpty(path) ? pattern
        : $"{pattern} in {path}";

    private static string CollapseAndTruncateSummary(string text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(Math.Min(text.Length, maxLength + 1));
        bool prevSpace = false;
        foreach (char c in text.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }

            if (sb.Length > maxLength)
            {
                sb.Length = maxLength;
                return sb.ToString().TrimEnd() + "…";
            }
        }
        return sb.ToString();
    }

    private static long? TryExtractTargetMessageId(string attrs)
    {
        if (string.IsNullOrEmpty(attrs)) return null;
        var m = TagToAttrRegex.Match(attrs);
        return m.Success && long.TryParse(m.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)
            ? id
            : null;
    }

    private static ParsedTurnItemModel BuildAssistantTurnWithToolCalls(
        string headerTitle,
        string timestampText,
        string borderBrushHex,
        string rawContent,
        JsonElement toolCallsArray,
        ref Dictionary<string, ParsedChatEntryModel>? actionEntriesById,
        bool trackActionIds = true)
    {
        var (botContent, thought) = ExtractThoughts(rawContent);
        List<ParsedChatEntryModel>? legacyTagEntries = null;

        if (!string.IsNullOrWhiteSpace(botContent))
        {
            if (BotActionTagRegex.IsMatch(botContent))
            {
                legacyTagEntries = ParseBotResponseEntries(botContent);
            }
            else
            {
                string trimmedContent = botContent.Trim();
                thought = string.IsNullOrWhiteSpace(thought) ? trimmedContent : $"{thought}\n\n{trimmedContent}";
                botContent = string.Empty;
            }
        }

        var turn = new ParsedTurnItemModel
        {
            Role = "bot",
            HeaderTitle = headerTitle,
            TimestampText = timestampText,
            HeaderBadgeBackground = "#064E3B",
            HeaderBadgeForeground = "#34D399",
            BorderBrushHex = borderBrushHex,
            Text = botContent,
            ThoughtText = thought
        };

        if (legacyTagEntries != null)
        {
            foreach (var entry in legacyTagEntries)
            {
                turn.ChatEntries.Add(entry);
            }
        }

        foreach (var tool in toolCallsArray.EnumerateArray())
        {
            if (!TryExtractToolCall(tool, out string id, out string name, out var argsEl, out string argsRaw))
                continue;

            if (IsActionToolName(name) && TryParseActionToolCallElement(name, argsEl, out var actionEntry) && actionEntry != null)
            {
                turn.ChatEntries.Add(actionEntry);
                if (trackActionIds && !string.IsNullOrEmpty(id))
                {
                    (actionEntriesById ??= new Dictionary<string, ParsedChatEntryModel>(StringComparer.Ordinal))[id] = actionEntry;
                }
            }
            else
            {
                turn.ToolCalls.Add(new ParsedToolCallModel
                {
                    Name = name,
                    Arguments = argsRaw
                });
            }
        }

        return turn;
    }

    private static bool TryExtractToolCall(
        JsonElement item,
        out string id,
        out string name,
        out JsonElement argsElement,
        out string argsRaw)
    {
        id = string.Empty;
        name = string.Empty;
        argsElement = default;
        argsRaw = string.Empty;

        if (item.ValueKind != JsonValueKind.Object) return false;

        if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            id = idEl.GetString() ?? string.Empty;

        if (item.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
        {
            if (fn.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                name = nEl.GetString() ?? string.Empty;
            if (fn.TryGetProperty("arguments", out var aEl))
                argsElement = aEl;
        }
        else
        {
            if (item.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                name = nEl.GetString() ?? string.Empty;
            if (item.TryGetProperty("arguments", out var aEl))
                argsElement = aEl;
        }

        if (string.IsNullOrEmpty(name)) return false;

        argsRaw = argsElement.ValueKind switch
        {
            JsonValueKind.String => argsElement.GetString() ?? string.Empty,
            JsonValueKind.Undefined or JsonValueKind.Null => string.Empty,
            _ => argsElement.GetRawText()
        };
        return true;
    }

    private static bool TryParseActionToolCallElement(string toolName, JsonElement argsElement, out ParsedChatEntryModel? entry)
    {
        entry = null;
        if (argsElement.ValueKind == JsonValueKind.Object)
        {
            return TryParseActionToolCallObject(toolName, argsElement, out entry);
        }
        if (argsElement.ValueKind == JsonValueKind.String)
        {
            return TryParseActionToolCall(toolName, argsElement.GetString(), out entry);
        }
        if (argsElement.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return TryParseActionToolCall(toolName, null, out entry);
        }
        return false;
    }

    private static bool TryParseActionToolCallObject(string toolName, JsonElement obj, out ParsedChatEntryModel? entry)
    {
        entry = null;
        if (obj.ValueKind != JsonValueKind.Object) return false;

        switch (toolName)
        {
            case "send_message":
            {
                if (!TryGetRequiredNonEmptyString(obj, "text", out string text)) return false;
                entry = CreateBotActionEntry("<msg>", text, "msg");
                return true;
            }
            case "reply_message":
            {
                if (!TryGetRequiredNonEmptyString(obj, "text", out string text)) return false;
                if (!TryGetOptionalLong(obj, "to", out long? to)) return false;
                if (!TryGetOptionalString(obj, "quote", out string? quote)) return false;
                string header = BuildTagHeader("reply", ("to", FormatOptionalLong(to)), ("quote", quote));
                entry = CreateBotActionEntry(header, text, "reply", to);
                return true;
            }
            case "react_message":
            {
                if (!TryGetRequiredNonEmptyString(obj, "emoji", out string emoji)) return false;
                if (!TryGetOptionalLong(obj, "to", out long? to)) return false;
                string header = BuildTagHeader("react", ("to", FormatOptionalLong(to)));
                entry = CreateBotActionEntry(header, emoji, "react", to);
                return true;
            }
            case "send_sticker":
            {
                if (!TryGetRequiredNonEmptyString(obj, "id", out string handle)) return false;
                entry = CreateBotActionEntry("<sticker>", handle, "sticker");
                return true;
            }
            case "send_gif":
            {
                if (!TryGetRequiredNonEmptyString(obj, "id", out string handle)) return false;
                entry = CreateBotActionEntry("<gif>", handle, "gif");
                return true;
            }
            case "send_image":
            {
                if (!TryGetRequiredNonEmptyString(obj, "id", out string handle)) return false;
                if (!TryGetOptionalString(obj, "caption", out string? caption)) return false;
                if (!TryGetOptionalLong(obj, "to", out long? to)) return false;
                if (!TryGetOptionalString(obj, "kind", out string? kind)) return false;
                string header = BuildTagHeader("image", ("id", handle), ("to", FormatOptionalLong(to)), ("kind", kind));
                entry = CreateBotActionEntry(header, caption ?? string.Empty, "image", to);
                return true;
            }
            case "send_document":
            {
                if (!TryGetRequiredNonEmptyString(obj, "id", out string handle)) return false;
                if (!TryGetOptionalString(obj, "caption", out string? caption)) return false;
                if (!TryGetOptionalLong(obj, "to", out long? to)) return false;
                string header = BuildTagHeader("document", ("id", handle), ("to", FormatOptionalLong(to)));
                entry = CreateBotActionEntry(header, caption ?? string.Empty, "document", to);
                return true;
            }
            case "remember":
            {
                if (!TryGetRequiredNonEmptyString(obj, "content", out string content)) return false;
                if (!TryGetOptionalString(obj, "about", out string? about)) return false;
                if (!TryGetOptionalString(obj, "category", out string? category)) return false;
                string header = BuildTagHeader("remember", ("about", about), ("category", category));
                entry = CreateBotActionEntry(header, content, "remember");
                return true;
            }
            case "forget_memory":
            {
                if (!TryGetRequiredNonEmptyString(obj, "id", out string memId)) return false;
                if (!TryGetOptionalString(obj, "reason", out string? reason)) return false;
                string header = BuildTagHeader("forget", ("id", memId));
                entry = CreateBotActionEntry(header, reason ?? string.Empty, "forget");
                return true;
            }
            case "set_hot_memory":
            {
                if (!TryGetOptionalString(obj, "key", out string? key)) return false;
                if (!TryGetOptionalString(obj, "content", out string? content)) return false;
                if (!TryGetOptionalBool(obj, "clear", out bool clear)) return false;
                string resolvedKey = string.IsNullOrWhiteSpace(key) ? "general" : key;
                string header = BuildTagHeader("hot", ("key", resolvedKey), ("clear", clear ? "true" : null));
                entry = CreateBotActionEntry(header, clear ? string.Empty : (content ?? string.Empty), "hot");
                return true;
            }
            case "caption_media":
            {
                if (!TryGetRequiredNonEmptyString(obj, "description", out string desc)) return false;
                if (!TryGetOptionalLong(obj, "to", out long? to)) return false;
                string header = BuildTagHeader("caption", ("to", FormatOptionalLong(to)));
                entry = CreateBotActionEntry(header, desc, "caption", to);
                return true;
            }
            case "save_gif":
            {
                if (!TryGetRequiredStringAllowEmpty(obj, "caption", out string caption)) return false;
                if (!TryGetOptionalLong(obj, "to", out long? to)) return false;
                string header = BuildTagHeader("save_gif", ("to", FormatOptionalLong(to)));
                entry = CreateBotActionEntry(header, caption, "save_gif", to);
                return true;
            }
            case "pin_media":
            {
                if (!TryGetRequiredNonEmptyString(obj, "id", out string handle)) return false;
                if (!TryGetOptionalString(obj, "kind", out string? kind)) return false;
                if (!TryGetOptionalLong(obj, "slot", out long? slot)) return false;
                if (!TryGetOptionalString(obj, "note", out string? note)) return false;
                string resolvedKind = string.IsNullOrWhiteSpace(kind) ? "sticker" : kind;
                long resolvedSlot = slot ?? 1;
                string header = BuildTagHeader("pin", ("id", handle), ("kind", resolvedKind), ("slot", resolvedSlot.ToString(CultureInfo.InvariantCulture)));
                entry = CreateBotActionEntry(header, note ?? string.Empty, "pin");
                return true;
            }
            case "unpin_media":
            {
                if (!TryGetOptionalString(obj, "kind", out string? kind)) return false;
                if (!TryGetOptionalLong(obj, "slot", out long? slot)) return false;
                string resolvedKind = string.IsNullOrWhiteSpace(kind) ? "sticker" : kind;
                long resolvedSlot = slot ?? 1;
                string header = BuildTagHeader("unpin", ("kind", resolvedKind), ("slot", resolvedSlot.ToString(CultureInfo.InvariantCulture)));
                entry = CreateBotActionEntry(header, string.Empty, "unpin");
                return true;
            }
            default:
                return false;
        }
    }

    private static ParsedChatEntryModel CreateBotActionEntry(
        string header,
        string body,
        string actionKind,
        long? targetMessageId = null) => new()
    {
        Header = header,
        Body = body,
        TargetMessageId = targetMessageId,
        ActionKind = actionKind,
        Sender = "Nox",
        IsBot = true
    };

    private static bool TryParseActionToolResult(string textContent, out bool isError, out string? errorText)
    {
        isError = false;
        errorText = null;
        if (string.IsNullOrWhiteSpace(textContent)) return false;

        try
        {
            using var doc = JsonDocument.Parse(textContent);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind != JsonValueKind.Null)
            {
                string err = errEl.ValueKind == JsonValueKind.String
                    ? (errEl.GetString() ?? string.Empty).Trim()
                    : errEl.GetRawText().Trim();
                if (!string.IsNullOrEmpty(err))
                {
                    isError = true;
                    errorText = err;
                    return true;
                }
            }

            if (root.TryGetProperty("ok", out var okEl))
            {
                if (okEl.ValueKind == JsonValueKind.False)
                {
                    isError = true;
                    errorText = "Action failed";
                    return true;
                }
                if (okEl.ValueKind == JsonValueKind.True)
                {
                    isError = false;
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static string BuildTagHeader(string tag, params (string Key, string? Value)[] attrs)
    {
        var sb = new StringBuilder(tag.Length + 32);
        sb.Append('<').Append(tag);
        foreach (var (key, value) in attrs)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            string clean = value.Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'').Trim();
            if (clean.Length == 0) continue;
            sb.Append(' ').Append(key).Append("=\"").Append(clean).Append('"');
        }
        sb.Append('>');
        return sb.ToString();
    }

    private static string? FormatOptionalLong(long? value) =>
        value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : null;

    private static bool TryGetRequiredNonEmptyString(JsonElement obj, string prop, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String)
            return false;
        value = (el.GetString() ?? string.Empty).Trim();
        return value.Length > 0;
    }

    private static bool TryGetRequiredStringAllowEmpty(JsonElement obj, string prop, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String)
            return false;
        value = (el.GetString() ?? string.Empty).Trim();
        return true;
    }

    private static bool TryGetOptionalString(JsonElement obj, string prop, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind == JsonValueKind.Null)
            return true;
        if (el.ValueKind != JsonValueKind.String)
            return false;
        string s = (el.GetString() ?? string.Empty).Trim();
        value = s.Length > 0 ? s : null;
        return true;
    }

    private static bool TryGetOptionalLong(JsonElement obj, string prop, out long? value)
    {
        value = null;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind == JsonValueKind.Null)
            return true;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long num))
        {
            value = num;
            return true;
        }
        if (el.ValueKind == JsonValueKind.String)
        {
            string s = (el.GetString() ?? string.Empty).Trim();
            if (s.Length == 0) return true;
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
            {
                value = parsed;
                return true;
            }
        }
        return false;
    }

    private static bool TryGetOptionalBool(JsonElement obj, string prop, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind == JsonValueKind.Null)
            return true;
        if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
        if (el.ValueKind == JsonValueKind.String)
        {
            string s = (el.GetString() ?? string.Empty).Trim();
            if (bool.TryParse(s, out bool parsed)) { value = parsed; return true; }
        }
        return false;
    }

    private static ParsedSystemSectionModel ClassifySection(string header, string content)
    {
        string hUpper = header.ToUpperInvariant();
        string badgeColor = "#A855F7";
        string icon = "⚙️";

        if (hUpper.Contains("IDENTITY") || hUpper.Contains("YOU ARE") || hUpper.Contains("ROLE"))
        {
            badgeColor = "#C084FC";
            icon = "🤖";
        }
        else if (hUpper.Contains("PROFILE") || hUpper.Contains("PARTICIPANT"))
        {
            badgeColor = "#0EA5E9";
            icon = "👤";
        }
        else if (hUpper.Contains("VOICE") || hUpper.Contains("STYLE"))
        {
            badgeColor = "#A855F7";
            icon = "🎭";
        }
        else if (hUpper.Contains("PERSPECTIVE") || hUpper.Contains("BACKGROUND"))
        {
            badgeColor = "#8B5CF6";
            icon = "🧠";
        }
        else if (hUpper.Contains("GUIDELINE") || hUpper.Contains("PROTOCOL") || hUpper.Contains("COMMUNICATION") || hUpper.Contains("TAG") || hUpper.Contains("TOOL USE") || hUpper.Contains("STATEFUL"))
        {
            badgeColor = "#7C3AED";
            icon = "📋";
        }
        else if (hUpper.Contains("TIP"))
        {
            badgeColor = "#10B981";
            icon = "💡";
        }
        else if (hUpper.Contains("SANDBOX") || hUpper.Contains("VM /DATA"))
        {
            badgeColor = "#14B8A6";
            icon = "🖥️";
        }
        else if (hUpper.Contains("STUDIO QUESTION") || hUpper.Contains("ACTIVE BACKGROUND JOB"))
        {
            badgeColor = "#F59E0B";
            icon = "⏳";
        }
        else if (hUpper.Contains("PREPROCESSOR") || hUpper.Contains("CRON"))
        {
            badgeColor = "#22C55E";
            icon = "⚙️";
        }
        else if (hUpper.Contains("MESSAGE REACTION"))
        {
            badgeColor = "#F472B6";
            icon = "👍";
        }
        else if (hUpper.Contains("EDITED MESSAGE"))
        {
            badgeColor = "#F59E0B";
            icon = "✏️";
        }
        else if (hUpper.Contains("PINNED") || hUpper.Contains("FAVORITE"))
        {
            badgeColor = "#EC4899";
            icon = "📌";
        }
        else if (hUpper.Contains("MEDIA") || hUpper.Contains("CANDIDATES") || hUpper.Contains("STICKER") || hUpper.Contains("GIF") || hUpper.Contains("RAG"))
        {
            badgeColor = "#F43F5E";
            icon = "🖼️";
        }
        else if (hUpper.Contains("PREFERENCE"))
        {
            badgeColor = "#FB7185";
            icon = "⭐";
        }
        else if (hUpper.Contains("MEMORY") || hUpper.Contains("MEMORIES") || hUpper.Contains("RECALLED"))
        {
            badgeColor = "#6366F1";
            icon = "💾";
        }
        else if (hUpper.Contains("HOT") || hUpper.Contains("SCRATCHPAD"))
        {
            badgeColor = "#F97316";
            icon = "🔥";
        }
        else if (hUpper.Contains("TASK") || hUpper.Contains("RESULT"))
        {
            badgeColor = "#EAB308";
            icon = "⚡";
        }
        else if (hUpper.Contains("TIME") || hUpper.Contains("CURRENT") || hUpper.Contains("GUEST MODE"))
        {
            badgeColor = "#06B6D4";
            icon = "⏱️";
        }

        return new ParsedSystemSectionModel
        {
            Header = header,
            Content = content,
            BadgeColor = badgeColor,
            SectionIcon = icon
        };
    }

    public static List<ParsedReactionChipModel> ParseReactionChips(string? reactionsText)
    {
        var chips = new List<ParsedReactionChipModel>();
        if (string.IsNullOrWhiteSpace(reactionsText)) return chips;
        string trimmedAll = reactionsText.Trim();
        if (string.Equals(trimmedAll, "(cleared)", StringComparison.OrdinalIgnoreCase)) return chips;

        foreach (var rawPart in trimmedAll.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string part = rawPart.Trim();
            if (string.IsNullOrEmpty(part)) continue;

            int spaceIdx = part.IndexOfAny(new[] { ' ', '\t' });
            string emoji;
            string reactors;
            if (spaceIdx > 0)
            {
                emoji = part[..spaceIdx].Trim();
                reactors = part[(spaceIdx + 1)..].Trim();
            }
            else
            {
                emoji = part;
                reactors = string.Empty;
            }

            bool isBot = reactors.Contains("(You)", StringComparison.OrdinalIgnoreCase);
            chips.Add(new ParsedReactionChipModel
            {
                Emoji = emoji,
                Reactors = reactors,
                IsBotInvolved = isBot
            });
        }
        return chips;
    }

    public static List<(long MessageId, string ReactionsText)> ExtractReactionDiffs(string? text)
    {
        var list = new List<(long, string)>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (Match m in ReactionDiffLineRegex.Matches(text))
        {
            if (long.TryParse(m.Groups["mid"].Value, out long mid))
            {
                string rx = m.Groups["rx"].Value.Trim();
                if (string.Equals(rx, "(cleared)", StringComparison.OrdinalIgnoreCase))
                    rx = string.Empty;
                list.Add((mid, rx));
            }
        }
        return list;
    }

    public static List<ParsedChatEntryModel> ParseChatEntries(string userText)
        => ParseChatEntries(userText, botPersonaName: null);

    private static List<ParsedChatEntryModel> ParseChatEntries(string userText, string? botPersonaName)
    {
        var entries = new List<ParsedChatEntryModel>();
        if (string.IsNullOrWhiteSpace(userText)) return entries;
        userText = NormalizeEscapedNewlines(userText);

        var matches = ChatEntryHeaderRegex.Matches(userText);
        if (matches.Count > 0)
        {
            if (matches[0].Index > 0)
            {
                string pre = userText[..matches[0].Index].Trim();
                if (!string.IsNullOrWhiteSpace(pre))
                {
                    entries.Add(new ParsedChatEntryModel
                    {
                        Header = "[CONTEXT]",
                        Body = pre
                    });
                }
            }

            List<(long MessageId, string ReactionsText)>? earlierReactions = null;

            for (int i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                string header = match.Groups[1].Value.Trim();
                int bodyStart = match.Index + match.Length;
                int bodyEnd = (i + 1 < matches.Count) ? matches[i + 1].Index : userText.Length;
                string body = userText[bodyStart..bodyEnd].Trim();

                if (string.IsNullOrWhiteSpace(body) &&
                    (header.Contains("Chat:", StringComparison.OrdinalIgnoreCase) ||
                     header.StartsWith("===", StringComparison.Ordinal) ||
                     string.Equals(header, "[NEW MESSAGES]", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(header, "[CONTEXT DIFF]", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                bool isEvent = header.StartsWith("[CHAT EVENT", StringComparison.OrdinalIgnoreCase);

                long? messageId = null;
                string sender = string.Empty;
                string rawSender = string.Empty;
                bool isMember = false;
                bool isBanned = false;
                string warningBadge = string.Empty;
                if (!isEvent)
                {
                    var sMatch = SenderLineRegex.Match(header);
                    if (sMatch.Success)
                    {
                        if (long.TryParse(sMatch.Groups["mid"].Value, out long parsedMid))
                            messageId = parsedMid;
                        rawSender = sMatch.Groups["sender"].Value;
                        sender = CleanSenderName(rawSender);
                        string tags = sMatch.Groups["tags"].Value;
                        if (!string.IsNullOrEmpty(tags))
                        {
                            foreach (Match tm in SenderTagTokenRegex.Matches(tags))
                            {
                                string tok = tm.Groups["tok"].Value.Trim();
                                if (string.Equals(tok, "member", StringComparison.OrdinalIgnoreCase))
                                    isMember = true;
                                else if (string.Equals(tok, "banned", StringComparison.OrdinalIgnoreCase))
                                    isBanned = true;
                                else if (tok.StartsWith("warned", StringComparison.OrdinalIgnoreCase) ||
                                         tok.StartsWith("rule warnings", StringComparison.OrdinalIgnoreCase))
                                    warningBadge = tok.ToUpperInvariant();
                            }
                        }
                    }
                }

                string? inlineReactions = null;
                if (messageId.HasValue && !string.IsNullOrEmpty(body))
                {
                    var rxMatch = TrailingReactionsRegex.Match(body);
                    if (rxMatch.Success)
                    {
                        inlineReactions = rxMatch.Groups["rx"].Value.Trim();
                        body = body[..rxMatch.Index].TrimEnd();
                    }
                }
                else if (header.StartsWith("MESSAGE REACTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match em in EarlierReactionLineRegex.Matches(body))
                    {
                        if (long.TryParse(em.Groups["mid"].Value, out long emid))
                        {
                            (earlierReactions ??= new()).Add((emid, em.Groups["rx"].Value.Trim()));
                        }
                    }
                }

                bool isBot = !isEvent && (header.Contains("(You)", StringComparison.OrdinalIgnoreCase) ||
                             header.Contains("(bot)", StringComparison.OrdinalIgnoreCase) ||
                             rawSender.Contains("(You)", StringComparison.OrdinalIgnoreCase) ||
                             rawSender.Contains("(bot)", StringComparison.OrdinalIgnoreCase) ||
                             (!string.IsNullOrEmpty(botPersonaName) && string.Equals(sender, botPersonaName, StringComparison.OrdinalIgnoreCase)) ||
                             string.Equals(sender, "Nox", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(sender, "Bot", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(sender, "Assistant", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(sender, "Minthara", StringComparison.OrdinalIgnoreCase));

                var entry = new ParsedChatEntryModel
                {
                    Header = header,
                    Body = body,
                    MessageId = messageId,
                    Sender = sender,
                    WarningBadge = warningBadge,
                    IsBot = isBot,
                    IsMember = isMember,
                    IsEvent = isEvent,
                    IsBanned = isBanned
                };
                if (!string.IsNullOrEmpty(inlineReactions))
                {
                    entry.SetReactions(inlineReactions);
                }
                entries.Add(entry);
            }

            if (earlierReactions != null)
            {
                foreach (var (emid, rx) in earlierReactions)
                {
                    foreach (var entry in entries)
                    {
                        if (entry.MessageId == emid && !entry.HasReactions)
                        {
                            entry.SetReactions(rx);
                        }
                    }
                }
            }

            return entries;
        }

        // If no explicit [#1234 ...] headers, split by double newlines (paragraphs)
        var blocks = userText.Split(new[] { "\n\n", "\r\n\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (blocks.Length > 1)
        {
            foreach (var b in blocks)
            {
                string trimmed = b.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    entries.Add(new ParsedChatEntryModel
                    {
                        Header = string.Empty,
                        Body = trimmed
                    });
                }
            }
            return entries;
        }

        // Or if multiline with newlines, treat each non-empty line as an individual entry
        if (userText.Contains('\n'))
        {
            var lines = userText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length > 1)
            {
                foreach (var l in lines)
                {
                    string trimmed = l.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed))
                    {
                        entries.Add(new ParsedChatEntryModel
                        {
                            Header = string.Empty,
                            Body = trimmed
                        });
                    }
                }
                return entries;
            }
        }

        return entries;
    }

    private static RawApiCallImageItem? ResolveInlineImage(string dataUrl, RawApiCallItemModel call,
        List<RawApiCallImageItem> remaining)
    {
        if (string.IsNullOrWhiteSpace(dataUrl) || !dataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            int comma = dataUrl.IndexOf(',');
            if (comma <= 0 || !dataUrl[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
            byte[] bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            // The probe captures the same bytes separately from the raw JSON. Reuse
            // that bitmap and consume its fallback entry instead of rendering it twice.
            var image = remaining.FirstOrDefault(i => string.Equals(i.ContentHash, hash, StringComparison.OrdinalIgnoreCase));
            if (image != null)
            {
                remaining.Remove(image);
                image.Label = $"Image #{call.Images.IndexOf(image) + 1} (inline)";
                return image;
            }
            using var ms = new MemoryStream(bytes);
            image = new RawApiCallImageItem
            {
                Label = $"Image #{call.Images.Count + 1} (inline)",
                ContentHash = hash,
                MimeType = dataUrl[5..dataUrl.IndexOf(';')],
                EncodedBytes = bytes,
                Preview = new Bitmap(ms)
            };
            call.Images.Add(image);
            return image;
        }
        catch { return null; }
    }
}
