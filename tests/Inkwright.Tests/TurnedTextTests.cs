using System.Globalization;
using System.Text;
using Inkwright.Markdown;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Tests;

/// <summary>
/// The same page drawn at different angles has to read the same. Landscape pages are commonly
/// stored upright with all their text turned, and a stamp or a margin note runs its own way.
/// </summary>
public sealed class TurnedTextTests
{
    private const string Letter = """
        BT /F1 18 Tf 1 0 0 1 60 520 Tm (Annual report) Tj ET
        BT /F1 10 Tf 1 0 0 1 60 490 Tm (The first line ) Tj (of the text) Tj ET
        BT /F1 10 Tf 1 0 0 1 60 476 Tm [(The) -400 (second) -400 (line)] TJ ET
        BT /F1 10 Tf 1 0 0 1 60 440 Tm (Closing words) Tj ET
        """;

    private const string LetterText = "Annual report\nThe first line of the text\nThe second line\nClosing words\n";

    private static readonly TextExtractionOptions Columns = new() { InferReadingOrder = true };

    public static TheoryData<double> Angles => [0, 90, 180, 270, 45, 30, -60, 100];

    [Theory]
    [MemberData(nameof(Angles))]
    public void ATurnedPageReadsLikeAnUprightOne(double angle)
    {
        // The corners of a square page leave it when the page turns, so this one has a wide margin.
        using PdfDocument document = Draw(Turned(angle, Letter), "[-300 -300 900 900]");

        Assert.Equal(LetterText, document.Pages[0].ExtractText());
        Assert.Equal(LetterText, document.Pages[0].ExtractText(Columns));
    }

    [Fact]
    public void AReflectedPageReadsFromTheTop()
    {
        // Film is printed the wrong way round: the lines run to the left and still go down.
        using PdfDocument document = Draw($"-1 0 0 1 600 0 cm\n{Letter}");

        Assert.Equal(LetterText, document.Pages[0].ExtractText());
    }

    [Fact]
    public void TextThatRunsAnotherWayFollowsTheRest()
    {
        const string Stamp = "q 0.7071 0.7071 -0.7071 0.7071 150 300 cm BT /F1 40 Tf (NOT FINAL) Tj ET Q\n";
        const string Margin = "\nq 0 1 -1 0 30 300 cm BT /F1 8 Tf (Form 12) Tj 0 -10 Td (Page 1) Tj ET Q";
        using PdfDocument document = Draw(Stamp + Letter + Margin);

        const string Expected = LetterText + "NOT FINAL\nForm 12\nPage 1\n";
        Assert.Equal(Expected, document.Pages[0].ExtractText());
        Assert.Equal(Expected, document.Pages[0].ExtractText(Columns));
    }

