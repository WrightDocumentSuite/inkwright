using Inkwright.Cos;
using Inkwright.Fonts;
using Inkwright.Tests;
using Xunit;

namespace Inkwright.Forms.Tests;

public sealed class UnicodeAppearanceTests
{
    [Theory]
    [InlineData("Alice (Smith)")]
    [InlineData("Renée Müller €")]
    [InlineData("Иван Петров")]
    [InlineData("张三")]
    public void TextRemainsReadableAfterFlattening(string name)
    {
        using var document = PdfDocument.Create();
        var form = PdfForm.OpenOrCreate(document);
        var field = form.AddTextField(document.Pages.Add(), PdfRectangle.FromSize(30, 600, 300, 30), "name");
        try
        {
            field.SetValue(name);
        }
        catch (InvalidOperationException) when (
            (name == "张三" && SystemFonts.Find("SimSun") is null) ||
            (name == "Иван Петров" && SystemFonts.Find("Arial") is null && SystemFonts.Find("DejaVu Sans") is null))
        {
            // Hosts with no suitable font must reject the input before storing a broken value.
            Assert.Null(field.Value);
            return;
        }

        using var filled = PdfDocument.Load(document.ToArray());
        var reopened = PdfForm.Open(filled)!;
        Assert.Equal(name, reopened["name"]!.Value);
        reopened.Flatten();
        using var flat = PdfDocument.Load(filled.ToArray());
        Assert.Contains(name, flat.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitAppearanceFontMustBelongToThisDocumentAndCoverTheInput()
    {
        using var document = PdfDocument.Create();
        using var other = PdfDocument.Create();
        var form = PdfForm.OpenOrCreate(document);
        var field = form.AddTextField(document.Pages.Add(), PdfRectangle.FromSize(30, 600, 300, 30), "name", "Old");
        form.AppearanceFont = other.Fonts.Helvetica;
        Assert.Throws<InvalidOperationException>(() => field.SetValue("New"));
        form.AppearanceFont = document.Fonts.Helvetica;
        Assert.Throws<InvalidOperationException>(() => field.SetValue("Иван"));
        Assert.Equal("Old", field.Value);
        field.SetValue("New");
        Assert.Equal("New", field.Value);
    }

    [Fact]
    public void MissingGlyphPreservesThePreviousValueAndPreventsFlattening()
    {
        using var document = PdfDocument.Create();
        var form = PdfForm.OpenOrCreate(document);
        var field = form.AddTextField(document.Pages.Add(), PdfRectangle.FromSize(30, 600, 300, 30), "name", "Old");
        var old = field.Dictionary.GetDictionary(PdfName.Get("AP"));
        Assert.Throws<InvalidOperationException>(() => field.SetValue("\U0010FFFF"));
        Assert.Equal("Old", field.Value);
        Assert.Same(old, field.Dictionary.GetDictionary(PdfName.Get("AP")));

        field.Dictionary["V"] = PdfValue.TextString("\U0010FFFF");
        Assert.Throws<InvalidOperationException>(form.Flatten);
        Assert.Single(form);
        Assert.Single(document.Pages[0].Annotations);
    }

    [Fact]
    public void AMarkThatOnlySaysHowToDrawASignNeedsNoGlyph()
    {
        using var fonts = new TestFont();
        using var document = PdfDocument.Create();
        PdfForm form = PdfForm.OpenOrCreate(document);
        form.AppearanceFont = document.Fonts.Embed(fonts.Install("Any", "ok ❤").PathOf("Any"));
        PdfFormField field = form.AddTextField(document.Pages.Add(), PdfRectangle.FromSize(30, 600, 300, 30), "name");

        field.SetValue("ok ❤\uFE0F");
        form.Flatten();

        using PdfDocument flat = PdfDocument.Load(document.ToArray());
        Assert.Equal("ok ❤", flat.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void HalfOfAnEmojiIsShownAsAnUnknownCharacter()
    {
        using var fonts = new TestFont();
        using var document = PdfDocument.Create();
        PdfForm form = PdfForm.OpenOrCreate(document);
        form.AppearanceFont = document.Fonts.Embed(fonts.Install("Any", "ok \uFFFD").PathOf("Any"));
        PdfFormField field = form.AddTextField(document.Pages.Add(), PdfRectangle.FromSize(30, 600, 300, 30), "name");

        field.SetValue("ok \uD83D");
        Assert.Equal("ok \uFFFD", field.Value);
        form.Flatten();

        using PdfDocument flat = PdfDocument.Load(document.ToArray());
        Assert.Equal("ok \uFFFD", flat.Pages[0].ExtractText().Trim());
    }
}
