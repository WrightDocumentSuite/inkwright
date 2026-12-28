using System.Globalization;
using System.Text;
using Inkwright.Content;
using Inkwright.Fonts;

namespace Inkwright.Layout.Elements;

/// <summary>
/// A paragraph of styled runs. Lines are broken greedily at the points UAX #14 calls direct break
/// opportunities — spaces, hyphens and the ends of CJK glyphs — and a paragraph that runs past the
/// bottom of a page keeps its place so the rest continues on the next one. A no-break space, the
/// minus of a number and a change of style in the middle of a word are no places to break a line.
/// </summary>
public sealed class TextElement : LayoutElement
{
    private readonly List<Run> _runs = [];
    private List<Line>? _lines;
    private double _lineWidth = -1;
    private string _dynamicKey = string.Empty;
    private int _drawnLines;

    /// <summary>The style runs inherit when they set nothing of their own.</summary>
    public TextStyle BaseStyle { get; set; } = TextStyle.Default;

    /// <summary>The structure type this text takes in a tagged document.</summary>
    public string SemanticTag { get; set; } = "P";

    /// <inheritdoc />
    public override bool HasMoreContent => _lines is not null && _drawnLines < _lines.Count;

    /// <summary>Appends a run of text.</summary>
    /// <param name="text">The text to append.</param>
    /// <param name="style">The style, or the base style when omitted.</param>
    public void Add(string text, TextStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        _runs.Add(new Run(text, null, style));
        Invalidate();
    }

    /// <summary>Appends a run whose text depends on the page it lands on.</summary>
    /// <param name="resolve">Produces the text from the page numbering.</param>
    /// <param name="style">The style, or the base style when omitted.</param>
    public void Add(Func<PageContext, string> resolve, TextStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        _runs.Add(new Run(null, resolve, style));
        Invalidate();
    }

    /// <inheritdoc />
    public override void Reset()
    {
        _drawnLines = 0;
        Invalidate();
    }

    /// <inheritdoc />
    public override SpacePlan Measure(LayoutSize available, LayoutContext context)
    {
        if (available.Width <= 0)
            return SpacePlan.Wrap("no width for text");

        Build(available.Width, context);

        if (_lines!.Count == 0)
            return SpacePlan.Empty();

        if (_drawnLines >= _lines.Count)
            return SpacePlan.Empty();

        double height = 0;
        double width = 0;
        int fitted = 0;

        for (int i = _drawnLines; i < _lines.Count; i++)
        {
            double next = height + _lines[i].Height;
            if (next > available.Height + 0.01)
                break;

            height = next;
            width = Math.Max(width, _lines[i].Width);
            fitted++;
        }

        if (fitted == 0)
            return SpacePlan.Wrap($"a line of {_lines[_drawnLines].Height:0.##} pt does not fit in {available.Height:0.##} pt");

        return _drawnLines + fitted >= _lines.Count
            ? SpacePlan.Full(width, height)
            : SpacePlan.Partial(width, height);
    }

    /// <inheritdoc />
    public override void Draw(LayoutSize available, LayoutContext context)
    {
        Build(available.Width, context);

        if (_lines!.Count == 0)
            return;

        double y = 0;
        using IDisposable tag = context.MarkedOrNothing(SemanticTag);

        // The counting pass runs without a canvas: the state still has to advance, or the paragraph
        // would claim to have more content for ever and the page count would never settle.
        while (_drawnLines < _lines.Count)
        {
            Line line = _lines[_drawnLines];
            if (y + line.Height > available.Height + 0.01)
                break;

            if (context.Canvas is { } canvas)
                DrawLine(canvas, line, available.Width, y);

            y += line.Height;
            _drawnLines++;
        }
    }

