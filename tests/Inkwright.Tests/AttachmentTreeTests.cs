using Inkwright.Cos;
using Xunit;

namespace Inkwright.Tests;

public sealed class AttachmentTreeTests
{
    [Fact]
    public void ReadsAttachmentsInChildNodes()
    {
        using var document = PdfDocument.Load(Nested());
        Assert.Equal(["annex.txt", "z.txt"], document.Attachments.Names);
        Assert.Equal("one"u8.ToArray(), document.Attachments.Read("annex.txt"));
        Assert.Equal("two"u8.ToArray(), document.Attachments.Read("z.txt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EditsPreserveOtherLeavesAndAssociatedReferences(bool incremental)
    {
        using var document = PdfDocument.Load(Nested());
        var first = document.Catalog.GetArray(PdfNames.AF)![0];
        Assert.True(document.Attachments.Unlist(first));
        document.Attachments.Add("new.txt", "three"u8.ToArray());
        using var reopened = PdfDocument.Load(incremental ? document.ToIncrementalArray() : document.ToArray());
        var tree = reopened.Catalog.GetDictionary(PdfNames.Names)!.GetDictionary(PdfNames.EmbeddedFiles)!;
        Assert.False(tree.ContainsKey(PdfNames.Kids) && tree.ContainsKey(PdfNames.Names));
        Assert.Equal(["new.txt", "z.txt"], reopened.Attachments.Names);
        Assert.Null(reopened.Attachments.Read("annex.txt"));
        Assert.Equal("three"u8.ToArray(), reopened.Attachments.Read("new.txt"));
        Assert.Equal("two"u8.ToArray(), reopened.Attachments.Read("z.txt"));
        var associated = reopened.Catalog.GetArray(PdfNames.AF)!;
        Assert.Equal(2, associated.Count);
        foreach (var (_, spec) in PdfNameTree.EnumerateRaw(tree))
        {
            Assert.True(spec.IsReference);
            Assert.Contains(spec, associated);
        }
    }

    private static byte[] Nested()
    {
        using var document = PdfDocument.Create();
        document.Pages.Add();
        var kids = new PdfArray();
        foreach (var (name, data) in new[] { ("annex.txt", "one"u8.ToArray()), ("z.txt", "two"u8.ToArray()) })
        {
            var reference = document.Attachments.Add(name, data);
            var leaf = PdfNameTree.Build([(name, reference)]);
            var key = PdfValue.TextString(name);
            leaf["Limits"] = PdfValue.Array(new PdfArray(key, key));
            kids.Add(PdfValue.Reference(document.AddObject(PdfValue.Dictionary(leaf))));
        }

        var names = document.Catalog.GetDictionary(PdfNames.Names)!;
        var tree = new PdfDictionary { ["Kids"] = PdfValue.Array(kids) };
        names["EmbeddedFiles"] = PdfValue.Reference(document.AddObject(PdfValue.Dictionary(tree)));
        document.Catalog["Names"] = PdfValue.Reference(document.AddObject(PdfValue.Dictionary(names)));
        document.Catalog["AF"] = PdfValue.Reference(document.AddObject(document.Catalog["AF"]));
        return document.ToArray();
    }
}
