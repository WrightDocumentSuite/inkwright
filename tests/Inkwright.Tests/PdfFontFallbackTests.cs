using Inkwright.Content;
using Inkwright.Fonts;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Tests;

/// <summary>The fallback a program calls for text it draws itself.</summary>
public sealed class PdfFontFallbackTests
{
    private const string Latin = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 .,:;-";
    private const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467";

    [Fact]
    public void TextTheFontHasComesBackWhole()
    {
        using var fonts = new Fonts();
        PdfTextPiece piece = Assert.Single(fonts.Fallback.Split(fonts.Body, "Total: 100-"));

        Assert.Same(fonts.Body, piece.Font);
        Assert.Equal("Total: 100-", piece.Text);
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void MarksThatShowNothingLeaveNoPieces()
    {
        using var fonts = new Fonts();

        Assert.Empty(fonts.Split("\u200B\uFEFF"));
        Assert.Equal([("Body", "ab c")], fonts.Split("a\u200Bb\u202Fc"));
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void OnlyWhatTheFontLacksIsCutOut()
    {
        using var fonts = new Fonts(font => font.Install("Segoe UI Emoji", "😀👍", flat: "\u200D", hollow: "\u200D"));

        Assert.Equal(
            [("Body", "Well done "), ("SegoeUIEmoji", "👍😀"), ("Body", " 5 of 5")],
            fonts.Split("Well done 👍😀 5 of 5"));
    }

    [Fact]
    public void AnEmojiMadeOfSeveralStaysInOneFont()
    {
        // The first font has the people and not the joiner between them, which shows nothing anyway.
        using var fonts = new Fonts(font => font
            .Install("Arial", Latin + "\U0001F468\U0001F469\U0001F467")
            .Install("DejaVu Sans", "\U0001F468\U0001F469\U0001F467", flat: "\u200D", hollow: "\u200D"));

        Assert.Equal([("Body", "a"), ("Arial", Family.Replace("\u200D", string.Empty, StringComparison.Ordinal))], fonts.Split("a" + Family));
    }

    [Theory]
    [InlineData("😀", "SegoeUIEmoji")]
    [InlineData("❤\uFE0F", "SegoeUIEmoji")]
    [InlineData("⌚", "SegoeUIEmoji")]
    [InlineData("❤", "SegoeUISymbol")]
    [InlineData("✓", "SegoeUISymbol")]
    public void EmojiComeFromTheEmojiFontAndSignsFromTheFontOfSigns(string text, string expected)
    {
        using var fonts = new Fonts(font => font
            .Install("Segoe UI Symbol", "😀❤⌚✓")
            .Install("Segoe UI Emoji", "😀❤⌚✓\uFE0F"));

        Assert.Equal(expected, Assert.Single(fonts.Split(text)).Font);
    }

    [Fact]
    public void AFontOfColouredPicturesIsPassedOver()
    {
        using var fonts = new Fonts(font => font
            .Install("Segoe UI Emoji", Latin, hollow: "😀")
            .Install("DejaVu Sans", Latin + "😀"));

        Assert.Equal([("DejaVuSans", "😀")], fonts.Split("😀"));
    }

    [Fact]
    public void TheHyphenThatDoesNotBreakIsThePlainOneOfTheSameFont()
    {
        using var fonts = new Fonts(font => font.Install("Arial", Latin + "\u2010\u2011"));

        Assert.Equal([("Body", "e-mail-ok")], fonts.Split("e\u2011mail\u2010ok"));
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void FamiliesNamedByTheCallerGoFirst()
    {
        using var fonts = new Fonts(font => font
            .Install("Arial", Latin + "Ж").Install("Carlito", Latin + "Ж").Install("Caladea", Latin));

        Assert.Equal([("Arial", "Ж")], fonts.Split("Ж"));
        Assert.Equal([("Carlito", "Ж")], fonts.Split("Ж", ["Caladea", "Carlito"]));
        Assert.Equal([("Arial", "Ж")], fonts.Split("Ж", ["A family nobody has"]));
    }

    [Fact]
    public void ALineBreakBecomesASpace()
    {
        using var fonts = new Fonts();

        Assert.Equal([("Body", "one two three")], fonts.Split("one\ntwo\r\nthree"));
    }

    [Fact]
    public void ASymbolFontIsAskedByTheLettersItsSignsAreTypedWith()
    {
        using var fonts = new Fonts(font => font
            .Install("Signs", "\uF020\uF06C\uF0A0\uF0FC", symbols: true)
            .Install("Icons", "\uF06C")
            .Install("Arial", Latin + "Ж"));
        PdfFont signs = fonts.Document.Fonts.Embed(fonts.PathOf("Signs"));

        Assert.Equal(signs.Encode("\uF06C\uF0FC"), signs.Encode("lü"));
        Assert.Equal(1200, signs.GetWidth('l') + signs.GetWidth('ü'));
        Assert.False(signs.Supports('a'));

        // The no-break space is a space here too, although the font has a sign under its code.
        Assert.False(signs.Supports('\u00A0'));
        Assert.Equal(
            [("Signs", "l ü"), ("Arial", "Ж")],
            fonts.Fallback.Split(signs, "l\u00A0üЖ").Select(piece => (piece.Font.BaseFont, piece.Text)));

        // A font that draws icons under the same codes without calling itself a symbol font has no letters.
        Assert.False(fonts.Document.Fonts.Embed(fonts.PathOf("Icons")).Supports('l'));
    }

    [Fact]
    public void WhatNoFontHasStaysWithTheFontAskedFor()
    {
        using var fonts = new Fonts();

        Assert.Equal([("Body", "a漢b")], fonts.Split("a漢b"));
        Assert.False(fonts.Body.Supports('漢'));
    }

    [Fact]
    public void TheWidthIsTheOneOfThePieces()
    {
        using var fonts = new Fonts(font => font.Install("Segoe UI Emoji", "😀"));

        // Four glyphs of 0.6 em; the selector after the emoji takes no room.
        Assert.Equal(4 * 6, fonts.Fallback.Measure(fonts.Body, "ab😀\uFE0Fc", 10), 6);
        Assert.Equal(0, fonts.Fallback.Measure(fonts.Body, string.Empty, 10));
    }

    [Fact]
    public void PiecesDrawnOneAfterAnotherReadBackAsTheText()
    {
        using var fonts = new Fonts(font => font.Install("Segoe UI Emoji", "😀"));
        const string Text = "Done 😀 on time";
        double x = 72;
        using (ContentCanvas canvas = ContentCanvas.ForPage(fonts.Document.Pages.Add()))
        {
            foreach (PdfTextPiece piece in fonts.Fallback.Split(fonts.Body, Text))
            {
                canvas.DrawText(piece.Text, x, 700, piece.Font, 12);
                x += piece.Font.Measure(piece.Text, 12);
            }

            canvas.Commit();
        }

        Assert.Equal(72 + fonts.Fallback.Measure(fonts.Body, Text, 12), x, 6);
        using PdfDocument reloaded = PdfDocument.Load(fonts.Document.ToArray());
        Assert.Equal(Text, reloaded.Pages[0].ExtractText().Trim());
        Assert.Equal("😀", string.Concat(reloaded.Pages[0].ExtractLetters()
            .Where(letter => letter.FontName.EndsWith("SegoeUIEmoji", StringComparison.Ordinal)).Select(letter => letter.Text)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFontThatWasFoundShipsAsTheCallerAsked(bool subset)
    {
        using var fonts = new Fonts(font => font.Install("Segoe UI Emoji", "😀👍"), subset);
        PdfFont emoji = Assert.Single(fonts.Fallback.Split(fonts.Body, "😀")).Font;
        fonts.Document.Pages.Add();
        emoji.Encode("😀");

        using PdfDocument reloaded = PdfDocument.Load(fonts.Document.ToArray());
        string name = reloaded.Resolve(PdfValueOf(emoji)).AsDictionary!.GetName(Cos.PdfName.Get("BaseFont"))!.Value;
        Assert.Equal(subset, name.Contains('+', StringComparison.Ordinal));

        static Cos.PdfValue PdfValueOf(PdfFont font) => font.Reference;
    }

    [Fact]
    public void ABuiltInFontTakesWhatItLacksFromAnInstalledOne()
    {
        using var fonts = new Fonts(font => font.Install("Arial", Latin + "Привет"));

        Assert.Equal(
            [("Helvetica", "Hello "), ("Arial", "Привет")],
            fonts.Fallback.Split(fonts.Document.Fonts.Helvetica, "Hello Привет").Select(piece => (piece.Font.BaseFont, piece.Text)));
    }

    [Fact]
    public void AFontOfAnotherDocumentIsRefused()
    {
        using var fonts = new Fonts();
        using var other = PdfDocument.Create();

        Assert.Throws<ArgumentException>(() => fonts.Fallback.Split(other.Fonts.Helvetica, "a"));
        Assert.Throws<ArgumentException>(() => fonts.Fallback.Measure(other.Fonts.Helvetica, "a", 10));
        Assert.Throws<ArgumentNullException>(() => new PdfFontFallback(other, new PdfFontFallbackOptions { Locate = null! }));
    }

    [Fact]
    public void TheInstalledFontsAreSearchedByDefault()
    {
        string? path = SystemFonts.Find("Segoe UI Emoji");
        Assert.SkipWhen(path is null || SystemFonts.Find("Arial") is null, "The emoji font of Windows is not installed.");

        using var document = PdfDocument.Create();
        PdfFont arial = document.Fonts.EmbedSystem("Arial")!;
        IReadOnlyList<PdfTextPiece> pieces = new PdfFontFallback(document).Split(arial, "ok 👍");

        Assert.Equal(["ok ", "👍"], pieces.Select(piece => piece.Text));
        Assert.True(pieces[1].Font.Supports(0x1F44D));
    }

    /// <summary>A document with a font of Latin letters and a fallback that sees only the fonts of the test.</summary>
    private sealed class Fonts : IDisposable
    {
        private readonly TestFont _installed = new();

        internal Fonts(Action<TestFont>? install = null, bool subset = true)
        {
            _installed.Install("Body", Latin);
            install?.Invoke(_installed);
            Body = Document.Fonts.Embed(_installed.PathOf("Body"));
            Fallback = new PdfFontFallback(Document, new PdfFontFallbackOptions
            {
                Locate = (family, bold, italic) =>
                {
                    Asked.Add(family);
                    return _installed.Find(family);
                },
                Subset = subset,
            });
        }

        internal PdfDocument Document { get; } = PdfDocument.Create();

        internal PdfFont Body { get; }

        internal PdfFontFallback Fallback { get; }

        internal List<string> Asked { get; } = [];

        internal string PathOf(string family) => _installed.PathOf(family);

        internal IEnumerable<(string Font, string Text)> Split(string text, string[]? families = null) =>
            Fallback.Split(Body, text, families).Select(piece => (piece.Font.BaseFont, piece.Text));

        public void Dispose()
        {
            Document.Dispose();
            _installed.Dispose();
        }
    }
}
