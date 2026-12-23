using System.Globalization;
using System.Text;

namespace Inkwright.Fonts;

/// <summary>
/// Finds installed fonts for text the requested font cannot draw. The built-in fourteen know the
/// WinAnsi characters only and write a question mark for any other, so Russian, Greek or Polish
/// text needs a font from the machine. Text its own font covers never gets this far.
/// </summary>
internal sealed class FontFallback
{
    /// <summary>
    /// Families to look through for a character of any script, most useful first. The small fonts
    /// come before the East Asian ones, which take tens of megabytes to read.
    /// </summary>
    internal static readonly string[] AnyScript =
    [
        "Arial", "DejaVu Sans", "Liberation Sans", "Noto Sans", "Segoe UI", "Segoe UI Symbol",
        "SimSun", "Microsoft YaHei", "Noto Sans CJK SC", "Noto Sans CJK JP", "Yu Gothic",
        "Malgun Gothic", "Arial Unicode MS",
    ];

    // Stand-ins for the built-in families. The first three of each were drawn to the widths of the
    // font they replace, so the Latin part of a run measures the same after the switch.
    private static readonly string[] SansSerif =
        ["Arial", "Liberation Sans", "Arimo", "DejaVu Sans", "Noto Sans"];

    private static readonly string[] Serif =
        ["Times New Roman", "Liberation Serif", "Tinos", "DejaVu Serif", "Noto Serif"];

    private static readonly string[] Monospaced =
        ["Courier New", "Liberation Mono", "Cousine", "DejaVu Sans Mono", "Noto Sans Mono"];