    private void DrawLine(LayoutCanvas canvas, Line line, double availableWidth, double top)
    {
        TextAlignment alignment = BaseStyle.Alignment;
        double free = Math.Max(0, availableWidth - line.Width);
        double x = alignment switch
        {
            TextAlignment.Center => free / 2,
            TextAlignment.Right => free,
            _ => 0,
        };

        // Justification stretches the gaps between words, never the words themselves.
        double extraPerGap = 0;
        if (alignment == TextAlignment.Justify && !line.IsLast && line.GapCount > 0)
            extraPerGap = free / line.GapCount;

        double baseline = top + line.Ascent;
        IReadOnlyList<Fragment> fragments = line.Fragments;

        // One text object per line, with runs of the same style and font joined into a single
        // showing operator. Emitting a whole text object per word triples the size of a page and
        // makes reading it back measurably slower.
        ContentCanvas content = canvas.Content;
        content.BeginText();

        Fragment active = default;
        List<(Fragment Fragment, double X)>? decorations = null;
        int index = 0;

        while (index < fragments.Count)
        {
            Fragment first = fragments[index];
            double runStart = x;
            double runWidth = first.Width + (first.IsGap ? extraPerGap : 0);
            int end = index + 1;

            while (extraPerGap == 0 && end < fragments.Count && fragments[end].LooksLike(first))
            {
                runWidth += fragments[end].Width;
                end++;
            }

            string text = end == index + 1 ? first.Text : Join(fragments, index, end);

            if (text.Length > 0)
            {
                if (!first.LooksLike(active))
                {
                    content.FillColor(first.Style.Color);
                    content.Font(first.Font, first.Style.Size);
                    content.CharSpacing(first.Style.LetterSpacing);
                    active = first;
                }

                content.TextMatrix(new PdfMatrix(1, 0, 0, -1, runStart, baseline));
                content.ShowText(first.Font.Encode(text));

                if (first.Style.Underline || first.Style.Strikethrough)
                {
                    decorations ??= [];
                    decorations.Add((first with { Width = runWidth }, runStart));
                }
            }

            x += runWidth;
            index = end;
        }

        content.EndText();

        if (decorations is null)
            return;

        foreach ((Fragment fragment, double at) in decorations)
            DrawDecorations(canvas, fragment, at, baseline);
    }

    private static string Join(IReadOnlyList<Fragment> fragments, int start, int end)
    {
        var text = new StringBuilder();
        for (int i = start; i < end; i++)
            text.Append(fragments[i].Text);

        return text.ToString();
    }

    private static void DrawDecorations(LayoutCanvas canvas, Fragment fragment, double x, double baseline)
    {
        double thickness = Math.Max(0.4, fragment.Style.Size / 16);

        if (fragment.Style.Underline)
        {
            double y = baseline + (fragment.Style.Size * 0.12);
            canvas.DrawLine(x, y, x + fragment.Width, y, thickness, fragment.Style.Color);
        }

        if (fragment.Style.Strikethrough)
        {
            double y = baseline - (fragment.Style.Size * 0.26);
            canvas.DrawLine(x, y, x + fragment.Width, y, thickness, fragment.Style.Color);
        }
    }

    private void Invalidate()
    {
        _lines = null;
        _lineWidth = -1;
    }

    private void Build(double width, LayoutContext context)
    {
        string dynamicKey = BuildDynamicKey(context);

        if (_lines is not null && Math.Abs(_lineWidth - width) < 0.01 &&
            string.Equals(_dynamicKey, dynamicKey, StringComparison.Ordinal))
        {
            return;
        }

        _lineWidth = width;
        _dynamicKey = dynamicKey;
        _lines = BreakLines(width, context);
    }

    private string BuildDynamicKey(LayoutContext context)
    {
        // Text without page-dependent runs has a constant key, and building one would allocate on
        // every measure of every cell in a long table.
        StringBuilder? key = null;

        foreach (Run run in _runs)
        {
            if (run.Resolve is null)
                continue;

            key ??= new StringBuilder();
            key.Append(run.Resolve(context.Pages)).Append('\u001F');
        }

        return key?.ToString() ?? string.Empty;
    }

    private List<Line> BreakLines(double maxWidth, LayoutContext context)
    {
        List<Line> lines = [];
        List<Fragment> current = [];
        List<Token> word = [];
        double currentWidth = 0;
        int gaps = 0;

        void Commit(bool last)
        {
            if (current.Count == 0 && !last)
            {
                lines.Add(Line.Blank(BaseStyle.LineSpacing));
                return;
            }

            if (current.Count == 0)
                return;

            // Trailing spaces do not push a line over its limit.
            while (current.Count > 0 && current[^1].IsGap)
            {
                currentWidth -= current[^1].Width;
                gaps--;
                current.RemoveAt(current.Count - 1);
            }

            if (current.Count == 0)
                return;

            lines.Add(Line.From(current, currentWidth, gaps, last));
            current = [];
            currentWidth = 0;
            gaps = 0;
        }

        foreach (Token token in Tokenize(context))
        {
            if (word.Count > 0 && !token.IsGlued)
                PlaceWord();

            // Nearly every word is one token, which needs no collecting.
            if (word.Count == 0 && !token.MayGoOn)
                Place(token);
            else
                word.Add(token);
        }

        PlaceWord();
        Commit(last: true);
        return lines;

        // What belongs together moves to the next line together. When no line is wide enough for it,
        // the seams it does have are better places to break than the middle of a number.
        void PlaceWord()
        {
            if (word.Count > 1)
            {
                double width = word.Sum(token => token.Width);
                if (width <= maxWidth + 0.01)
                {
                    if (currentWidth + width > maxWidth + 0.01 && current.Count > 0)
                        Commit(last: false);

                    foreach (Token token in word)
                        current.AddRange(token.Pieces ?? [token.Whole]);

                    currentWidth += width;
                    word.Clear();
                    return;
                }
            }

            foreach (Token token in word)
                Place(token.IsNoBreakSpace && word.Count > 1 ? token.AsGap() : token);

            word.Clear();
        }

        void Place(in Token token)
        {
            if (token.IsLineBreak)
            {
                if (current.Count == 0)
                    lines.Add(Line.Blank(token.Style.LineSpacing));
                else
                    Commit(last: true);

                return;
            }

            if (token.IsGap && current.Count == 0)
                return;

            double width = token.Width;

            if (currentWidth + width > maxWidth + 0.01 && current.Count > 0)
            {
                Commit(last: false);

                if (token.IsGap)
                    return;
            }

            if (width > maxWidth && !token.IsGap)
            {
                foreach (Fragment piece in SplitLongWord(token, maxWidth))
                {
                    if (currentWidth + piece.Width > maxWidth + 0.01 && current.Count > 0)
                        Commit(last: false);

                    current.Add(piece);
                    currentWidth += piece.Width;
                }

                return;
            }

            if (token.Pieces is { } pieces)
                current.AddRange(pieces);
            else
                current.Add(token.Whole);

            currentWidth += width;
            if (token.IsGap)
                gaps++;
        }
    }

