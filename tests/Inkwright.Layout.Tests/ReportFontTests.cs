using Inkwright.Fonts;
using Inkwright.Layout.Elements;
using Inkwright.Tests;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Layout.Tests;

public sealed class ReportFontTests
{
    private const string Latin = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 .,:;/-—№";
    private const string Russian = "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя₽";

    [Theory]
    [InlineData("Helvetica", "Arial")]
    [InlineData("Arial", "Arial")]
    [InlineData("Times New Roman", "TimesNewRoman")]
    [InlineData("Courier New", "CourierNew")]
    [InlineData("A family nobody has", "Arial")]
    public void RussianTextIsReadableInTheDefaultFonts(string family, string expected)
    {
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian)
            .Install("Times New Roman", Latin + Russian)
            .Install("Courier New", Latin + Russian);

        TextStyle style = TextStyle.Default.FontFamily(family);
        using PdfDocument document = Render(fonts, page =>
        {
            page.Header().Text("Счёт № 17", style.Bold());
            page.Content().Text("Итого к оплате: 1250 ₽, invoice 17", style);
            page.Footer().Text(text => { text.Style(style); text.PageNumbers("Страница {0} из {1}"); });
        });

        string shown = document.Pages[0].ExtractText();
        Assert.Contains("Счёт № 17", shown, StringComparison.Ordinal);
        Assert.Contains("Итого к оплате: 1250 ₽, invoice 17", shown, StringComparison.Ordinal);
        Assert.Contains("Страница 1 из 1", shown, StringComparison.Ordinal);
        Assert.Equal([expected], FontsOf(document));
    }

    [Fact]
    public void InstalledFontsServeTheSamePurpose()
    {
        Assert.SkipWhen(
            new[] { "Arial", "Liberation Sans", "Arimo", "DejaVu Sans", "Noto Sans" }
                .All(family => SystemFonts.Find(family) is not { } path || TrueTypeFont.Load(path).GetGlyph('Я') == 0),
            "None of the fonts that stand in for Helvetica is installed.");

        byte[] file = Report.Create()
            .Page(page => page.Content().Text("Съешь же ещё этих мягких французских булок, да выпей чаю"))
            .ToArray();

        using PdfDocument document = PdfDocument.Load(file);
        Assert.Contains("Съешь же ещё этих мягких французских булок", document.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAreJoinedBeforeTheyAreSaved()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        using PdfDocument invoice = Draw("Счёт № 17");
        using PdfDocument act = Draw("Акт № 18");

        using PdfDocument joined = PdfDocument.Merge(invoice, act);
        using PdfDocument result = PdfDocument.Load(joined.ToArray());

        Assert.Equal("Счёт № 17", result.Pages[0].ExtractText().Trim());
        Assert.Equal("Акт № 18", result.Pages[1].ExtractText().Trim());

        PdfDocument Draw(string text)
        {
            var document = PdfDocument.Create();
            fonts.AttachTo(document);
            Report.Create().Page(page => page.Content().Text(text)).Render(document);
            return document;
        }
    }

    [Fact]
    public void AnArchivalCheckSeesTheFontsOfAnUnsavedDocument()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        using var document = PdfDocument.Create();
        fonts.AttachTo(document);
        Report.Create().Page(page => page.Content().Text("Счёт № 17")).Render(document);

        IReadOnlyList<PdfAProblem> problems = PdfAProfile.Validate(document, PdfAConformance.A2B);

        using PdfDocument saved = PdfDocument.Load(document.ToArray());
        IReadOnlyList<PdfAProblem> expected = PdfAProfile.Validate(saved, PdfAConformance.A2B);
        Assert.Equal(About(expected), About(problems));

        static IEnumerable<string> About(IEnumerable<PdfAProblem> problems) =>
            problems.Select(problem => problem.ToString())
                .Where(text => text.Contains("font", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LatinTextStillEmbedsNothing()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        using PdfDocument document = Render(fonts, page =>
            page.Content().Text("Naïve café — “quoted” €99 | 1\u00A0234", TextStyle.Default.Bold()));

        Assert.Equal(["Helvetica-Bold"], FontsOf(document));
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void OnlyTheSignTheBuiltInFontLacksIsSetInAnotherOne()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        using PdfDocument document = Render(fonts, page => page.Content().Text("Total: 1250\u00A0₽ net"));

        Assert.Equal("Total: 1250 ₽ net", document.Pages[0].ExtractText().Trim());
        IReadOnlyList<PdfLetter> letters = document.Pages[0].ExtractLetters();
        Assert.Equal("₽", string.Concat(letters.Where(letter => letter.FontName.EndsWith("Arial", StringComparison.Ordinal)).Select(letter => letter.Text)));
        Assert.Single(letters.Select(letter => Math.Round(letter.Origin.Y, 2)).Distinct());
    }

    [Fact]
    public void WithoutASuitableFontTheReportIsStillWritten()
    {
        using var fonts = new TestFont();
        using PdfDocument document = Render(fonts, page => page.Content().Text("Привет, world"));

        Assert.Equal("??????, world", document.Pages[0].ExtractText().Trim());
        Assert.Equal(["Helvetica"], FontsOf(document));
    }

    [Fact]
    public void AFontGivenReadyMadeIsUsedAsItIs()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        using var document = PdfDocument.Create();
        fonts.AttachTo(document);

        Report.Create()
            .Page(page => page.Content().Text("Привет", TextStyle.Default.Font(document.Fonts.Helvetica)))
            .Render(document);

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        Assert.Equal("??????", reloaded.Pages[0].ExtractText().Trim());
        Assert.Empty(fonts.Asked);
    }

    [Fact]
    public void ARunThatChangedItsFontKeepsTheBaselineOfItsNeighbours()
    {
        // The installed font claims far more room above the baseline than Helvetica does.
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian, ascender: 1400);
        using PdfDocument document = Render(fonts, page => page.Content().Table(table =>
        {
            table.Columns(ColumnWidth.Fraction(1), ColumnWidth.Fraction(1));
            table.Row().Text("Bolt").Text("Болт");
        }));

        IReadOnlyList<PdfLetter> letters = document.Pages[0].ExtractLetters();
        Assert.Equal(2, letters.Select(letter => letter.FontName).Distinct().Count());
        Assert.Single(letters.Select(letter => Math.Round(letter.Origin.Y, 2)).Distinct());
    }

    [Fact]
    public void AWordSetInTwoFontsMovesToTheNextLineWhole()
    {
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian)
            .Install("SimSun", "你好");

        // Every glyph is 6.6 points wide: the line has room for "слово да", but not for one letter more.
        using PdfDocument document = Render(fonts, page =>
            page.Content().Width(56).Text("слово да\u4F60\u597D"));

        IReadOnlyList<PdfLetter> letters = document.Pages[0].ExtractLetters();
        double first = Baseline(letters, "с");
        Assert.True(Baseline(letters, "д") < first, "The word should start on the second line.");
        Assert.Equal(Baseline(letters, "д"), Baseline(letters, "你"), 3);
        Assert.Equal(["Arial", "SimSun"], FontsOf(document).Order());
    }

    [Theory]
    [InlineData("😀")]
    [InlineData("е\u0301")]
    public void AWordTooLongForTheLineIsCutBetweenLettersOnly(string letter)
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian + letter);
        string word = string.Concat(Enumerable.Repeat(letter, 100));
        using PdfDocument document = Render(fonts, page => page.Content().Width(100).Text(word));

        string[] lines = document.Pages[0].ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length > 5, $"Expected several lines, got {lines.Length}.");
        Assert.All(lines, line => Assert.Equal(0, line.Trim().Length % letter.Length));
        Assert.Equal(word, string.Concat(lines.Select(line => line.Trim())));
    }

    [Fact]
    public void LetterSpacingCountsAnEmojiOnce()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian + "😀");
        using PdfDocument document = Render(fonts, page => page.Content().AlignRight().Text(text =>
        {
            text.Span("😀😀😀", TextStyle.Default.LetterSpacing(5));
            text.Span("end");
        }));

        // Three glyphs of 6.6 points with 5 points after each, then the next run.
        IReadOnlyList<PdfLetter> letters = document.Pages[0].ExtractLetters();
        double start = letters.First(letter => letter.Text == "😀").Origin.X;
        double next = letters.First(letter => letter.Text == "e").Origin.X;
        Assert.Equal(3 * (6.6 + 5), next - start, 2);
    }

    [Fact]
    public void BlanksAndInvisibleMarksDoNotPrintAsQuestionMarksOrBoxes()
    {
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian);
        using PdfDocument document = Render(fonts, page => page.Content().Column(column =>
        {
            column.Item().Text("1\u202F234,50");
            column.Item().Text("Имя:\tИван\u200B");
        }));

        Assert.Equal(
            ["1 234,50", "Имя: Иван"],
            document.Pages[0].ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()));
    }

    [Fact]
    public void ARussianReportInTheDefaultFontPassesAsPdfA()
    {
        string? path = SystemFonts.Find("Arial") ?? SystemFonts.Find("DejaVu Sans");
        Assert.SkipWhen(path is null || TrueTypeFont.Load(path).GetGlyph('Я') == 0, "PDF/A needs an embeddable font.");

        using var document = PdfDocument.Create();
        document.Info.Title = "Отчёт";
        Report.Create().Page(page => page.Content().Text("Отчёт за декабрь")).Render(document);

        PdfAProfile.Apply(document, PdfAConformance.A2B);
        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        Assert.Contains("Отчёт за декабрь", reloaded.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void EmojiInAReportComeFromTheEmojiFont()
    {
        using TestFont fonts = new TestFont()
            .Install("Arial", Latin + Russian).Install("Segoe UI Emoji", "😀👍❤\uFE0F");
        using PdfDocument document = Render(fonts, page => page.Content().Text("Готово 👍❤\uFE0F ok", TextStyle.Default.FontFamily("Arial")));

        Assert.Equal("Готово 👍❤ ok", document.Pages[0].ExtractText().Trim());
        Assert.Equal(["Arial", "SegoeUIEmoji"], FontsOf(document));

        // Three glyphs of 6.6 points: the mark that asks for a coloured heart takes no room.
        IReadOnlyList<PdfLetter> letters = document.Pages[0].ExtractLetters();
        Assert.Equal(3 * 6.6, letters.First(letter => letter.Text == "k").Origin.X - letters.First(letter => letter.Text == "❤").Origin.X, 2);
    }

    [Theory]
    [InlineData("", "?")]
    [InlineData("\uFFFD", "\uFFFD")]
    public void AStringCutInTheMiddleOfAnEmojiDoesNotStopTheReport(string signs, string shown)
    {
        string cut = "Well done 😀"[..11];
        using TestFont fonts = new TestFont().Install("Arial", Latin + Russian + signs);
        using PdfDocument document = Render(fonts, page =>
        {
            page.Header().Text(cut);
            page.Content().Column(column =>
            {
                column.Item().Bookmark(cut).Text(cut + " again");
                column.Item().Width(20).Text(cut);
                column.Item().Text("Готово " + cut, TextStyle.Default.LetterSpacing(1).Justify());
            });
        });

        Assert.Contains($"Well done {shown} again", document.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal("Well done \uFFFD", document.Outline!.Items[0].Title);
    }

    [Theory]
    [InlineData(PdfAConformance.A1B)]
    [InlineData(PdfAConformance.A2B)]
    public void ATitleWithTheLineBreakOfWordPassesAsPdfA(PdfAConformance conformance)
    {
        string? path = SystemFonts.Find("Arial") ?? SystemFonts.Find("DejaVu Sans");
        Assert.SkipWhen(path is null, "PDF/A needs an embeddable font.");

        using var document = PdfDocument.Create();
        document.Info.Title = "Report\u000Bfor December";
        Report.Create()
            .Page(page => page.Content().Text("Report", TextStyle.Default.Font(document.Fonts.Embed(path))))
            .Render(document);

        PdfAProfile.Apply(document, conformance);
        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        Assert.Equal("Report for December", reloaded.Info.Title);
        Assert.Empty(PdfAProfile.Validate(reloaded, conformance));
    }

    private static PdfDocument Render(TestFont fonts, Action<PageDescriptor> describe)
    {
        using var document = PdfDocument.Create();
        fonts.AttachTo(document);
        Report.Create().Page(describe).Render(document);
        return PdfDocument.Load(document.ToArray());
    }

    private static double Baseline(IReadOnlyList<PdfLetter> letters, string text) =>
        letters.First(letter => letter.Text == text).Origin.Y;

    private static IEnumerable<string> FontsOf(PdfDocument document) =>
        document.Pages[0].ExtractLetters()
            .Select(letter => letter.FontName[(letter.FontName.IndexOf('+', StringComparison.Ordinal) + 1)..])
            .Distinct();
}
