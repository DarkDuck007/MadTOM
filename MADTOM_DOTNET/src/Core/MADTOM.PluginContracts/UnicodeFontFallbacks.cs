using Avalonia;
using Avalonia.Media;

namespace MADTOM.PluginContracts;

/// <summary>
/// Configures broad cross-platform Unicode font fallbacks for Avalonia's <see cref="FontManager"/>.
/// In particular, Mathematical Alphanumeric Symbols (U+1D400–U+1D7FF) are routed to single-weight
/// math/symbol fonts first so Avalonia does not fall back to multi-weight families such as DejaVu Sans
/// where bold and regular styles cover disjoint mathematical codepoints (causing tofu boxes under
/// SemiBold/Regular or Bold weights).
/// </summary>
public static class UnicodeFontFallbacks
{
    public static FontManagerOptions CreateFontManagerOptions() => new()
    {
        FontFallbacks =
        [
            // Mathematical Alphanumeric Symbols (styled Latin/Greek/digits commonly used in Telegram chat names)
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans Math, Cambria Math, STIX Two Math, DejaVu Math TeX Gyre, FreeSerif, Symbola"),
                UnicodeRange = new UnicodeRange(0x1D400, 0x1D7FF),
            },
            // Letterlike symbols, arrows, math operators, and technical symbols (e.g. ⋆ U+22C6)
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans Math, Noto Sans Symbols, Noto Sans Symbols 2, Cambria Math, Segoe UI Symbol, Apple Symbols, Symbola, DejaVu Sans"),
                UnicodeRange = new UnicodeRange(0x2100, 0x23FF),
            },
            // Enclosed alphanumerics, box/block/geometric shapes, misc symbols, dingbats
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans Symbols 2, Noto Sans Symbols, Segoe UI Symbol, Apple Symbols, Symbola, DejaVu Sans"),
                UnicodeRange = new UnicodeRange(0x2460, 0x27BF),
            },
            // Supplemental arrows & miscellaneous symbols and arrows
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans Symbols 2, Noto Sans Symbols, Noto Sans Math, Segoe UI Symbol, Apple Symbols, Symbola, DejaVu Sans"),
                UnicodeRange = new UnicodeRange(0x2900, 0x2BFF),
            },
            // Enclosed Alphanumeric Supplement (squared letters, regional indicators)
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Color Emoji, Segoe UI Emoji, Apple Color Emoji, Noto Sans Symbols 2, Symbola"),
                UnicodeRange = new UnicodeRange(0x1F100, 0x1F1FF),
            },
            // Emoji, pictographs, and supplemental symbols
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Color Emoji, Segoe UI Emoji, Apple Color Emoji, Noto Sans Symbols 2, Symbola"),
                UnicodeRange = new UnicodeRange(0x1F000, 0x1FAFF),
            },
            // CJK Unified Ideographs, radicals, kana, punctuation
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans CJK JP, Noto Sans CJK SC, Noto Sans CJK TC, Noto Sans CJK KR, Yu Gothic UI, Microsoft YaHei, PingFang SC"),
                UnicodeRange = new UnicodeRange(0x2E80, 0x9FFF),
            },
            // Hangul Syllables
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans CJK KR, Malgun Gothic, Apple SD Gothic Neo, Noto Sans CJK JP"),
                UnicodeRange = new UnicodeRange(0xAC00, 0xD7AF),
            },
            // Halfwidth and Fullwidth Forms (e.g. ＤＯＰＡＭＩＮＥ)
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans CJK JP, Noto Sans CJK SC, Yu Gothic UI, Microsoft YaHei, PingFang SC, DejaVu Sans"),
                UnicodeRange = new UnicodeRange(0xFF00, 0xFFEF),
            },
            // Broad global script catch-all (Arabic, Hebrew, Thai, Devanagari, Cyrillic, Greek, etc.)
            new FontFallback
            {
                FontFamily = new FontFamily("Noto Sans Arabic, Noto Sans Hebrew, Noto Sans Thai, Noto Sans Devanagari, Noto Sans, Segoe UI, Arial Unicode MS, DejaVu Sans, FreeSans, Symbola"),
                UnicodeRange = UnicodeRange.Default,
            },
        ],
    };

    public static AppBuilder WithUnicodeFontFallbacks(this AppBuilder builder)
        => builder.With(CreateFontManagerOptions());
}
