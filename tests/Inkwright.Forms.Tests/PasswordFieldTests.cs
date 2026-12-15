using System.Text;
using Inkwright.Annotations;
using Inkwright.Cos;
using Xunit;

namespace Inkwright.Forms.Tests;

public sealed class PasswordFieldTests
{
    [Fact]
    public void RefusesToPersistPasswordInput()
    {
        using var document = PdfDocument.Create();
        var field = Password(document);
        Assert.Throws<InvalidOperationException>(() => field.SetValue("SAMPLE-123"));
        Assert.Null(field.Value);
        field.SetValue(null);
        Assert.DoesNotContain("SAMPLE-123", Encoding.ASCII.GetString(document.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void DoesNotDisplayOrFlattenAnExistingPassword()
    {
        using var document = PdfDocument.Create();
        var field = Password(document);
        field.Dictionary["V"] = PdfValue.TextString("SAMPLE-123");
        Assert.Empty(field.DisplayValue);
        Assert.DoesNotContain("SAMPLE-123", field.ToString(), StringComparison.Ordinal);
        PdfForm.Open(document)!.Flatten();
        using var flat = PdfDocument.Load(document.ToArray());
        Assert.DoesNotContain("SAMPLE-123", flat.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void SkipsPasswordValuesDuringExchange()
    {
        using var document = PdfDocument.Create();
        var field = Password(document);
        var result = document.ImportXfdf("""
            <xfdf xmlns="http://ns.adobe.com/xfdf/"><fields>
            <field name="pin"><value>SAMPLE-123</value></field>
            </fields></xfdf>
            """);
        Assert.Equal(0, result.FieldsFilled);
        Assert.Single(result.Warnings);
        Assert.Null(field.Value);
        field.Dictionary["V"] = PdfValue.TextString("SAMPLE-123");
        Assert.DoesNotContain("SAMPLE-123", document.ExportXfdf(PdfExchangeContent.Fields), StringComparison.Ordinal);
        Assert.DoesNotContain("SAMPLE-123", Encoding.ASCII.GetString(document.ExportFdf(PdfExchangeContent.Fields)), StringComparison.Ordinal);
    }

    private static PdfFormField Password(PdfDocument document)
    {
        var field = PdfForm.OpenOrCreate(document).AddTextField(document.Pages.Add(), PdfRectangle.FromSize(30, 600, 300, 30), "pin");
        field.Dictionary["Ff"] = PdfValue.Integer(1 << 13);
        return field;
    }
}
