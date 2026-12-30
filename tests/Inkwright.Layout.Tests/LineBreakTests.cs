using Inkwright.Layout.Elements;
using Inkwright.Tests;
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

    // Every glyph of the font is as wide as any other, so the width here is a number of characters.
    [Theory]
    [InlineData("你好世界", 3, "你好世|界")]
    // What closes a phrase never starts a line, and takes the character before it along.
    [InlineData("你好世界。", 4, "你好世|界。")]
    [InlineData("你好、世界", 2, "你|好、|世界")]
    [InlineData("你好世界！？", 5, "你好世|界！？")]
    [InlineData("ありがとう。」", 6, "ありがと|う。」")]
    [InlineData("時々刻々", 3, "時々|刻々")]
    [InlineData("气温30℃", 4, "气温|30℃")]
    // What opens one never ends a line.
    [InlineData("你好「世界」", 3, "你好|「世|界」")]
    [InlineData("你好“世界”", 3, "你好|“世|界”")]
    [InlineData("“你好”世界", 4, "“你好”|世界")]
    [InlineData("价格￥100", 4, "价格|￥100")]
    // Punctuation with nowhere to go breaks like any word too long for its line.
    [InlineData("你。。。", 2, "你。|。。")]
    // Characters outside the basic plane are characters like the others.
    [InlineData("1 𠀀𠀁𠀂", 3, "1 𠀀|𠀁𠀂")]
    [InlineData("𠀀𠀁。", 2, "𠀀|𠀁。")]
    // The apostrophe and the quotation marks of Latin text are left alone.
    [InlineData("it’s “so” so", 6, "it’s|“so”|so")]
    public void ChinesePunctuationStaysWithItsText(string text, int glyphs, string lines) =>
        Assert.Equal(lines.Split('|'), Glyphs(glyphs, [text]));

    [Theory]
    [InlineData("你好世界", "。", 4, "你好世|界。")]
    [InlineData("你好「", "世界", 3, "你好|「世界")]
    [InlineData("你好", "世界", 2, "你好|世界")]
    [InlineData("你好“", "世界", 3, "你好|“世界")]
    public void PunctuationInAnotherStyleStaysWithItsTextToo(string first, string second, int glyphs, string lines) =>
        Assert.Equal(lines.Split('|'), Glyphs(glyphs, [first, string.Empty, second]));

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

    private static string[] Glyphs(int count, string[] runs)
    {
        using var fonts = new TestFont();
        using var document = PdfDocument.Create();
        string path = fonts.Install("Any", string.Concat(runs) + " -").PathOf("Any");
        TextStyle style = TextStyle.Default.FontSize(10).Font(document.Fonts.Embed(path));
        var text = new TextElement { BaseStyle = style };
        for (int i = 0; i < runs.Length; i++)
            text.Add(runs[i], i % 4 == 0 ? style : style.FontColor(PdfColor.Red));

        Report.Create().Page(page =>
        {
            page.Size(new PageSize((count * 6) + 20.1, 200));
            page.Margin(10);
            page.Content().Child = text;
        }).Render(document);

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        return reloaded.Pages[0].ExtractText().TrimEnd('\n').Split('\n');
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