    private static IEnumerable<Fragment> SplitLongWord(Token token, double maxWidth)
    {
        foreach (Fragment part in token.Pieces ?? [token.Whole])
        {
            int start = 0;
            double width = 0;

            for (int index = 0; index < part.Text.Length;)
            {
                // A letter keeps its marks, and a surrogate pair is one letter.
                int length = StringInfo.GetNextTextElementLength(part.Text.AsSpan(index));
                double advance = Measure(part.Text.Substring(index, length), part.Font, part.Style);
                if (width + advance > maxWidth && index > start)
                {
                    yield return part with { Text = part.Text[start..index], Width = width };
                    start = index;
                    width = 0;
                }

                index += length;
                width += advance;
            }

            if (start < part.Text.Length)
                yield return part with { Text = part.Text[start..], Width = width };
        }
    }

    private IEnumerable<Token> Tokenize(LayoutContext context)
    {
        // Both outlive a run: a word goes on through a change of style.
        bool glued = false;
        bool inWord = false;

        foreach (Run run in _runs)
        {
            TextStyle style = Combine(BaseStyle, run.Style);
            string text = run.Text ?? run.Resolve!(context.Pages);
            FontSelection font = context.SelectFont(style, text);

            int index = 0;
            while (index < text.Length)
            {
                char c = text[index];

                if (c == '\n')
                {
                    yield return Token.LineBreak(style);
                    glued = inWord = false;
                    index++;
                    continue;
                }

                if (c == '\r')
                {
                    index++;
                    continue;
                }

                int start = index;
                if (IsGap(c))
                {
                    while (index < text.Length && IsGap(text[index]) && text[index] != '\n')
                        index++;

                    yield return Shape(text[start..index], font, style, isGap: true);
                    glued = inWord = false;
                    continue;
                }

                if (IsNoBreakSpace(c))
                {
                    while (index < text.Length && IsNoBreakSpace(text[index]))
                        index++;

                    yield return Shape(text[start..index], font, style, isGap: false) with { IsNoBreakSpace = true, IsGlued = glued, MayGoOn = true };
                    glued = true;
                    inWord = false;
                    continue;
                }

                // A hyphen or a CJK glyph ends a word and stays with it.
                bool ends = false;
                while (index < text.Length && !char.IsWhiteSpace(text[index]) && !ends)
                {
                    ends = IsBreakAfter(text[index], inWord, index + 1 < text.Length ? text[index + 1] : ' ');
                    inWord = !ends && (inWord || char.IsLetterOrDigit(text[index]));
                    index++;
                }

                bool goesOn = !ends && (index == text.Length || !IsGap(text[index]));
                Token word = Shape(text[start..index], font, style, isGap: false);
                yield return glued || goesOn ? word with { IsGlued = glued, MayGoOn = goesOn } : word;
                glued = goesOn;
            }
        }
    }

    /// <summary>Measures a word or a gap, cutting the word up when no single font has all of it.</summary>
    private static Token Shape(string text, FontSelection font, TextStyle style, bool isGap)
    {
        if (font.Fallback is null)
            return Token.Of(Piece(text, font.Font, font, style, isGap));

        if (isGap)
            return Token.Of(Piece(FontFallback.Drawable(font.Font, text), font.Font, font, style, isGap));

        List<(PdfFont Font, string Text)> parts = font.Fallback.Split(font, text);
        if (parts.Count == 1)
            return Token.Of(Piece(parts[0].Text, parts[0].Font, font, style, isGap));

        var pieces = new Fragment[parts.Count];
        for (int i = 0; i < pieces.Length; i++)
            pieces[i] = Piece(parts[i].Text, parts[i].Font, font, style, isGap);

        return Token.Of(pieces, style);
    }

