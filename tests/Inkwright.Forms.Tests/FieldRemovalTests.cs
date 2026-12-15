using Inkwright.Cos;
using Xunit;

namespace Inkwright.Forms.Tests;

public sealed class FieldRemovalTests
{
    private static readonly PdfRectangle Area = PdfRectangle.FromSize(60, 700, 300, 30);

    [Theory]
    [InlineData("redact")]
    [InlineData("remove")]
    [InlineData("extract")]
    public void DropsOnlyTheExcludedFieldAndItsCalculationEntry(string operation)
    {
        using var source = PdfDocument.Create();
        var form = PdfForm.OpenOrCreate(source);
        var keep = form.AddTextField(source.Pages.Add(), Area, "group.keep", "ONE");
        var drop = form.AddTextField(source.Pages.Add(), Area, "group.drop", "SECOND-ONLY");
        var order = new PdfArray();
        order.Add(PdfValue.Reference(keep.Id));
        order.Add(PdfValue.Reference(drop.Id));
        source.Catalog.GetDictionary(PdfName.Get("AcroForm"))!.Set(PdfName.Get("CO"), PdfValue.Array(order));
        using var loaded = PdfDocument.Load(source.ToArray());
        if (operation == "redact")
            Assert.Equal(1, loaded.Pages[1].Redact(Area).AnnotationsRemoved);
        else if (operation == "remove")
            loaded.Pages.RemoveAt(1);

        using var selected = operation == "extract" ? loaded.ExtractPages(0) : null;
        byte[] bytes = (selected ?? loaded).ToArray(new PdfSaveOptions { RemoveUnusedObjects = true });
        using var result = PdfDocument.Load(bytes);
        var remaining = Assert.Single(PdfForm.Open(result)!);
        Assert.Equal("group.keep", remaining.FullName);
        Assert.Equal("ONE", remaining.Value);
        Assert.Single(result.Catalog.GetDictionary(PdfName.Get("AcroForm"))!.GetArray(PdfName.Get("CO"))!);
        if (operation == "extract")
            Assert.Equal(2, PdfForm.Open(loaded)!.Count);
    }

    [Fact]
    public void RefusesToRedactOnlyOneOfTwoWidgetsSharingAValue()
    {
        using var source = PdfDocument.Create();
        var first = source.Pages.Add();
        var second = source.Pages.Add();
        var field = PdfForm.OpenOrCreate(source).AddTextField(first, Area, "shared", "KEEP");
        var kids = new PdfArray();
        foreach (var page in source.Pages)
        {
            var widget = new PdfDictionary
            {
                ["Type"] = PdfValue.Name("Annot"),
                ["Subtype"] = PdfValue.Name("Widget"),
                ["Parent"] = PdfValue.Reference(field.Id),
                ["P"] = PdfValue.Reference(page.Id),
                ["Rect"] = field.Dictionary["Rect"],
                ["AP"] = field.Dictionary["AP"],
            };
            PdfValue reference = PdfValue.Reference(source.AddObject(PdfValue.Dictionary(widget)));
            kids.Add(reference);
            if (page == first)
                page.Annotations.RawArray[0] = reference;
            else
                second.Annotations.RawArray.Add(reference);
        }

        foreach (string key in new[] { "Type", "Subtype", "P", "F", "AP", "Rect" })
            field.Dictionary.Remove(PdfName.Get(key));
        field.Dictionary["Kids"] = PdfValue.Array(kids);

        using var loaded = PdfDocument.Load(source.ToArray());
        var pageOne = loaded.Pages[0];
        pageOne.Annotations.AddRedaction(Area);
        Assert.Throws<PdfRedactionException>(() => pageOne.ApplyRedactions());
        Assert.Equal(2, pageOne.Annotations.Count);
        Assert.Equal("KEEP", PdfForm.Open(loaded)!["shared"]!.Value);
        using var onlySecond = loaded.ExtractPages(1);
        using var result = PdfDocument.Load(onlySecond.ToArray());
        var retained = Assert.Single(PdfForm.Open(result)!);
        Assert.Equal("KEEP", retained.Value);
        Assert.Equal(result.Pages[0].Id, Assert.Single(retained.Widgets)["P"].AsReference);
    }

    [Fact]
    public void RedactingTheOnlyWidgetLeavesNoInteractiveValue()
    {
        using var document = PdfDocument.Create();
        var page = document.Pages.Add();
        PdfForm.OpenOrCreate(document).AddTextField(page, Area, "id", "SECOND-ONLY");
        page.Annotations.AddRedaction(Area);
        page.ApplyRedactions();
        using var result = PdfDocument.Load(document.ToArray(new PdfSaveOptions { RemoveUnusedObjects = true }));
        Assert.Empty(result.Pages[0].Annotations);
        Assert.True(PdfForm.Open(result) is null or { Count: 0 });
    }
}
