using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Fonts;
using Xunit;

namespace Inkwright.Tests;

/// <summary>
/// An embedded font is complete only when the last letter drawn with it is known, so it is written
/// late. Whoever reads or copies a page before the document is saved must still see a whole font:
/// text that quietly turns into other letters, or is not found by a redaction, is worse than an error.
/// </summary>
public sealed class UnsavedFontTests : IDisposable
{
    private const string Line = "Account 40817 is closed";

    private readonly TestFont _fonts = new();
    private readonly string _path;

    public UnsavedFontTests()
    {
        _fonts.Install("Probe", " 0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");
        _path = _fonts.PathOf("Probe");
    }

    public static TheoryData<string> Copies => ["merge", "extract", "import", "import many"];

    [Theory]
    [MemberData(nameof(Copies))]
    public void PagesCopiedFromAnUnsavedDocumentKeepTheirText(string how)
    {
        using PdfDocument source = Draw(Line);
        using PdfDocument copy = Copy(source, how);
        using PdfDocument result = PdfDocument.Load(copy.ToArray());

        Assert.Equal(Line, result.Pages[0].ExtractText().Trim());

        PdfDictionary font = FontOf(result.Pages[0]);
        PdfDictionary descendant = font.GetArray(PdfNames.DescendantFonts)!.GetDictionary(0)!;
        byte[] program = descendant.GetDictionary(PdfNames.FontDescriptor)!.GetStream(PdfNames.FontFile2)!.Decode().ToArray();

        TrueTypeFont subset = TrueTypeFont.Parse(program);
        Assert.True(subset.GetGlyphRange(TrueTypeFont.Load(_path).GetGlyph('A')).Length > 0, "the copy lost its glyphs");
        Assert.NotNull(descendant.GetArray(PdfNames.W));
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public void TheSourceCanBeDrawnOnAfterItsPagesWereCopied(string how)
    {
        using PdfDocument source = Draw(Line);
        using PdfDocument copy = Copy(source, how);
        Add(source, "New owner Zed", 500);

        using PdfDocument first = PdfDocument.Load(copy.ToArray());
        using PdfDocument second = PdfDocument.Load(source.ToArray());

        Assert.Equal(Line, first.Pages[0].ExtractText().Trim());
        Assert.Contains(Line, second.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("New owner Zed", second.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TextIsReadFromADocumentThatWasNeverSaved()
    {
        using PdfDocument document = Draw(Line);

        Assert.Equal(Line, document.Pages[0].ExtractText().Trim());
        Assert.Single(document.Pages[0].FindText("40817"));
        Assert.Equal(Line, document.ToMarkdown().Text.Trim());
    }

    [Fact]
    public void LettersDrawnAfterASaveAreReadToo()
    {
        using PdfDocument document = Draw(Line);
        document.ToArray();
        Add(document, "Quiz", 500);

        Assert.Contains("Quiz", document.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnsavedDocumentMeasuresItsLettersLikeASavedOne()
    {
        using PdfDocument document = Draw(Line);
        using PdfDocument saved = PdfDocument.Load(Draw(Line).ToArray());

        Assert.Equal(
            saved.Pages[0].ExtractLetters().Select(letter => letter.Bounds),
            document.Pages[0].ExtractLetters().Select(letter => letter.Bounds));
    }

    [Fact]
    public void APhraseIsRedactedFromADocumentThatWasNeverSaved()
    {
        using PdfDocument document = Draw(Line);

        PdfRedactionResult result = document.RedactText("40817");

        Assert.Equal(5, result.GlyphsRemoved);
        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        Assert.DoesNotContain("40817", reloaded.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("is closed", reloaded.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARegionTakesTheSameLettersBeforeAndAfterASave()
    {
        using PdfDocument unsaved = Draw(Line);
        using PdfDocument saved = PdfDocument.Load(Draw(Line).ToArray());
        PdfRectangle region = saved.Pages[0].FindText("40817")[0].Bounds;

        PdfRedactionResult expected = saved.Pages[0].Redact(region);
        PdfRedactionResult actual = unsaved.Pages[0].Redact(region);

        Assert.Equal(expected.GlyphsRemoved, actual.GlyphsRemoved);
        Assert.Equal(saved.Pages[0].ExtractText(), unsaved.Pages[0].ExtractText());
    }

    [Fact]
    public void SavingAgainAddsNothing()
    {
        using PdfDocument document = Draw(Line);
        var options = new PdfSaveOptions { UpdateModificationDate = false };

        int objects = CountObjects(document.ToArray(options));

        Assert.Equal(objects, CountObjects(document.ToArray(options)));
        document.Pages[0].ExtractText();
        Assert.Equal(objects, CountObjects(document.ToArray(options)));
    }

    [Fact]
    public void AFontThatWasFinishedEarlyStillCoversWhatIsDrawnLater()
    {
        using PdfDocument document = Draw("one");
        document.Pages[0].ExtractText();
        Add(document, "two XYZ", 500);

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        string text = reloaded.Pages[0].ExtractText();

        Assert.Contains("one", text, StringComparison.Ordinal);
        Assert.Contains("two XYZ", text, StringComparison.Ordinal);
    }

    public void Dispose() => _fonts.Dispose();

    private static PdfDocument Copy(PdfDocument source, string how)
    {
        if (how == "merge")
            return PdfDocument.Merge(source);

        if (how == "extract")
            return source.ExtractPages(0);

        var target = PdfDocument.Create();
        if (how == "import")
            target.Pages.Import(source.Pages[0]);
        else
            target.Pages.ImportMany(source, source.Pages);

        return target;
    }

    private PdfDocument Draw(string text)
    {
        var document = PdfDocument.Create();
        document.Pages.Add();
        Add(document, text, 600);
        return document;
    }

    private void Add(PdfDocument document, string text, double y)
    {
        using ContentCanvas canvas = ContentCanvas.ForPage(document.Pages[0]);
        canvas.DrawText(text, 60, y, document.Fonts.Embed(_path), 18);
        canvas.Commit();
    }

    private static PdfDictionary FontOf(PdfPage page)
    {
        PdfDictionary fonts = page.Resources.GetDictionary(PdfNames.Font)!;
        return fonts.GetDictionary(fonts.Keys[0])!;
    }

    private static int CountObjects(byte[] file)
    {
        using PdfDocument document = PdfDocument.Load(file);
        return document.IndirectObjectIds.Count();
    }
}