    private readonly PdfFontCollection _fonts;
    private readonly Func<string, bool, bool, string?> _locate;
    private readonly Dictionary<(string Family, bool Bold, bool Italic), Face?> _families = [];
    private readonly Dictionary<string, Face?> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Letter, string[] LookAlikes, bool Bold, bool Italic), PdfFont?> _letters = [];

    /// <param name="fonts">The fonts of the document being drawn.</param>
    /// <param name="locate">Finds a font file by family, bold and italic.</param>
    internal FontFallback(PdfFontCollection fonts, Func<string, bool, bool, string?> locate)
    {
        _fonts = fonts;
        _locate = locate;
    }

    /// <summary>
    /// Picks the font for a run set in a built-in one. When letters are missing, the whole run moves
    /// to the installed font of the same design, so that a word never mixes two of them. A missing
    /// sign, such as the one of the rouble, moves alone: one of them in a paragraph is no reason for
    /// the paragraph to look unlike its neighbours.
    /// </summary>
    /// <param name="requested">The font the run asks for.</param>
    /// <param name="text">The text of the run.</param>
    internal FontSelection Select(Standard14Font requested, string text)
    {
        // Symbol and ZapfDingbats have codes of their own rather than characters. For the others
        // most text is plain ASCII, which one vectorised look settles.
        if (requested.IsSymbolic || !text.AsSpan().ContainsAnyExceptInRange(' ', '~') ||
            IsDrawn(text, Standard14PdfFont.IsWinAnsi))
        {
            return new FontSelection(_fonts.Standard(requested), requested.Ascender, [], null);
        }

        string[] lookAlikes = LookAlikesOf(requested);
        PdfFont font = StandIn(requested, text, lookAlikes, lettersOnly: true) ?? _fonts.Standard(requested);
        return new FontSelection(font, requested.Ascender, lookAlikes, IsDrawn(text, font.Supports) ? null : this);
    }

    /// <summary>Picks the font for a run set in an installed one, which always stays the main font.</summary>
    /// <param name="requested">The font the run asks for.</param>
    /// <param name="text">The text of the run.</param>
    internal FontSelection Select(PdfFont requested, string text) =>
        new(requested, requested.Ascent, [], IsDrawn(text, requested.Supports) ? null : this);

    /// <summary>
    /// Picks one font for a short text the library sets by itself, such as the name in a signature:
    /// the built-in one when it has every character, otherwise the one that has the most of them.
    /// </summary>
    /// <param name="requested">The built-in font the text is normally set in.</param>
    /// <param name="text">The text, all of it.</param>
    internal PdfFont ForLabel(Standard14Font requested, string text) =>
        StandIn(requested, text, [.. LookAlikesOf(requested), .. AnyScript], lettersOnly: false) ??
        _fonts.Standard(requested);

    /// <summary>
    /// The text as a font should be asked to draw it. A blank the font has no glyph for becomes a
    /// space and an invisible mark is left out; either would come out as a box or a question mark.
    /// </summary>
    /// <param name="font">The font the text is drawn with.</param>
    /// <param name="text">The text.</param>
    internal static string Drawable(PdfFont font, string text)
    {
        if (IsDrawn(text, font.Supports))
            return text;

        var drawable = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (font.Supports(rune.Value) || !DrawsNothing(rune))
                drawable.Append(rune.ToString());
            else if (Rune.IsWhiteSpace(rune))
                drawable.Append(' ');
        }

        return drawable.ToString();
    }

    /// <summary>
    /// Cuts a word into pieces that one font each can draw. A letter stays with its marks, and
    /// what no font has remains with the main one, which shows it as missing.
    /// </summary>
    /// <param name="run">The font chosen for the run.</param>
    /// <param name="word">The word.</param>
    internal List<(PdfFont Font, string Text)> Split(FontSelection run, string word)
    {
        PdfFont main = run.Font;
        if (IsDrawn(word, main.Supports))
            return [(main, word)];

        List<(PdfFont Font, string Text)> pieces = [];
        var piece = new StringBuilder();
        PdfFont current = main;

        for (int start = 0; start < word.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(word.AsSpan(start));
            string letter = word.Substring(start, length);
            start += length;

            PdfFont font = CountMissing(letter, main.Supports) == 0 ? main : ForLetter(run, letter) ?? main;
            string drawable = Drawable(font, letter);
            if (drawable.Length == 0)
                continue;

            if (font != current && piece.Length > 0)
            {
                pieces.Add((current, piece.ToString()));
                piece.Clear();
            }

            current = font;
            piece.Append(drawable);
        }

        if (piece.Length > 0)
            pieces.Add((current, piece.ToString()));

        return pieces;
    }

    private static string[] LookAlikesOf(Standard14Font font) =>
        font.Name.StartsWith("Times", StringComparison.Ordinal) ? Serif :
        font.Name.StartsWith("Courier", StringComparison.Ordinal) ? Monospaced :
        SansSerif;

    /// <summary>The installed font that has more of the text than the built-in one, if any does.</summary>
    private PdfFont? StandIn(Standard14Font requested, string text, string[] families, bool lettersOnly)
    {
        bool bold = requested.Name.Contains("Bold", StringComparison.Ordinal);
        bool italic = requested.ItalicAngle != 0;
        int fewest = CountMissing(text, Standard14PdfFont.IsWinAnsi, lettersOnly);
        Face? best = null;

        foreach (string family in families)
        {
            if (fewest == 0)
                break;

            if (Find(family, bold, italic) is { } face &&
                CountMissing(text, face.Has, lettersOnly) is int missing && missing < fewest)
            {
                (best, fewest) = (face, missing);
            }
        }

        return best is null ? null : _fonts.EmbedFile(best.Path, best.Program);
    }

    /// <summary>An installed font that has a letter together with all its marks.</summary>
    private PdfFont? ForLetter(FontSelection run, string letter)
    {
        (bool bold, bool italic) = StyleOf(run.Font);
        var key = (letter, run.LookAlikes, bold, italic);
        if (_letters.TryGetValue(key, out PdfFont? known))
            return known;

        PdfFont? found = null;
        foreach (string family in run.LookAlikes.Concat(AnyScript))
        {
            if (Find(family, bold, italic) is { } face && CountMissing(letter, face.Has) == 0)
            {
                found = _fonts.EmbedFile(face.Path, face.Program);
                break;
            }
        }

        return _letters[key] = found;
    }

    private static (bool Bold, bool Italic) StyleOf(PdfFont font) => font switch
    {
        Standard14PdfFont builtIn =>
            (builtIn.BaseFont.Contains("Bold", StringComparison.Ordinal), builtIn.Metrics.ItalicAngle != 0),
        EmbeddedTrueTypeFont embedded => (embedded.Program.Weight >= 600, embedded.Program.ItalicAngle != 0),
        _ => (false, false),
    };

    private Face? Find(string family, bool bold, bool italic)
    {
        if (_families.TryGetValue((family, bold, italic), out Face? known))
            return known;

        Face? face = _locate(family, bold, italic) is { } path ? Read(path) : null;
        return _families[(family, bold, italic)] = face;
    }

    private Face? Read(string path)
    {
        if (_files.TryGetValue(path, out Face? known))
            return known;

        Face? face = null;
        try
        {
            var program = TrueTypeFont.Load(path);
            _ = program.GetGlyph(' '); // A damaged character map shows itself here, not half way through a run.

            // The caller never named this font, so going past its licence was not their decision.
            if (!program.EmbeddingRestricted)
                face = new Face(path, program);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           InvalidDataException or ArgumentException or OverflowException or
                                           IndexOutOfRangeException)
        {
            // An unreadable font is passed over, and the next family gets its turn.
        }

        return _files[path] = face;
    }

    /// <summary>Whether a font has a glyph for everything in the text except its line breaks.</summary>
    private static bool IsDrawn(string text, Predicate<int> has)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!has(rune.Value) && rune.Value is not ('\r' or '\n'))
                return false;
        }

        return true;
    }

    /// <summary>How many characters of the text a font lacks that are worth looking for in another.</summary>
    /// <param name="text">The text.</param>
    /// <param name="has">Whether the font has a character.</param>
    /// <param name="lettersOnly">Whether to count what words are made of and pass over the signs.</param>
    private static int CountMissing(string text, Predicate<int> has, bool lettersOnly = false)
    {
        int missing = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (has(rune.Value) || DrawsNothing(rune))
                continue;

            // Private and unassigned codes mean nothing outside the font they were made for.
            bool wanted = Rune.GetUnicodeCategory(rune) switch
            {
                UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned => false,
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark => true,
                _ => !lettersOnly || Rune.IsLetter(rune),
            };

            if (wanted)
                missing++;
        }

        return missing;
    }

    private static bool DrawsNothing(Rune rune) =>
        Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) || rune.Value is
            0x034F or 0x061C or 0x180E or 0xFEFF or
            (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x206F) or
            (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0000 and <= 0xE0FFF);

    private sealed record Face(string Path, TrueTypeFont Program)
    {
        internal bool Has(int codePoint) => Program.GetGlyph(codePoint) != 0;
    }
}

/// <summary>The font one run of text is drawn with.</summary>
/// <param name="Font">The main font of the run.</param>
/// <param name="Ascent">
/// The ascent of the font the run asked for, in units of 1/1000 em. Lines are placed by it, so text
/// that had to change its font keeps the baseline of the text beside it.
/// </param>
/// <param name="LookAlikes">The families drawn like the font the run asked for, to be searched first.</param>
/// <param name="Fallback">
/// Where to look for the characters the main font lacks, or <see langword="null"/> when it draws
/// the run as it is written.
/// </param>
internal readonly record struct FontSelection(PdfFont Font, int Ascent, string[] LookAlikes, FontFallback? Fallback);
