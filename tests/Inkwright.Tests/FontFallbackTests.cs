using System.Text;
using Inkwright.Annotations;
using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Fonts;
using Inkwright.Redaction;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Tests;

public sealed class FontFallbackTests
{
    private const string Latin = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 .,:;-—№";
    private const string Russian = "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя₽";

    [Theory]
    [InlineData("Plain text, 100% ASCII | {~}")]
    [InlineData("naïve café — “quoted” €99 … • ™")]
    [InlineData("það, 5 µm, 1\u00A0234 ½ ÿ")]
    [InlineData("two\r\nlines")]
    public void TextTheBuiltInFontHasIsNeverLookedForElsewhere(string text)
    {
        using var document = PdfDocument.Create();
        using var fonts = new TestFont();

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, text);

        Assert.Same(document.Fonts.Helvetica, selection.Font);
        Assert.Null(selection.Fallback);
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void AWholeRunMovesToTheInstalledFontOfTheSameDesign()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, "Итого: 100 ₽, total");

        Assert.Equal("Arial", selection.Font.BaseFont);
        Assert.Null(selection.Fallback);
        Assert.Equal(Standard14Font.Helvetica.Ascender, selection.Ascent);

        // The built-in font was not needed, so it must not be in the file: PDF/A rejects it even unused.
        document.Pages.Add();
        Assert.DoesNotContain("Helvetica", Encoding.Latin1.GetString(document.ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Helvetica-BoldOblique", "Arial bold italic")]
    [InlineData("Times-Italic", "Times New Roman italic")]
    [InlineData("Times-Roman", "Times New Roman")]
    [InlineData("Courier-Bold", "Courier New bold")]
    public void TheStandInKeepsTheDesignAndTheStyle(string builtIn, string expected)
    {
        using var document = PdfDocument.Create();
        using var fonts = new TestFont();

        fonts.AttachTo(document).Select(Standard14Font.Find(builtIn)!, "Привет");

        Assert.Equal(expected, fonts.Asked[0]);
    }

    [Theory]
    [InlineData("Helvetica", "SimSun")]
    [InlineData("Helvetica-Bold", "MicrosoftYaHei")]
    public void BoldTextLooksForABoldFaceBeforeSimSunWhichHasNone(string builtIn, string expected)
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("SimSun", "你").Install("Microsoft YaHei", "你");
        FontFallback fallback = fonts.AttachTo(document);

        List<PdfTextPiece> pieces = fallback.Split(fallback.Select(Standard14Font.Find(builtIn)!, "A 你"), "你");

        Assert.Equal([expected], pieces.Select(piece => piece.Font.BaseFont));
    }

    [Fact]
    public void TheFontWithMoreOfTheLettersWins()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian.Replace("ё", string.Empty, StringComparison.Ordinal))
            .Install("DejaVu Sans", Latin + Russian);

        FontFallback fallback = fonts.AttachTo(document);

        Assert.Equal("Arial", fallback.Select(Standard14Font.Helvetica, "Привет").Font.BaseFont);
        Assert.Equal("DejaVuSans", fallback.Select(Standard14Font.Helvetica, "Привет ещё").Font.BaseFont);
    }

    [Theory]
    [InlineData("Helvetica", "Итого 5₽", "LiberationSans", "DejaVuSans")]
    [InlineData("Times-Roman", "Итого 5₽", "LiberationSerif", "DejaVuSerif")]
    [InlineData("Times-Roman", "Total 5₽", "Times-Roman", "DejaVuSerif")]
    public void AMissingSignMovesAloneToAFontOfTheSameDesign(string builtIn, string text, string main, string sign)
    {
        // The Liberation fonts of Linux have Cyrillic but not the sign of the rouble.
        string letters = Latin + Russian.Replace("₽", string.Empty, StringComparison.Ordinal);
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont()
            .Install("Liberation Sans", letters).Install("Liberation Serif", letters)
            .Install("DejaVu Sans", Latin + Russian).Install("DejaVu Serif", Latin + Russian);

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Find(builtIn)!, text);

        Assert.Equal(main, selection.Font.BaseFont);
        Assert.Equal(
            [(main, "5"), (sign, "₽")],
            selection.Fallback!.Split(selection, "5₽").Select(piece => (piece.Font.BaseFont, piece.Text)));

        // A label is one font for all of it, so there the sign counts as much as a letter.
        Assert.Equal(sign, document.Fonts.Fallback.ForLabel(Standard14Font.Find(builtIn)!, text).BaseFont);
    }

    [Fact]
    public void OnlyTheLettersTheRunFontLacksAreCutOut()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian)
            .Install("SimSun", Latin + Russian + "你好");

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, "Привет你好2 да");

        Assert.Equal("Arial", selection.Font.BaseFont);
        List<PdfTextPiece> pieces = selection.Fallback!.Split(selection, "Привет你好2");
        Assert.Equal(["Привет", "你好", "2"], pieces.Select(piece => piece.Text));
        Assert.Equal(["Arial", "SimSun", "Arial"], pieces.Select(piece => piece.Font.BaseFont));
    }

    [Fact]
    public void ALetterStaysWithItsMarksAndASurrogatePairStaysWhole()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian)
            .Install("DejaVu Sans", Latin + Russian + "\u0301😀");

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, "за\u0301мок😀 Привет");

        // DejaVu Sans has all of it, so nothing is left to cut.
        Assert.Equal("DejaVuSans", selection.Font.BaseFont);
        Assert.Null(selection.Fallback);

        FontSelection arial = document.Fonts.Fallback.Select(Standard14Font.Helvetica, "Привет");
        List<PdfTextPiece> pieces = document.Fonts.Fallback.Split(arial, "за\u0301мок😀");
        Assert.Equal(["з", "а\u0301", "мок", "😀"], pieces.Select(piece => piece.Text));
        Assert.Equal(["Arial", "DejaVuSans", "Arial", "DejaVuSans"], pieces.Select(piece => piece.Font.BaseFont));
    }

    [Fact]
    public void BlanksAndInvisibleMarksNeitherChangeTheFontNorPrintAsSomethingElse()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        const string Text = "1\u202F234,50\tend\u200B\uFEFF";

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, Text);

        Assert.Same(document.Fonts.Helvetica, selection.Font);
        Assert.Empty(fonts.Asked);
        Assert.Equal("1 234,50 end", FontFallback.Drawable(selection.Font, Text));

        PdfFont arial = document.Fonts.Fallback.Select(Standard14Font.Helvetica, "Привет").Font;
        Assert.Equal("Имя: Иван", FontFallback.Drawable(arial, "Имя:\tИван\u200B"));
    }

    [Fact]
    public void FontsThatForbidEmbeddingOrCannotBeReadArePassedOver()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian, restricted: true)
            .InstallFile("Liberation Sans", "this is not a font at all"u8.ToArray())
            .Install("DejaVu Sans", Latin + Russian);

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, "Привет");

        Assert.Equal("DejaVuSans", selection.Font.BaseFont);
        Assert.Equal(["Arial", "Liberation Sans", "Arimo", "DejaVu Sans"], fonts.Asked);
    }

    [Fact]
    public void WithoutASuitableFontTheTextStaysInTheBuiltInOne()
    {
        using var document = PdfDocument.Create();
        using var fonts = new TestFont();

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Helvetica, "Привет");
        (PdfFont font, string text) = Assert.Single(selection.Fallback!.Split(selection, "Привет"));

        Assert.Same(document.Fonts.Helvetica, font);
        Assert.Equal("Привет", text);
        Assert.Equal("??????"u8.ToArray(), font.Encode(text));
    }

    [Fact]
    public void EveryFamilyIsLookedForOnlyOnce()
    {
        using var document = PdfDocument.Create();
        using var fonts = new TestFont();
        FontFallback fallback = fonts.AttachTo(document);

        for (int i = 0; i < 20; i++)
        {
            FontSelection selection = fallback.Select(Standard14Font.Helvetica, "Привет");
            selection.Fallback!.Split(selection, "Привет");
        }

        Assert.Equal(fonts.Asked.Distinct(), fonts.Asked);
    }

    [Fact]
    public void CodesWithoutACommonMeaningAreNotTakenFromAnotherFont()
    {
        const string Private = "a\uE000\uDBFF\uDFFDb\uFFFF";
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian + Private);
        FontFallback fallback = fonts.AttachTo(document);

        Assert.Same(document.Fonts.Helvetica, fallback.ForLabel(Standard14Font.Helvetica, Private));

        FontSelection selection = fallback.Select(Standard14Font.Helvetica, Private);
        Assert.Same(document.Fonts.Helvetica, selection.Font);
        Assert.Same(document.Fonts.Helvetica, Assert.Single(fallback.Split(selection, Private)).Font);
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void SymbolFontsKeepTheirCodes()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);

        FontSelection selection = fonts.AttachTo(document).Select(Standard14Font.Symbol, "Привет\t");

        Assert.Equal("Symbol", selection.Font.BaseFont);
        Assert.Null(selection.Fallback);
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void AFontAskedForByNameIsTheSameOneTheFallbackEmbedded()
    {
        string? path = SystemFonts.Find("Arial") ?? SystemFonts.Find("Liberation Sans") ?? SystemFonts.Find("DejaVu Sans");
        Assert.SkipWhen(path is null || TrueTypeFont.Load(path).GetGlyph('Я') == 0, "No installed font has Cyrillic.");

        using var document = PdfDocument.Create();
        PdfFont found = document.Fonts.Fallback.Select(Standard14Font.Helvetica, "Привет").Font;

        Assert.IsType<EmbeddedTrueTypeFont>(found);
        Assert.Same(document.Fonts.Embed(path), found);
    }

    [Fact]
    public void NotesStampsAndRedactionLabelsShowNationalText()
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        fonts.AttachTo(document);
        PdfPage page = document.Pages.Add(PageSize.Letter);
        using (ContentCanvas canvas = ContentCanvas.ForPage(page))
        {
            canvas.DrawText("Account: 4412-SECRET-7721", 72, 700, document.Fonts.Helvetica, 24);
            canvas.Commit();
        }

        PdfFreeTextAnnotation note = page.Annotations.AddFreeText(
            new PdfRectangle(72, 500, 320, 580), "Проверить сумму\tс НДС", "Editor");
        PdfStampAnnotation stamp = page.Annotations.AddStamp(new PdfRectangle(72, 400, 240, 460), "Утверждено");
        PdfStampAnnotation plain = page.Annotations.AddStamp(new PdfRectangle(272, 400, 440, 460), "Approved");
        page.RedactText("SECRET", new PdfRedactionOptions { FillColor = PdfColor.Black, OverlayText = "ИЗЪЯТО" });

        Assert.Equal(("Arial", "Проверить сумму с НДС"), Shown(document, note));
        Assert.Equal(("Arial", "УТВЕРЖДЕНО"), Shown(document, stamp));
        Assert.Equal(("Helvetica-Bold", "APPROVED"), Shown(document, plain));

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        string text = reloaded.Pages[0].ExtractText();
        Assert.Contains("ИЗЪЯТО", text, StringComparison.Ordinal);
        Assert.DoesNotContain('?', text);
    }

    /// <summary>What an annotation's appearance says when it is drawn as a page of its own.</summary>
    private static (string Font, string Text) Shown(PdfDocument document, PdfAnnotation annotation)
    {
        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        PdfPage page = reloaded.Pages[0];
        PdfDictionary dictionary = page.Annotations.First(other => other.Rectangle == annotation.Rectangle).Dictionary;
        PdfStream appearance = dictionary.GetDictionary(PdfName.Get("AP"))!.GetStream(PdfName.Get("N"))!;

        page.SetContent(appearance.Decode().ToArray());
        page.Dictionary.Set(PdfName.Get("Resources"), appearance.Dictionary.Get(PdfName.Get("Resources")));

        IReadOnlyList<PdfLetter> letters = page.ExtractLetters();
        string font = Assert.Single(letters.Select(letter => letter.FontName).Distinct());
        return (font[(font.IndexOf('+', StringComparison.Ordinal) + 1)..], page.ExtractText().Trim());
    }
}
