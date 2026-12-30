using System.Xml.Linq;
using Inkwright.Annotations;
using Inkwright.Content;
using Inkwright.Fonts;
using Inkwright.Metadata;
using Inkwright.Redaction;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Tests;

/// <summary>
/// Text no one would write and programs produce all the same: half of an emoji, left by cutting a
/// string at a fixed length, and codes that XML cannot hold. None of it stops a document.
/// </summary>
public sealed class BrokenTextTests
{
    private const string Latin = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 .,:;-";

    // Neither an attribute nor the list of found tests can keep half of a pair: both are UTF-8. So
    // the cases are read when the test runs.
    public static TheoryData<string, string, int> Halves => new()
    {
        { "a\uD83D", "a?", 2 },
        { "\uDE00b", "?b", 2 },
        { "a\uD83D b", "a? b", 4 },
        { "\uDE00\uD83D", "??", 2 },
        { "a😀b", "a?b", 3 },
    };

    public static TheoryData<string, string> Titles => new()
    {
        { "Plan & <fact>", "Plan & <fact>" },
        { "Plan\u000Band fact", "Plan and fact" },
        { "Plan\u0000\u001F", "Plan  " },
        { "Plan\uD83D", "Plan\uFFFD" },
        { "Plan\uFFFE\uFFFF😀\t\u0085", "Plan\uFFFD\uFFFD😀\t\u0085" },
    };

    [Theory]
    [MemberData(nameof(Halves), DisableDiscoveryEnumeration = true)]
    public void HalfOfAnEmojiIsAnUnknownCharacter(string text, string builtIn, int codes)
    {
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin);
        PdfFont embedded = document.Fonts.Embed(fonts.PathOf("Arial"));
        PdfFont helvetica = document.Fonts.Helvetica;

        Assert.DoesNotContain('\uFFFD', text);
        Assert.Equal(System.Text.Encoding.ASCII.GetBytes(builtIn), helvetica.Encode(text));
        Assert.Equal(helvetica.Measure(builtIn, 10), helvetica.Measure(text, 10), 6);

        // An embedded font has one glyph for whatever it lacks, as wide as the rest of this one.
        Assert.Equal(codes * 2, embedded.Encode(text).Length);
        Assert.Equal(codes * 6, embedded.Measure(text, 10), 6);
        Assert.Equal(codes, embedded.CountCodes(text));
        Assert.Equal(builtIn.Length, helvetica.CountCodes(text));
    }

    [Theory]
    [InlineData("❤\uFE0F", 1, 6)]
    [InlineData("❤\uFE0E!", 2, 12)]
    [InlineData("葛\U000E0100", 1, 6)]
    [InlineData("❤\u200D❤", 2, 12)]
    [InlineData("\uFEFF❤\u200B!\u200E", 2, 12)]
    public void AMarkThatShowsNothingTakesNoRoom(string text, int codes, double width)
    {
        // One font has no glyph for the mark. Segoe UI Emoji has the others: a selector as wide as a
        // letter, and a joiner that takes no room and draws a sign for itself.
        const string Marks = "\uFE0F\uFE0E\U000E0100\u200D\u200B\u200E\uFEFF";
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont()
            .Install("Without", "❤!葛").Install("Wide", "❤!葛", hollow: Marks)
            .Install("Drawn", "❤!葛", flat: Marks).Install("Flat", "❤!葛", hollow: Marks, flat: Marks);

        foreach (string family in new[] { "Without", "Wide", "Drawn" })
        {
            PdfFont font = document.Fonts.Embed(fonts.PathOf(family));
            Assert.Equal(codes * 2, font.Encode(text).Length);
            Assert.Equal(width, font.Measure(text, 10), 6);
            Assert.Equal(codes, font.CountCodes(text));
        }

        // Where nothing shows it is written, and whoever copies the text gets it back.
        PdfFont flat = document.Fonts.Embed(fonts.PathOf("Flat"));
        Assert.Equal(text.EnumerateRunes().Count() * 2, flat.Encode(text).Length);
        Assert.Equal(width, flat.Measure(text, 10), 6);
        Assert.Equal(text.EnumerateRunes().Count(), flat.CountCodes(text));
    }

    [Fact]
    public void ABrokenStringIsAcceptedWhereverTextIsWritten()
    {
        const string Half = "ok \uD83D";
        using var document = PdfDocument.Create();
        using TestFont fonts = new TestFont().Install("Arial", Latin);
        fonts.AttachTo(document);
        PdfPage page = document.Pages.Add(PageSize.Letter);
        using (ContentCanvas canvas = ContentCanvas.ForPage(page))
        {
            canvas.DrawText(Half + " secret", 72, 700, document.Fonts.Helvetica, 12);
            canvas.DrawText(Half, 72, 680, document.Fonts.Embed(fonts.PathOf("Arial")), 12);
            canvas.Commit();
        }

        document.Info.Title = Half;
        PdfOutline.OpenOrCreate(document).Add(Half);
        page.Annotations.AddNote(new PdfPoint(300, 700), Half, Half);
        page.Annotations.AddFreeText(new PdfRectangle(72, 500, 320, 580), Half, Half);
        page.Annotations.AddStamp(new PdfRectangle(72, 400, 240, 460), Half);
        page.RedactText("secret", new PdfRedactionOptions { OverlayText = Half });
        Assert.Empty(page.FindText(Half));

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        Assert.Equal("ok \uFFFD", reloaded.Info.Title);
        Assert.Equal("ok \uFFFD", reloaded.Outline!.Items[0].Title);
        Assert.Contains("ok ?", reloaded.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(2, reloaded.Pages[0].Annotations.OfType<PdfMarkupAnnotation>().Count(note => note.Contents == "ok \uFFFD"));
        Assert.Contains("ok \uFFFD", reloaded.ExportXfdf(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Titles), DisableDiscoveryEnumeration = true)]
    public void MetadataStaysReadableXml(string title, string expected)
    {
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        string packet = new XmpMetadata { Title = title }.Build();

        Assert.Equal(expected, Assert.Single(XDocument.Parse(packet.Trim('\uFEFF')).Descendants(dc + "title")).Value);

        string declaration = PdfDeclarations.Build([new PdfDeclaration("https://example.org") { ClaimedBy = title }]);
        Assert.Equal(expected, XDocument.Parse(
            $"<x xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">{declaration}</x>")
            .Descendants(XName.Get("claimBy", PdfDeclarations.Namespace)).Single().Value);
    }

    [Theory]
    [InlineData("a\u000Bb", "a\u000Bb")]
    [InlineData("a\uFFFEb\uFFFF", "a\uFFFDb\uFFFD")]
    public void CommentsWithCodesXmlLacksGoThroughAnExchange(string text, string expected)
    {
        using var document = PdfDocument.Create();
        document.Pages.Add().Annotations.AddNote(new PdfPoint(10, 10), text, text);
        string xfdf = document.ExportXfdf();

        using var other = PdfDocument.Create();
        other.Pages.Add();
        other.ImportXfdf(xfdf);

        PdfMarkupAnnotation note = Assert.IsAssignableFrom<PdfMarkupAnnotation>(other.Pages[0].Annotations.First());
        Assert.Equal((expected, expected), (note.Contents, note.Author));
    }
}