    private static Fragment Piece(string text, PdfFont drawn, FontSelection font, TextStyle style, bool isGap) =>
        new(text, drawn, font.Ascent, style, Measure(text, drawn, style), isGap);

    private static bool IsGap(char c) => char.IsWhiteSpace(c) && !IsNoBreakSpace(c);

    /// <summary>The spaces that hold a line together: the plain one, the narrow one and the one as wide as a digit.</summary>
    private static bool IsNoBreakSpace(char c) => c is '\u00A0' or '\u202F' or '\u2007';

    /// <summary>
    /// Whether a line may end after a character. A hyphen or a dash divides a word only after some of
    /// it: at the start it is a minus or the mark of an option, and belongs to what follows.
    /// </summary>
    /// <param name="c">The character.</param>
    /// <param name="inWord">Whether a letter or a digit of the same word precedes it.</param>
    /// <param name="next">The character after it.</param>
    private static bool IsBreakAfter(char c, bool inWord, char next) =>
        IsDivider(c)
            ? inWord && !IsDivider(next) && !IsNoBreakSpace(next)
            : c is >= '\u4E00' and <= '\u9FFF' or >= '\u3040' and <= '\u30FF' && !IsNoBreakSpace(next);

    private static bool IsDivider(char c) => c is '-' or '\u2013' or '\u2014' or '/';

    private static double Measure(string text, PdfFont font, TextStyle style)
    {
        double width = font.Measure(text, style.Size);
        if (style.LetterSpacing == 0)
            return width;

        // The spacing follows every code shown, and an embedded font shows a surrogate pair as one.
        int codes = font is EmbeddedTrueTypeFont ? text.Length - text.Count(char.IsLowSurrogate) : text.Length;
        return width + (style.LetterSpacing * codes);
    }

    private static TextStyle Combine(TextStyle baseStyle, TextStyle? style) => style ?? baseStyle;

    private readonly record struct Run(string? Text, Func<PageContext, string>? Resolve, TextStyle? Style);

    /// <summary>
    /// A word, a gap or a line break. A word that needs several fonts carries its pieces, which
    /// travel together: a change of font is no place to break a line.
    /// </summary>
    private readonly record struct Token(
        Fragment Whole, IReadOnlyList<Fragment>? Pieces, TextStyle Style, double Width, bool IsLineBreak)
    {
        internal bool IsGap => Whole.IsGap;

        /// <summary>Whether no line may end between the token before this one and this one.</summary>
        internal bool IsGlued { get; init; }

        /// <summary>Whether a glued token may follow, which only the next one tells.</summary>
        internal bool MayGoOn { get; init; }

        internal bool IsNoBreakSpace { get; init; }

        internal Token AsGap() => Pieces is null ? this with { Whole = Whole with { IsGap = true } } : this;

        internal static Token LineBreak(TextStyle style) => new(default, null, style, 0, true);

        internal static Token Of(Fragment whole) => new(whole, null, whole.Style, whole.Width, false);

        internal static Token Of(Fragment[] pieces, TextStyle style) =>
            new(default, pieces, style, pieces.Sum(piece => piece.Width), false);
    }

    /// <param name="Text">The characters to show.</param>
    /// <param name="Font">The font to show them with.</param>
    /// <param name="Ascent">The ascent of the font the style asked for, which places the line.</param>
    /// <param name="Style">The style of the run.</param>
    /// <param name="Width">The width in points.</param>
    /// <param name="IsGap">Whether this is the space between words.</param>
    private readonly record struct Fragment(
        string Text, PdfFont Font, int Ascent, TextStyle Style, double Width, bool IsGap)
    {
        internal bool LooksLike(Fragment other) => ReferenceEquals(Font, other.Font) && Style == other.Style;
    }

    private sealed record Line(IReadOnlyList<Fragment> Fragments, double Width, double Height, double Ascent, int GapCount, bool IsLast)
    {
        internal static Line Blank(double height) => new([], 0, height, height * 0.8, 0, false);

        internal static Line From(List<Fragment> fragments, double width, int gaps, bool last)
        {
            double height = 0;
            double ascent = 0;

            foreach (Fragment fragment in fragments)
            {
                height = Math.Max(height, fragment.Style.LineSpacing);
                ascent = Math.Max(ascent, fragment.Ascent * fragment.Style.Size / 1000);
            }

            // Centre the text block inside the line box so leading is shared above and below.
            double leading = height - ascent;
            return new Line([.. fragments], width, height, ascent + (leading / 3), gaps, last);
        }
    }
}
