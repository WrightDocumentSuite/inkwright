using Inkwright.Layout.Elements;
using Xunit;

namespace Inkwright.Layout.Tests;

/// <summary>A cell after one that covers several columns takes the width of the column it stands in.</summary>
public sealed class TableSpanTests
{
    // Column edges on the page: 10, 50, 150, 210, 290.
    private static readonly double[] Edges = [10, 50, 150, 210, 290];

    [Theory]
    [InlineData(1, 1, 1, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(1, 2, 1)]
    [InlineData(1, 1, 2)]
    [InlineData(3, 1)]
    [InlineData(2, 2)]
    [InlineData(4)]
    [InlineData(1, 5)]
    public void EachCellReachesTheEdgeOfItsOwnColumns(params int[] spans)
    {
        using PdfDocument document = Draw(row =>
        {
            foreach (int span in spans)
                row.Cell(span).Text("x", TextStyle.Default.AlignRight());
        });

        List<double> expected = [];
        for (int column = 0, i = 0; i < spans.Length; column += spans[i], i++)
            expected.Add(Edges[Math.Min(column + spans[i], 4)]);

        Assert.Equal(expected, document.Pages[0].ExtractLetters().Select(letter => Math.Round(letter.Bounds.Right, 2)));
    }

    [Fact]
    public void TextAfterASpanBreaksAtTheWidthOfItsColumn()
    {
        // The last column is 80 points wide; the third, which the cell was measured by, is 60.
        using PdfDocument document = Draw(row =>
        {
            row.Cell(3).Text("Total");
            row.Text("1 234 567.00 $");
        });

        Assert.Equal("Total 1 234 567.00 $", document.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void ARowOfSpansTallerThanAPageKeepsEveryLine()
    {
        using PdfDocument document = Draw(row =>
        {
            row.Cell(2).Text(string.Join('\n', Enumerable.Range(1, 30).Select(line => $"a{line}")));
            row.Cell(2).Text(string.Join('\n', Enumerable.Range(1, 40).Select(line => $"b{line}")));
        });

        string text = string.Concat(document.Pages.Select(page => page.ExtractText()));
        string[] words = text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.True(document.Pages.Count > 2);
        Assert.Equal(70, words.Distinct().Count());
        Assert.Equal(70, words.Length);
    }

    private static PdfDocument Draw(Action<TableRowDescriptor> fill) =>
        PdfDocument.Load(Report.Create().Page(page =>
        {
            page.Size(new PageSize(300, 200));
            page.Margin(10);
            page.Content().Table(table =>
            {
                table.CellPadding(0);
                table.Columns(ColumnWidth.Fixed(40), ColumnWidth.Fixed(100), ColumnWidth.Fixed(60), ColumnWidth.Fixed(80));
                fill(table.Row());
            });
        }).ToArray());
}
