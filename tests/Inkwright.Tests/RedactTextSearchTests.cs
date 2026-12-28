using Inkwright.Content;
using Inkwright.Redaction;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Tests;

/// <summary>
/// What <c>RedactText</c> has to find: everything a parser can still read off the page, whether or
/// not the page shows it and whichever way it is turned.
/// </summary>
public sealed class RedactTextSearchTests
{
    private const string Secret = "PASSPORT 4401";

    [Theory]
    [InlineData("3 Tr 1 0 0 1 72 700 Tm (PASSPORT 4401) Tj")]
    [InlineData("7 Tr 1 0 0 1 72 700 Tm (PASSPORT 4401) Tj")]
    [InlineData("1 0 0 1 72 -300 Tm (PASSPORT 4401) Tj")]
    [InlineData("1 0 0 1 590 700 Tm (PASSPORT 4401) Tj")]
    public void RemovesTextThePageDoesNotShow(string text)
    {
        using PdfDocument document = WithContent($"BT /F1 12 Tf {text} ET\nBT /F1 12 Tf 0 Tr 1 0 0 1 72 640 Tm (Printed) Tj ET");
        PdfPage page = document.Pages[0];
        Assert.DoesNotContain(Secret, page.ExtractText(), StringComparison.Ordinal);

        PdfRedactionResult result = document.RedactText(Secret);

        Assert.Equal(Secret.Length, result.GlyphsRemoved);
        Assert.Equal(1, result.RegionsApplied);
        AssertGone(document, "4401");
        Assert.Contains("Printed", page.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void RemovesTextInsideAClipThatHidesIt()
    {
        using PdfDocument document = WithContent(
            "q 0 0 10 10 re W n BT /F1 12 Tf 72 700 Td (PASSPORT 4401) Tj ET Q");

        Assert.Equal(Secret.Length, document.RedactText(Secret).GlyphsRemoved);
        AssertGone(document, "4401");
    }

    [Fact]
    public void FindsAPrintedWordWithInvisibleTextBetweenItsLettersAndTheOtherWayRound()
    {
        using PdfDocument document = WithContent(
            "BT /F1 12 Tf 72 700 Td (SEC) Tj ET\n" +
            "BT /F1 12 Tf 3 Tr 72 600 Td (HID) Tj ET\n" +
            "BT /F1 12 Tf 0 Tr 96.68 700 Td (RET) Tj ET\n" +
            "BT /F1 12 Tf 3 Tr 92.67 600 Td (DEN) Tj ET");

        Assert.Equal(6, document.RedactText("SECRET").GlyphsRemoved);
        Assert.Equal(6, document.RedactText("HIDDEN").GlyphsRemoved);
        Assert.Empty(TextExtractor.ExtractEveryLetter(document.Pages[0]));
    }

    [Theory]
    [InlineData(90, "before", "behind")]
    [InlineData(180, "before", "behind")]
    [InlineData(270, "before", "behind")]
    [InlineData(0.4, "before", "behind")]
    [InlineData(37, "bef", "ind")]
    public void RemovesTextSetAtAnAngleAndLeavesTheTextAroundIt(double degrees, string before, string behind)
    {
        // Glyphs are tested by the upright box around them, so on a slanted line the letters right
        // next to the phrase can go with it.
        (double sin, double cos) = Math.SinCos(double.DegreesToRadians(degrees));

        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        using (ContentCanvas canvas = ContentCanvas.ForPage(page))
        {
            canvas.Save().Transform(new PdfMatrix(cos, sin, -sin, cos, 300, 420));
            canvas.DrawText("before PASSPORT 4401 behind", -90, 0, document.Fonts.Helvetica, 12);
            canvas.DrawText("the line above", -90, 30, document.Fonts.Helvetica, 12);
            canvas.DrawText("the line below", -90, -30, document.Fonts.Helvetica, 12);
            canvas.Restore();
            canvas.Commit();
        }

        PdfTextMatch match = Assert.Single(page.FindText(Secret));
        Assert.Equal(Secret.Length, match.Letters.Count);
        Assert.Single(match.Areas);

        document.RedactText(Secret, new PdfRedactionOptions { OverlayText = "GONE" });

        Assert.Empty(page.FindText("PASSPORT"));
        Assert.Empty(page.FindText("4401"));
        Assert.Single(page.FindText(before));
        Assert.Single(page.FindText(behind));
        Assert.Single(page.FindText("the line above"));
        Assert.Single(page.FindText("the line below"));
    }

    [Fact]
    public void RemovesMirroredTextAndNotTheLineOnItsOtherSide()
    {
        using PdfDocument document = WithContent(
            "q -1 0 0 1 300 500 cm BT /F1 12 Tf 0 0 Td (PASSPORT 4401) Tj ET Q\n" +
            "q 1 0 0 -1 100 400 cm BT /F1 12 Tf 0 0 Td (PASSPORT 4401) Tj ET Q\n" +
            "BT /F1 12 Tf 100 406 Td (neighbour) Tj ET");

        Assert.Equal(2 * Secret.Length, document.RedactText(Secret).GlyphsRemoved);
        Assert.Contains("neighbour", document.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TakesTheScanAlongWithTheTextUnderIt(bool removeImages)
    {
        using PdfDocument document = WithContent(
            "q 595 0 0 842 0 0 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 80> EI Q\n" +
            "BT /F1 12 Tf 3 Tr 72 700 Td (PASSPORT 4401) Tj ET");

        PdfRedactionResult result = document.RedactText(Secret, new PdfRedactionOptions { RemoveImages = removeImages });

        Assert.Equal(Secret.Length, result.GlyphsRemoved);
        Assert.Equal(removeImages ? 1 : 0, result.ImagesRemoved);
    }

    [Fact]
    public void SearchingStillSeesOnlyWhatThePageShows()
    {
        using PdfDocument document = WithContent("BT /F1 12 Tf 3 Tr 72 700 Td (PASSPORT 4401) Tj ET");

        Assert.Empty(document.Pages[0].FindText(Secret));
        Assert.Empty(document.Pages[0].ExtractText());
    }

    private static PdfDocument WithContent(string content)
    {
        PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        using (ContentCanvas canvas = ContentCanvas.ForPage(page))
        {
            canvas.DrawText(" ", 10, 10, document.Fonts.Helvetica, 12);
            canvas.Commit();
        }

        page.SetContent(System.Text.Encoding.ASCII.GetBytes(content));
        return document;
    }

    private static void AssertGone(PdfDocument document, string text)
    {
        using PdfDocument saved = PdfDocument.Load(document.ToArray(new PdfSaveOptions { RemoveUnusedObjects = true }));
        foreach (PdfPage page in saved.Pages)
            Assert.DoesNotContain(text, TextSearch.Compose(TextExtractor.ExtractEveryLetter(page)), StringComparison.Ordinal);
    }
}
