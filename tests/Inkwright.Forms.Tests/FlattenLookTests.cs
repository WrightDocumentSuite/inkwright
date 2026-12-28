using System.Text;
using Inkwright.Annotations;
using Inkwright.Cos;
using Xunit;

namespace Inkwright.Forms.Tests;

/// <summary>
/// Flattening fixes what a viewer shows. The look that came with a form is worth more than a new
/// one, so it is drawn again only when there is a reason to.
/// </summary>
public sealed class FlattenLookTests
{
    [Fact]
    public void AFieldKeepsTheLookItCameWith()
    {
        // A script this library does not read turned the number into something else.
        Assert.Equal("12,50 EUR net", Flattened("12.5", "12,50 EUR net"));
    }

    [Fact]
    public void AValueWithoutAnythingToShowForItIsDrawn()
    {
        Assert.Equal("12.5", Flattened("12.5", string.Empty));
        Assert.Equal("12.5", Flattened("12.5", null));
    }

    [Fact]
    public void ALookWithoutAValueStays()
    {
        Assert.Equal("As agreed", Flattened(null, "As agreed"));
        Assert.Equal("As agreed", Flattened(null, "As agreed", form =>
        {
            form.NeedAppearances = true;
            form["field"]!.Dictionary.Set(PdfName.Get("RV"), PdfValue.TextString("<body><p>As agreed</p></body>"));
        }));
    }

    [Fact]
    public void AFormThatAsksForNewLooksGetsThem()
    {
        Assert.Equal("12.5", Flattened("12.5", "8.0", form => form.NeedAppearances = true));
        Assert.Equal("12.5", Flattened("12.5", "12.5", form => form.NeedAppearances = true));
    }

    [Fact]
    public void AValueWrittenPastTheFieldIsDrawn() =>
        Assert.Equal("99", Flattened("12.5", "12.5", form => form["field"]!.Dictionary.Set(PdfName.Get("V"), PdfValue.TextString("99"))));

    [Fact]
    public void AnImportedValueIsDrawn()
    {
        using PdfDocument document = PdfDocument.Load(Build("12.5", "12.5"));
        document.ImportXfdf("""
            <?xml version="1.0"?><xfdf xmlns="http://ns.adobe.com/xfdf/"><fields>
            <field name="field"><value>99</value></field></fields></xfdf>
            """);
        PdfForm.Open(document)!.Flatten();

        Assert.Equal("99", document.Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(32, false)]
    [InlineData(32 | 4, false)]
    [InlineData(4, true)]
    [InlineData(0, true)]
    public void AFieldNobodySeesIsNotPrinted(int flags, bool drawn)
    {
        byte[] file = Build("secret", "secret", form =>
            form["field"]!.Dictionary.Set(PdfName.Get("F"), PdfValue.Integer(flags)));

        using PdfDocument document = PdfDocument.Load(file);
        PdfForm.Open(document)!.Flatten();
        using PdfDocument flat = PdfDocument.Load(document.ToArray());

        Assert.Equal(drawn ? "secret" : string.Empty, flat.Pages[0].ExtractText().Trim());
        Assert.False(flat.Pages[0].Dictionary.ContainsKey(PdfName.Get("Annots")));
        Assert.Null(PdfForm.Open(flat));
    }

    [Fact]
    public void ALookMayLeaveOutWhatOnlyAPageNeeds()
    {
        // As the look of an annotation a stream needs no Subtype and may use the fonts of the form.
        byte[] file = Build("12.5", "12.5", form =>
        {
            PdfStream look = form["field"]!.Widgets[0].GetDictionary(PdfName.Get("AP"))!.GetStream(PdfName.Get("N"))!;
            PdfValue font = look.Dictionary.GetDictionary(PdfName.Get("Resources"))!.GetDictionary(PdfName.Get("Font"))![PdfName.Get("F1")];
            look.Dictionary.Remove(PdfName.Get("Subtype"));
            look.Dictionary.Remove(PdfName.Get("Resources"));
            form.Root.GetDictionary(PdfName.Get("DR"))!.GetDictionary(PdfName.Get("Font"))!.Set(PdfName.Get("F1"), font);
        });

        using PdfDocument document = PdfDocument.Load(file);
        PdfForm.Open(document)!.Flatten();
        using PdfDocument flat = PdfDocument.Load(document.ToArray());

        PdfDictionary drawn = flat.Pages[0].Resources.GetDictionary(PdfName.Get("XObject"))!;
        PdfStream only = drawn.GetStream(Assert.Single(drawn.Keys.ToArray()))!;
        Assert.Equal("Form", only.Dictionary.GetName(PdfName.Get("Subtype"))?.Value);
        Assert.Equal("Courier", only.Dictionary.GetDictionary(PdfName.Get("Resources"))!
            .GetDictionary(PdfName.Get("Font"))!.GetDictionary(PdfName.Get("F1"))!.GetName(PdfName.Get("BaseFont"))?.Value);
        Assert.Equal("12.5", flat.Pages[0].ExtractText().Trim());
    }

    private static string Flattened(string? value, string? look, Action<PdfForm>? change = null)
    {
        using PdfDocument document = PdfDocument.Load(Build(value, look));
        PdfForm form = PdfForm.Open(document)!;
        change?.Invoke(form);
        form.Flatten();

        using PdfDocument flat = PdfDocument.Load(document.ToArray());
        return flat.Pages[0].ExtractText().Trim();
    }

    /// <summary>A form as another program leaves it: a value, and a look of its own that may say something else.</summary>
    private static byte[] Build(string? value, string? look, Action<PdfForm>? change = null)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfForm form = PdfForm.OpenOrCreate(document);
        PdfFormField field = form.AddTextField(document.Pages.Add(), PdfRectangle.FromSize(60, 600, 200, 24), "field", value);
        PdfDictionary widget = field.Dictionary;

        if (look is null)
        {
            widget.Remove(PdfName.Get("AP"));
        }
        else
        {
            var font = new PdfDictionary();
            font.Set(PdfName.Get("Type"), PdfValue.Name("Font"));
            font.Set(PdfName.Get("Subtype"), PdfValue.Name("Type1"));
            font.Set(PdfName.Get("BaseFont"), PdfValue.Name("Courier"));
            var fonts = new PdfDictionary();
            fonts.Set(PdfName.Get("F1"), PdfValue.Reference(document.AddObject(PdfValue.Dictionary(font))));
            var resources = new PdfDictionary();
            resources.Set(PdfName.Get("Font"), PdfValue.Dictionary(fonts));

            PdfStream drawing = PdfStream.FromData(
                Encoding.ASCII.GetBytes(look.Length == 0 ? "/Tx BMC EMC" : $"BT /F1 12 Tf 2 6 Td ({look}) Tj ET"), compress: false);
            drawing.Dictionary.Set(PdfName.Get("Subtype"), PdfValue.Name("Form"));
            drawing.Dictionary.Set(PdfName.Get("BBox"), PdfValue.Array(PdfArray.OfNumbers(0, 0, 200, 24)));
            drawing.Dictionary.Set(PdfName.Get("Resources"), PdfValue.Dictionary(resources));

            var states = new PdfDictionary();
            states.Set(PdfName.Get("N"), PdfValue.Reference(document.AddObject(PdfValue.Stream(drawing))));
            widget.Set(PdfName.Get("AP"), PdfValue.Dictionary(states));
        }

        change?.Invoke(form);
        return document.ToArray(new PdfSaveOptions { Compress = false });
    }
}
