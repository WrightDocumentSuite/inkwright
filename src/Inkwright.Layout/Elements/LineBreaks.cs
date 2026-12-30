using System.Buffers;

namespace Inkwright.Layout.Elements;

/// <summary>
/// Where a line of text may end, after UAX #14: at a space, after a hyphen inside a word, and
/// between Chinese or Japanese characters, except where their typography keeps a sign with its text.
/// </summary>
internal static class LineBreaks
{
    /// <summary>
    /// Signs that never begin a line: what closes, ends or repeats the character before it. The set
    /// is the one Word uses by default, so the small kana are not in it.
    /// </summary>
    private static readonly SearchValues<char> Closing = SearchValues.Create(
        "!%),.:;?]}\u00A2\u00B0\u2019\u201D\u2025\u2026\u2030\u2032\u2033\u2103" +
        "、。々〉》」』】〕〗〙〛〞〟\u3099\u309A\u309B\u309Cゝゞ・ヽヾ" +
        "！％），．：；？］｝｠｡｣､･ﾞﾟ￠" +
        "\uFE00\uFE01\uFE02\uFE03\uFE04\uFE05\uFE06\uFE07\uFE08\uFE09\uFE0A\uFE0B\uFE0C\uFE0D\uFE0E\uFE0F\uDB40");

    /// <summary>Signs that never end a line: what opens the character after it.</summary>
    private static readonly SearchValues<char> Opening = SearchValues.Create("〈《「『【〔〖〘〚〝＄（［｛｟｢￡￥");

    /// <summary>Whether a character is a space at which a line may end.</summary>
    internal static bool IsGap(char c) => char.IsWhiteSpace(c) && !IsNoBreakSpace(c);

    /// <summary>The spaces that hold a line together: the plain one, the narrow one and the one as wide as a digit.</summary>
    internal static bool IsNoBreakSpace(char c) => c is '\u00A0' or '\u202F' or '\u2007';

    /// <summary>
    /// Whether a line may end after a character. A hyphen or a dash divides a word only after some of
    /// it: at the start it is a minus or the mark of an option, and belongs to what follows.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="index">Where the character is.</param>
    /// <param name="inWord">Whether a letter or a digit of the same word precedes it.</param>
    /// <param name="next">The character after it, or a space at the end of the paragraph.</param>
    internal static bool IsAfter(string text, int index, bool inWord, char next)
    {
        char c = text[index];
        if (IsDivider(c))
            return inWord && !IsDivider(next) && !IsNoBreakSpace(next);

        if (c < '\u2019')
            return false;

        // The quotation marks of Chinese are the ones of English, so what they close tells them apart.
        bool wide = IsWide(text, index) || (c is '\u2019' or '\u201D' && index > 0 && IsWide(text, index - 1));
        return wide && !Opening.Contains(c) && !Closing.Contains(next) && !IsNoBreakSpace(next);
    }

    private static bool IsDivider(char c) => c is '-' or '\u2013' or '\u2014' or '/';

    /// <summary>Whether a character is one of Chinese or Japanese writing, which puts no spaces between words.</summary>
    private static bool IsWide(string text, int index) => text[index] is
        (>= '\u3001' and <= '\u312F') or (>= '\u31C0' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or
        (>= '\uF900' and <= '\uFAFF') or (>= '\uFF01' and <= '\uFF9F') or (>= '\uFFE0' and <= '\uFFE6') ||
        (char.IsLowSurrogate(text[index]) && index > 0 && text[index - 1] is >= '\uD840' and <= '\uD8BF');
}
