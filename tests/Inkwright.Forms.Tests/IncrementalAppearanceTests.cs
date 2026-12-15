using System.Text;
using Inkwright.Content;
using Inkwright.Cos;
using Xunit;

namespace Inkwright.Forms.Tests;

public sealed class IncrementalAppearanceTests
{
    [Fact]
    public void DoesNotReuseTheNumberOfAnUnindexedXrefStream()
    {
        const string header = "%PDF-1.6\n";
        const string catalog = "1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n";
        const string pages = "2 0 obj\n<</Type/Pages/Count 0/Kids []>>\nendobj\n";
        string body = header + catalog + pages;
        // The producer counted only the entries preceding the xref stream itself.
        byte[] file = [.. Encoding.ASCII.GetBytes(body +
            "3 0 obj\n<</Type/XRef/Size 3/W[1 1 1]/Root 1 0 R/Length 9>>\nstream\n"),
            0, 0, 255, 1, (byte)header.Length, 0, 1, (byte)(header.Length + catalog.Length), 0,
            .. Encoding.ASCII.GetBytes($"\nendstream\nendobj\nstartxref\n{body.Length}\n%%EOF\n")];
        using var document = PdfDocument.Load(file);
        Assert.True(document.Trailer["Info"].AsReference.Number > 3);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void WritesTheResourceDictionaryThatOwnsTheNewFont(bool indirectResources, bool indirectFonts)
    {
        using var source = PdfDocument.Create();
        var page = source.Pages.Add();
        using (var canvas = ContentCanvas.ForPage(page))
        {
            canvas.DrawText("Source", 60, 765, source.Fonts.Helvetica, 16);
            canvas.Commit();
        }
        var resources = page.Resources;
        if (indirectFonts)
            resources["Font"] = PdfValue.Reference(source.AddObject(resources["Font"]));
        if (indirectResources)
            page.Dictionary["Resources"] = PdfValue.Reference(source.AddObject(PdfValue.Dictionary(resources)));

        using var opened = PdfDocument.Load(source.ToArray());
        using (var canvas = ContentCanvas.ForPage(opened.Pages[0]))
        {
            canvas.DrawText("STAMP", 60, 680, opened.Fonts.HelveticaBold, 24);
            canvas.Commit();
        }

        using var result = PdfDocument.Load(opened.ToIncrementalArray());
        Assert.Contains("STAMP", result.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(2, result.Pages[0].Resources.GetDictionary(PdfName.Get("Font"))!.Count);
    }

    [Fact]
    public void ClearingAButtonAlsoClearsItsSeparateWidgetState()
    {
        using var source = PdfDocument.Create();
        var page = source.Pages.Add();
        var field = PdfForm.OpenOrCreate(source).AddCheckBox(page, PdfRectangle.FromSize(60, 700, 25, 25), "ok", true);
        var widget = new PdfDictionary();
        foreach (string key in new[] { "Type", "Subtype", "P", "F", "AP", "AS", "Rect" })
        {
            widget[key] = field.Dictionary[key];
            field.Dictionary.Remove(PdfName.Get(key));
        }
        widget["Parent"] = PdfValue.Reference(field.Id);
        var reference = PdfValue.Reference(source.AddObject(PdfValue.Dictionary(widget)));
        page.Annotations.RawArray[0] = reference;
        field.Dictionary["Kids"] = PdfValue.Array(new PdfArray(reference));

        using var opened = PdfDocument.Load(source.ToArray());
        PdfForm.Open(opened)!["ok"]!.SetValue(null);
        using var result = PdfDocument.Load(opened.ToIncrementalArray());
        var cleared = PdfForm.Open(result)!["ok"]!;
        Assert.False(cleared.IsChecked);
        Assert.Equal("Off", Assert.Single(cleared.Widgets).GetName(PdfName.Get("AS"))?.Value);
    }

    [Fact]
    public void WritesASeparateWidgetWhenTheValueChanges()
    {
        using var source = PdfDocument.Create();
        var page = source.Pages.Add();
        var field = PdfForm.OpenOrCreate(source).AddTextField(page, PdfRectangle.FromSize(60, 700, 300, 30), "sum", "100.00");
        var widget = new PdfDictionary();
        foreach (string key in new[] { "Type", "Subtype", "P", "F", "AP", "Rect" })
        {
            widget[key] = field.Dictionary[key];
            field.Dictionary.Remove(PdfName.Get(key));
        }
        widget["Parent"] = PdfValue.Reference(field.Id);
        var reference = PdfValue.Reference(source.AddObject(PdfValue.Dictionary(widget)));
        page.Annotations.RawArray[0] = reference;
        var kids = new PdfArray();
        kids.Add(reference);
        field.Dictionary["Kids"] = PdfValue.Array(kids);

        using var opened = PdfDocument.Load(source.ToArray());
        PdfForm.Open(opened)!.Set("sum", "900.00");
        using var result = PdfDocument.Load(opened.ToIncrementalArray());
        var updated = PdfForm.Open(result)!["sum"]!;
        Assert.Equal("900.00", updated.Value);
        var stream = Assert.Single(updated.Widgets).GetDictionary(PdfName.Get("AP"))!.GetStream(PdfName.Get("N"))!;
        Assert.Contains("(900.00)", Encoding.ASCII.GetString(stream.Decode().Span), StringComparison.Ordinal);
    }
}
