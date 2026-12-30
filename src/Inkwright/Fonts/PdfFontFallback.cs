namespace Inkwright.Fonts;

/// <summary>A piece of text that one font draws.</summary>
/// <param name="Font">The font to draw it with.</param>
/// <param name="Text">The characters to show, ready for <see cref="PdfFont.Encode"/>.</param>
public readonly record struct PdfTextPiece(PdfFont Font, string Text);

/// <summary>Where a <see cref="PdfFontFallback"/> looks for fonts.</summary>
public sealed class PdfFontFallbackOptions
{
    /// <summary>
    /// Finds a font file by family name, bold and italic, or answers <see langword="null"/>. The
    /// installed fonts by default; set it to put font files of your own before them.
    /// </summary>
    public Func<string, bool, bool, string?> Locate { get; init; } = SystemFonts.Find;

    /// <summary>Whether the fonts that are embedded ship only the glyphs the document uses.</summary>
    public bool Subset { get; init; } = true;
}

/// <summary>
/// Finds other fonts for the characters a font lacks, the way a word processor does: text set in
/// Calibri takes its emoji from an emoji font and its Chinese from a Chinese one. A font shows an
/// empty box for a character it does not have, and a built-in one a question mark.
/// </summary>
/// <remarks>
/// <para>
/// A letter keeps its accents, and an emoji made of several stays with one font. A font that keeps
/// a character only as a coloured picture is passed over, because the text of a page cannot show it;
/// so is a font whose licence forbids embedding.
/// </para>
/// <para>
/// What no font has stays with the font that was asked for. <see cref="PdfFont.Supports"/> tells
/// those characters from the rest.
/// </para>
/// </remarks>
public sealed class PdfFontFallback
{
    private readonly PdfDocument _document;
    private readonly FontFallback _fallback;

    /// <summary>Looks for fonts on behalf of a document.</summary>
    /// <param name="document">The document the fonts are embedded into.</param>
    /// <param name="options">Where to look, or <see langword="null"/> for the installed fonts.</param>
    public PdfFontFallback(PdfDocument document, PdfFontFallbackOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new PdfFontFallbackOptions();
        ArgumentNullException.ThrowIfNull(options.Locate);

        _document = document;
        _fallback = new FontFallback(document.Fonts, options.Locate, options.Subset);
    }

    /// <summary>
    /// Cuts text into pieces that one font each can draw. Text the font has all of comes back whole.
    /// A line break and a blank the font lacks become a plain space, a no-break hyphen a plain one,
    /// and a mark that shows nothing is left out, so the pieces need not add up to the text.
    /// </summary>
    /// <param name="font">The font the text is set in, which draws everything it can.</param>
    /// <param name="text">The text.</param>
    /// <param name="families">
    /// Families to search before the general ones, such as those that look like the font. Pass the
    /// same list each time: what was found is remembered for it.
    /// </param>
    /// <exception cref="ArgumentException">The font belongs to another document.</exception>
    public IReadOnlyList<PdfTextPiece> Split(PdfFont font, string text, IReadOnlyList<string>? families = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);

        if (!ReferenceEquals(font.Document, _document))
            throw new ArgumentException("The font belongs to another document.", nameof(font));

        return _fallback.Split(
            new FontSelection(font, font.Ascent, families ?? [], _fallback), text.ReplaceLineEndings(" "));
    }

    /// <summary>The width of text at a size, in points, with every character in the font that draws it.</summary>
    /// <param name="font">The font the text is set in.</param>
    /// <param name="text">The text to measure.</param>
    /// <param name="fontSize">The size in points.</param>
    /// <param name="families">Families to search first; see <see cref="Split"/>.</param>
    /// <exception cref="ArgumentException">The font belongs to another document.</exception>
    public double Measure(PdfFont font, string text, double fontSize, IReadOnlyList<string>? families = null)
    {
        double width = 0;
        foreach (PdfTextPiece piece in Split(font, text, families))
            width += piece.Font.Measure(piece.Text, fontSize);

        return width;
    }
}
