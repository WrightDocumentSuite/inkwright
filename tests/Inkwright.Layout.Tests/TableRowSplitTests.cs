using System.Globalization;
using System.Text.RegularExpressions;
using Inkwright.Layout.Elements;
using Inkwright.Tagging;
using Xunit;

namespace Inkwright.Layout.Tests;

/// <summary>
/// What happens to a table row at the bottom of a page: it moves on whole when a page can hold it,
/// it is divided when none can, and no line of it is lost either way.
/// </summary>
public partial class TableRowSplitTests
{
    [Fact]
    public void ARowThatDoesNotFitMovesToTheNextPageWhole()
    {
        byte[] bytes = Render(content => content.Column(column =>
        {
            column.Item().Spacer(350);
            column.Item().Table(table =>
            {
                Columns(table);
                table.Header().Text("Name").Text("Notes");
                table.Row().Text("first").Text("short");
                table.Row().Text("second").Text(Lines(30));
                table.Row().Text("third").Text("short");
            });
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.Equal(2, pages.Length);
        Assert.Contains("first", pages[0], StringComparison.Ordinal);
        Assert.DoesNotContain("second", pages[0], StringComparison.Ordinal);
        Assert.Empty(LinesIn(pages[0]));
        Assert.Contains("second", pages[1], StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(1, 30), LinesIn(pages[1]));
        Assert.Contains("third", pages[1], StringComparison.Ordinal);
        Assert.All(pages, page => Assert.Contains("Notes", page, StringComparison.Ordinal));
    }

    [Fact]
    public void ARowMovesWholeOutOfAnAlignedColumnNarrowerThanItsTable()
    {
        byte[] bytes = Render(content => content.AlignCenter().Column(column =>
        {
            column.Item().Text(string.Join('\n', Enumerable.Repeat("filler", 40)));
            column.Item().Table(table =>
            {
                Columns(table);
                table.Row().Text("first").Text(Lines(30));
            });
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.Equal(2, pages.Length);
        Assert.DoesNotContain("first", pages[0], StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(1, 30), LinesIn(pages[1]));
    }

    [Fact]
    public void ARowTallerThanAPageIsDividedWithoutLosingALine()
    {
        int drawings = 0;

        byte[] bytes = Render(content => content.Column(column =>
        {
            column.Item().Text("Heading");
            column.Item().Table(table =>
            {
                Columns(table);
                table.Header().Text("Name").Text("Notes");

                TableRowDescriptor row = table.Row();
                row.Cell().Column(cell =>
                {
                    cell.Item().Text("finished");
                    cell.Item().Canvas(12, (_, _) => drawings++);
                });
                row.Cell().Text(Lines(120));

                table.Row().Text("after").Text("short");
            });
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.True(pages.Length >= 3);
        Assert.Contains("Heading", pages[0], StringComparison.Ordinal);
        Assert.NotEmpty(LinesIn(pages[0]));
        Assert.Equal(Enumerable.Range(1, 120), pages.SelectMany(LinesIn));
        Assert.All(pages, page => Assert.Contains("Notes", page, StringComparison.Ordinal));
        Assert.All(pages, (page, index) => Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"page {index + 1} of {pages.Length}"), page, StringComparison.Ordinal));

        // A cell that has shown everything stays empty while its neighbour carries on.
        Assert.Single(pages, page => page.Contains("finished", StringComparison.Ordinal));
        Assert.Equal(1, drawings);
        Assert.Contains("after", pages[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("column")]
    [InlineData("background")]
    [InlineData("border")]
    [InlineData("align")]
    [InlineData("padding")]
    [InlineData("height")]
    [InlineData("row")]
    [InlineData("table")]
    public void ADividedRowGetsThroughEveryContainer(string kind)
    {
        // The box is smaller than the page, so a row that a page could hold still has to be divided.
        byte[] bytes = Render(content => content.Column(column =>
        {
            column.Item().Text("Heading");
            Container slot = kind switch
            {
                "background" => column.Item().Background(PdfColor.Gray(0.9f)),
                "border" => column.Item().Border(1),
                "align" => column.Item().AlignCenter(),
                "padding" => column.Item().Padding(90),
                "height" => column.Item().Height(300),
                _ => column.Item(),
            };

            switch (kind)
            {
                case "row":
                    slot.Row(row =>
                    {
                        row.RelativeItem().Column(left => left.Item().Text("left"));
                        row.RelativeItem().Column(right => right.Item().Table(Fill));
                    });
                    break;

                case "table":
                    slot.Table(outer =>
                    {
                        outer.Columns(ColumnWidth.Fraction(1));
                        outer.Row().Cell().Table(Fill);
                    });
                    break;

                default:
                    slot.Column(inner => inner.Item().Table(Fill));
                    break;
            }
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.InRange(pages.Length, 2, 12);
        Assert.Equal(Enumerable.Range(1, 48).Concat(Enumerable.Range(1, 90)), pages.SelectMany(LinesIn));

        static void Fill(TableDescriptor table)
        {
            Columns(table);
            table.Row().Text("one").Text(Lines(48));
            table.Row().Text("two").Text(Lines(90));
        }
    }

    [Fact]
    public void AHeaderThatDoesNotFitWholeMovesWithItsTable()
    {
        byte[] bytes = Render(content => content.Column(column =>
        {
            column.Item().Spacer(690);
            column.Item().Table(table =>
            {
                Columns(table);
                table.Header().Text("Name").Text(Lines(6));
                table.Row().Text("only").Text("short");
            });
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.Equal(2, pages.Length);
        Assert.Empty(LinesIn(pages[0]));
        Assert.Equal(Enumerable.Range(1, 6), LinesIn(pages[1]));
    }

    [Fact]
    public void ACellWithAHeightOfItsOwnStillCutsItsText()
    {
        byte[] bytes = Render(content => content.Table(table =>
        {
            Columns(table);
            for (int i = 0; i < 5; i++)
            {
                TableRowDescriptor row = table.Row().Text("name");
                row.Cell().Padding(1).Height(30).Text(Lines(9));
            }
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        Assert.Single(document.Pages);
        Assert.Equal(Enumerable.Repeat(new[] { 1, 2 }, 5).SelectMany(lines => lines), LinesIn(document.Pages[0].ExtractText()));
    }

    [Fact]
    public void APageBreakInsideACellContinuesTheRowOnTheNextPage()
    {
        byte[] bytes = Render(content => content.Table(table =>
        {
            Columns(table);
            TableRowDescriptor row = table.Row().Text("name");
            row.Cell().Column(cell =>
            {
                cell.Item().Text("before");
                cell.Item().PageBreak();
                cell.Item().Text("behind");
            });
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.Equal(2, pages.Length);
        Assert.Contains("before", pages[0], StringComparison.Ordinal);
        Assert.Contains("behind", pages[1], StringComparison.Ordinal);
    }

    [Fact]
    public void EveryPartOfADividedRowKeepsItsCellsInTheStructureTree()
    {
        byte[] bytes = Report.Create()
            .Page(page =>
            {
                page.Tagged();
                page.Content().Table(table =>
                {
                    Columns(table);
                    table.Row().Text("name").Text(Lines(120));
                });
            })
            .ToArray();

        using PdfDocument document = PdfDocument.Load(bytes);
        List<PdfStructureNode> rows = [.. document.Structure.SelectMany(Descendants).Where(node => node.Tag == "TR")];

        Assert.True(document.Pages.Count > 1);
        Assert.Equal(document.Pages.Count, rows.Count);
        Assert.All(rows, row => Assert.Equal(2, row.Children.Count(child => child.Tag == "TD")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAlignedTextThatIsOverStaysOverBesideALongerOne(bool insideATable)
    {
        byte[] bytes = Render(content => content.Column(column =>
        {
            Container slot = column.Item();
            if (insideATable)
            {
                TableRowDescriptor? row = null;
                slot.Table(table =>
                {
                    table.Columns(ColumnWidth.Fraction(1));
                    row = table.Row();
                });
                slot = row!.Cell();
            }

            slot.Row(row =>
            {
                row.RelativeItem().AlignCenter().Text("a title that is over on the first page");
                row.RelativeItem().Text(Lines(150));
            });
            column.Item().Text("afterwards");
        }));

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.InRange(pages.Length, 3, 4);
        Assert.Equal(Enumerable.Range(1, 150), pages.SelectMany(LinesIn));
        Assert.Contains("a title that is over on the first page", pages[0], StringComparison.Ordinal);
        Assert.All(pages.Skip(1), page => Assert.Matches(@"^(line\d{3}|afterwards|page \d of \d|\s)+$", page));
        Assert.Contains("afterwards", pages[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void ABreakAtTheTopOfAPageIsSwallowedInsideNestedColumnsAndUnderAHeader()
    {
        byte[] bytes = Report.Create()
            .Page(page =>
            {
                page.Header().Column(header => header.Item().Text("running head"));
                page.Content().Column(outer =>
                {
                    outer.Item().Column(inner =>
                    {
                        inner.Item().PageBreak();
                        inner.Item().Text("one");
                        inner.Item().PageBreak();
                        inner.Item().Text("two");
                    });
                });
            })
            .ToArray();

        using PdfDocument document = PdfDocument.Load(bytes);
        string[] pages = PageTexts(document);

        Assert.Equal(2, pages.Length);
        Assert.Contains("one", pages[0], StringComparison.Ordinal);
        Assert.Contains("two", pages[1], StringComparison.Ordinal);
    }

    private static byte[] Render(Action<Container> content) => Report.Create()
        .Page(page =>
        {
            page.Size(PageSize.A4);
            page.Margin(40);
            content(page.Content());
            page.Footer().Text(text => text.PageNumbers("page {0} of {1}"));
        })
        .ToArray();

    private static void Columns(TableDescriptor table)
    {
        table.Columns(ColumnWidth.Fixed(80), ColumnWidth.Fraction(1));
        table.Grid(0.5, PdfColor.Gray(0.7f));
    }

    private static IEnumerable<PdfStructureNode> Descendants(PdfStructureNode node) =>
        node.Children.SelectMany(Descendants).Prepend(node);

    private static string Lines(int count) =>
        string.Join('\n', Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"line{i:000}")));

    private static string[] PageTexts(PdfDocument document) => [.. document.Pages.Select(page => page.ExtractText())];

    private static IEnumerable<int> LinesIn(string text) =>
        LineNumber().Matches(text).Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));

    [GeneratedRegex(@"line(\d{3})")]
    private static partial Regex LineNumber();
}
