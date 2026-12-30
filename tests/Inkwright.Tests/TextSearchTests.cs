using System.Text;
using Inkwright.Content;
using Inkwright.Redaction;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Tests;

public class TextSearchTests
{
    [Fact]
    public void FindsAPhraseAndPointsAtTheGlyphs()
    {
        IReadOnlyList<PdfLetter> letters = Line("the quick brown fox");

        IReadOnlyList<PdfTextMatch> matches = TextSearch.Find(letters, "quick");

        PdfTextMatch match = Assert.Single(matches);
        Assert.Equal("quick", match.Text);
        Assert.Equal(5, match.Letters.Count);

        // The box starts at the 'q', which is the fourth glyph: the space is not one.
        Assert.Equal(letters[3].Origin.X, match.Bounds.Left, 1);
    }

    [Fact]
    public void LooksPastAccentsUnlessThePhraseCarriesThem()
    {
        IReadOnlyList<PdfLetter> letters = Line("r\u00E9sum\u00E9 attached");

        Assert.Single(TextSearch.Find(letters, "resume"));
        Assert.Single(TextSearch.Find(letters, "r\u00E9sum\u00E9"));

        // The accents come back on demand, and a phrase that carries them is matched with them.
        Assert.Empty(TextSearch.Find(letters, "resume", TextSearchOptions.Exact));
        Assert.Empty(TextSearch.Find(Line("resume attached"), "r\u00E9sum\u00E9"));
    }

    [Fact]
    public void MatchesTextWhereverTheAccentsWereStored()
    {
        // The same word decomposed: 'e' followed by a combining acute accent.
        IReadOnlyList<PdfLetter> letters = Line("cafe\u0301");

        Assert.Single(TextSearch.Find(letters, "cafe"));
        Assert.Single(TextSearch.Find(letters, "caf\u00E9"));
    }

    [Theory]
    [InlineData("Total", "Total")]
    [InlineData("100", "100")]
    [InlineData("😀", "😀")]
    [InlineData("😀 resume", "😀 r\u00E9sum\u00E9")]
    [InlineData("👍", null)]
    // A character outside the basic plane that is a base and its mark, the same as é is.
    [InlineData("\U0001109A", "\U0001109A")]
    [InlineData("\U00011099\U000110BA", "\U0001109A")]
    public void APageWithAnEmojiIsSearchedLikeAnyOther(string phrase, string? expected)
    {
        IReadOnlyList<PdfTextMatch> matches =
            TextSearch.Find(Line("Total 100 😀 r\u00E9sum\u00E9 \U0001109A end"), phrase);

        Assert.Equal(expected, matches.Select(match => match.Text).SingleOrDefault());
        Assert.All(matches, match => Assert.Equal(match.Letters.Count, match.Text.EnumerateRunes().Count(rune => rune.Value != ' ')));
    }

    [Fact]
    public void HalfOfAnEmojiInThePhraseOrOnThePageFindsNothingAndStopsNothing()
    {
        Assert.Empty(TextSearch.Find(Line("Total 100"), "100 \uD83D"));
        Assert.Empty(TextSearch.Find(Line("Total 😀 100"), "\uDE00"));

        // The character map of a damaged file can give a glyph any code, half of a pair included.
        List<PdfLetter> letters = Line("Total x 100");
        letters[5] = new PdfLetter("\uD83D", letters[5].Origin, 6, 12, 12, "F1", 0);
        Assert.Single(TextSearch.Find(letters, "100"));
        Assert.Single(TextSearch.Find(letters, "total"));
    }

    [Fact]
    public void AWordIsTakenOffAPageThatHasAnEmoji()
    {
        using var fonts = new TestFont();
        using var document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        using (ContentCanvas canvas = ContentCanvas.ForPage(page))
        {
            canvas.DrawText("keep 😀 secret", 72, 700, document.Fonts.Embed(fonts.Install("Any", "kepscrt 😀").PathOf("Any")), 12);
            canvas.Commit();
        }

        page.RedactText("secret", new PdfRedactionOptions { FillColor = PdfColor.Black });

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        Assert.Equal("keep 😀", reloaded.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void ReadsLigaturesAsTheLettersTheyStandFor()
    {
        IReadOnlyList<PdfLetter> letters = Line("the \uFB01nal \uFB02ourish");

        Assert.Single(TextSearch.Find(letters, "final"));
        Assert.Single(TextSearch.Find(letters, "flourish"));

        // The match still reports what is actually printed on the page.
        Assert.Equal("\uFB01nal", TextSearch.Find(letters, "final")[0].Text);
        Assert.Empty(TextSearch.Find(letters, "final", TextSearchOptions.Exact));
    }

    [Fact]
    public void JoinsAWordBrokenAcrossTwoLines()
    {
        List<PdfLetter> letters = [.. Line("a hyphen-", 700), .. Line("ated word", 680)];

        PdfTextMatch match = Assert.Single(TextSearch.Find(letters, "hyphenated"));

        // The match spans both lines, so a highlight needs a box on each.
        Assert.Equal(2, match.Areas.Count);
        Assert.Empty(TextSearch.Find(letters, "hyphenated", TextSearchOptions.Exact));
    }

    [Fact]
    public void KeepsAHyphenThatIsPartOfTheWord()
    {
        // A hyphen in the middle of a line joins a compound word rather than breaking one.
        IReadOnlyList<PdfLetter> letters = Line("a well-known fact");

        Assert.Single(TextSearch.Find(letters, "well-known"));
        Assert.Empty(TextSearch.Find(letters, "wellknown"));
    }

    [Fact]
    public void ReadsTypographicQuotesAsPlainOnes()
    {
        IReadOnlyList<PdfLetter> letters = Line("it\u2019s \u201Cquoted\u201D");

        Assert.Single(TextSearch.Find(letters, "it's"));
        Assert.Single(TextSearch.Find(letters, "\"quoted\""));
    }

    [Fact]
    public void MatchesWholeWordsOnlyWhenAsked()
    {
        IReadOnlyList<PdfLetter> letters = Line("format the formatted form");

        Assert.Equal(3, TextSearch.Find(letters, "form").Count);
        Assert.Single(TextSearch.Find(letters, "form", new TextSearchOptions { WholeWords = true }));
    }

    [Fact]
    public void FindsEveryOccurrenceWithoutOverlapping()
    {
        IReadOnlyList<PdfLetter> letters = Line("aaaa");

        Assert.Equal(2, TextSearch.Find(letters, "aa").Count);
    }

    [Fact]
    public void ComposesGlyphsIntoOneLineOfText()
    {
        List<PdfLetter> letters = [.. Line("first", 700), .. Line("second", 680)];

        Assert.Equal("first second", TextSearch.Compose(letters));
    }

    private static List<PdfLetter> Line(string text, double y = 700)
    {
        var letters = new List<PdfLetter>(text.Length);
        double x = 100;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == ' ')
            {
                x += 10;
                continue;
            }

            letters.Add(new PdfLetter(rune.ToString(), new PdfPoint(x, y), 6, 12, 12, "F1", 0));
            x += 6;
        }

        return letters;
    }
}