    [Fact]
    public void TextThatOnlyLeansStaysInItsLine()
    {
        // The words of a recognised scan lean by a degree or two, each its own way.
        using PdfDocument document = Draw("""
            BT /F1 10 Tf 0.9998 0.0175 -0.0175 0.9998 60 500 Tm (First) Tj ET
            BT /F1 10 Tf 0.9994 -0.0349 0.0349 0.9994 90 500 Tm (line) Tj ET
            BT /F1 10 Tf 1 0 0 1 60 480 Tm (Second) Tj ET
            BT /F1 10 Tf 0.9986 0.0523 -0.0523 0.9986 100 480 Tm (line) Tj ET
            """);

        Assert.Equal("First line\nSecond line\n", document.Pages[0].ExtractText());
        Assert.Equal("First line\nSecond line\n", document.Pages[0].ExtractText(Columns));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void ColumnsAreFoundOnATurnedPage(double angle)
    {
        var content = new StringBuilder();
        for (int row = 0; row < 8; row++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 60 {520 - (row * 14)} Td (Left column line {row}) Tj ET\n");
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 330 {520 - (row * 14)} Td (Right column line {row}) Tj ET\n");
        }

        string left = string.Concat(Enumerable.Range(0, 8).Select(row => $"Left column line {row}\n"));
        using PdfDocument document = Draw(Turned(angle, content.ToString()));
        PdfPage page = document.Pages[0];

        Assert.Equal(left + left.Replace("Left", "Right", StringComparison.Ordinal), page.ExtractText(Columns));

        // The letters come back in that order and stand where they were painted.
        IReadOnlyList<PdfLetter> painted = page.ExtractLetters();
        IReadOnlyList<PdfLetter> ordered = page.ExtractLetters(Columns);
        Assert.StartsWith("Left column line 0Left", string.Concat(ordered.Select(letter => letter.Text)), StringComparison.Ordinal);
        Assert.Equal(painted.Count, ordered.Count);
        Assert.Empty(painted.Except(ordered));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    public void AMarkdownExportReadsATurnedPage(double angle)
    {
        var options = new MarkdownExportOptions { StructureMode = MarkdownStructureMode.InferLayout };
        using PdfDocument upright = Draw(Letter);
        using PdfDocument turned = Draw(Turned(angle, Letter));

        string markdown = turned.ToMarkdown(options).Text;
        Assert.Equal(upright.ToMarkdown(options).Text, markdown);
        Assert.StartsWith("# Annual report", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCellsOfATableOnATurnedPageHoldTheirOwnText()
    {
        // Rows as low as their text, where a box turned the wrong way ends up in the next cell.
        const string Table = """
            0.5 w 60 500 200 11 re S 60 489 200 11 re S 60 478 200 11 re S 160 478 m 160 511 l S
            BT /F1 9 Tf 62 503 Td (Paper) Tj 100 0 Td (12) Tj ET
            BT /F1 9 Tf 62 492 Td (Ink) Tj 100 0 Td (7) Tj ET
            BT /F1 9 Tf 62 481 Td (Pens) Tj 100 0 Td (30) Tj ET
            """;
        string[] expected = ["Paper", "12", "Ink", "7", "Pens", "30"];

        foreach (int quarter in new[] { 0, 90, 180, 270 })
        {
            using PdfDocument document = Draw(Turned(quarter, Table));
            document.Pages[0].Rotation = quarter;
            Assert.Equal(expected, Assert.Single(document.Pages[0].ExtractTables()).Cells.Select(cell => cell.Text));
        }
    }

    [Theory]
    [InlineData("1 0 0 1", 100, 200, 108.896, 216, 108.896, 200)]
    [InlineData("0 1 -1 0", 84, 200, 100, 208.896, 100, 208.896)]
    [InlineData("-1 0 0 -1", 91.104, 184, 100, 200, 91.104, 200)]
    [InlineData("0 -1 1 0", 100, 191.104, 116, 200, 100, 191.104)]
    [InlineData("-1 0 0 1", 91.104, 200, 100, 216, 91.104, 200)]
    public void TheBoxOfALetterTurnsWithIt(
        string turn, double left, double bottom, double right, double top, double endX, double endY)
    {
        using PdfDocument document = Draw($"BT /F1 16 Tf {turn} 100 200 Tm (n) Tj ET");
        PdfLetter letter = Assert.Single(document.Pages[0].ExtractLetters());

        Assert.Equal(left, letter.Bounds.Left, 0.001);
        Assert.Equal(bottom, letter.Bounds.Bottom, 0.001);
        Assert.Equal(right, letter.Bounds.Right, 0.001);
        Assert.Equal(top, letter.Bounds.Top, 0.001);
        Assert.Equal(endX, letter.End.X, 0.001);
        Assert.Equal(endY, letter.End.Y, 0.001);
    }

    /// <summary>Turns a drawing around the middle of the page.</summary>
    private static string Turned(double angle, string content)
    {
        PdfMatrix matrix = PdfMatrix.Translation(-300, -300) * PdfMatrix.Rotation(angle) * PdfMatrix.Translation(300, 300);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{matrix.A:0.######} {matrix.B:0.######} {matrix.C:0.######} {matrix.D:0.######} {matrix.E:0.####} {matrix.F:0.####} cm\n{content}");
    }

    private static PdfDocument Draw(string content, string page = "[0 0 600 600]")
    {
        string body = content.ReplaceLineEndings("\n");
        return PdfDocument.Load(MinimalPdf.Build(MinimalPdf.Source
            .Replace("[0 0 612 792]", page, StringComparison.Ordinal)
            .Replace("/Length 44", $"/Length {body.Length}", StringComparison.Ordinal)
            .Replace("BT /F1 24 Tf 72 700 Td (Hello, world) Tj ET", body, StringComparison.Ordinal)));
    }
}
