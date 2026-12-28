using Inkwright.Layout.Elements;
using Xunit;

namespace Inkwright.Layout.Tests;

/// <summary>
/// Where a line of a report may end. The width of the column is given in digits, which are all as
/// wide as each other in the built-in fonts, so a case reads like the text it produces. A no-break
/// space of these fonts reads back as a plain one.
/// </summary>
public sealed class LineBreakTests
{
    private const double Digit = 0.556 * 10;

    [Theory]
    // A no-break space holds a number, its unit and its currency together.
    [InlineData("1111 22\u00A0333", 8, "1111|22 333")]
    [InlineData("1111 22\u202F333", 8, "1111|22 333")]
    [InlineData("1111 22\u2007333", 8, "1111|22 333")]
    [InlineData("11 22\u00A033 44", 9, "11 22 33|44")]
    // Too wide for any line, it breaks there after all rather than inside a number.
    [InlineData("1111\u00A02222\u00A03333", 6, "1111|2222|3333")]
    [InlineData("0 11\u00A022222222", 6, "0 11|222222|22")]
    // A minus stays with its number, a hyphen inside a word still ends a line.
    [InlineData("11111 -222", 7, "11111|-222")]
    [InlineData("11111 (-22)", 8, "11111|(-22)")]
    [InlineData("11111 \u2013222", 7, "11111|\u2013222")]
    [InlineData("11111-222", 7, "11111-|222")]
    [InlineData("111--2222", 6, "111--|2222")]
    [InlineData("11/22/333", 7, "11/22/|333")]
    [InlineData("1111 /222/33", 7, "1111|/222/33")]
    [InlineData("22\u00A0-\u00A0333 44", 8, "22 - 333|44")]
    public void ALineEndsWhereItMay(string text, double digits, string lines) =>
        Assert.Equal(lines.Split('|'), Lines(digits, element => element.Add(text)));

    [Theory]
    [InlineData("1111 22", "33", 7, "1111|2233")]
    [InlineData("1111 2222", ",", 8.6, "1111|2222,")]
    [InlineData("1111 ", "2233", 7, "1111|2233")]
    [InlineData("1111", " 2233", 7, "1111|2233")]
    [InlineData("1111 22-", "33", 8, "1111 22-|33")]
    [InlineData("1111 -", "22", 6, "1111|-22")]
    [InlineData("1111", "2222", 6, "1111|2222")]
    public void AChangeOfStyleInsideAWordIsNoPlaceToBreak(string first, string second, double digits, string lines) =>
        Assert.Equal(lines.Split('|'), Lines(digits, element =>
        {
            element.Add(first);
            element.Add(second, TextStyle.Default.FontSize(10).FontColor(PdfColor.Red));
        }));

    [Fact]
    public void NoBreakSpacesAtTheStartIndentTheLine()
    {
        using PdfDocument document = Draw(20, element => element.Add("\u00A0\u00A0\u00A011\n\u00A0\n22"));
        IReadOnlyList<Text.PdfLetter> letters = document.Pages[0].ExtractLetters();
        Text.PdfLetter one = letters.First(letter => letter.Text == "1");
        Text.PdfLetter two = letters.First(letter => letter.Text == "2");

        Assert.Equal(3 * 2.78, one.Origin.X - two.Origin.X, 0.01);
        Assert.Equal(2 * 12.5, one.Origin.Y - two.Origin.Y, 0.01);
    }

    [Fact]
    public void JustifiedTextStretchesOnlyTheGapsALineMayEndAt()
    {
        using PdfDocument document = Draw(10.5, element =>
        {
            element.BaseStyle = TextStyle.Default.FontSize(10).Justify();
            element.Add("11\u00A022 33 444444");
        });

        IReadOnlyList<Text.PdfLetter> letters = document.Pages[0].ExtractLetters();
        double At(string digit) => letters.First(letter => letter.Text == digit).Origin.X;
        Assert.Equal((2 * Digit) + 2.78, At("2") - At("1"), 0.01);
        Assert.Equal((10.5 * Digit) - (2 * Digit), At("3") - At("1"), 0.11);
    }

    private static string[] Lines(double digits, Action<TextElement> fill)
    {
        using PdfDocument document = Draw(digits, fill);
        return document.Pages[0].ExtractText().TrimEnd('\n').Split('\n');
    }

    private static PdfDocument Draw(double digits, Action<TextElement> fill)
    {
        var text = new TextElement { BaseStyle = TextStyle.Default.FontSize(10) };
        fill(text);
        return PdfDocument.Load(Report.Create().Page(page =>
        {
            page.Size(new PageSize((digits * Digit) + 20.1, 200));
            page.Margin(10);
            page.Content().Child = text;
        }).ToArray());
    }
}
