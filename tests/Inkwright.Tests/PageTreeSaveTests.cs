using System.Text;
using Inkwright.Cos;
using Xunit;

namespace Inkwright.Tests;

/// <summary>
/// What saving does to the page tree of a file. A tree that still describes the document stays as it
/// is; one that no longer does is replaced, and then no page may change its look because of it.
/// </summary>
public sealed class PageTreeSaveTests
{
    private const string Handed = "/MediaBox [0 0 400 600] /CropBox [10 10 200 300] /Rotate 90 /Resources <<>>";

    private static readonly PdfSaveOptions Flat = new() { UseObjectStreams = false, Compress = false };

    [Fact]
    public void AnUpdateOfTheTitleLeavesThePagesOfANestedTreeAlone()
    {
        byte[] file = Nested(Handed);
        using PdfDocument document = PdfDocument.Load(file);
        document.Info.Title = "Annual report";
        byte[] updated = document.ToIncrementalArray(Flat);

        AssertWritesNoPages(file, updated);
        AssertPages(updated, [Turned, Turned, Turned, Turned]);
    }

    [Fact]
    public void AFullSaveBeforeAnUpdateDoesNotMakeTheUpdateLarger()
    {
        byte[] file = Nested(Handed);
        using PdfDocument document = PdfDocument.Load(file);
        AssertPages(document.ToArray(), [Turned, Turned, Turned, Turned]);

        AssertWritesNoPages(file, document.ToIncrementalArray(Flat));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAddedPageTakesNothingFromTheOldRoot(bool nested)
    {
        foreach (bool incremental in new[] { true, false })
        {
            using PdfDocument document = PdfDocument.Load(nested ? Nested(Handed) : OneLevel(Handed));
            document.Pages.Insert(1, new PageSize(300, 500));
            byte[] saved = incremental ? document.ToIncrementalArray(Flat) : document.ToArray(Flat);

            var added = new PdfRectangle(0, 0, 300, 500);
            AssertPages(saved, [Turned, (0, added, added), Turned, Turned, Turned]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAttributeTakenFromAPageDoesNotComeBackFromAbove(bool nested)
    {
        foreach (bool incremental in new[] { true, false })
        {
            using PdfDocument document = PdfDocument.Load(nested ? Nested(Handed) : OneLevel(Handed));
            document.Pages[2].Dictionary.Remove(PdfNames.Rotate);
            document.Pages[2].MarkChanged();
            byte[] saved = incremental ? document.ToIncrementalArray(Flat) : document.ToArray(Flat);

            AssertPages(saved, [Turned, Turned, Turned with { Rotation = 0 }, Turned]);
        }
    }

    [Fact]
    public void PagesInAnotherOrderAreWrittenInThatOrder()
    {
        byte[] file = Nested("/MediaBox [0 0 400 600] /Resources <<>>");
        using PdfDocument document = PdfDocument.Load(file);
        int[] order = [.. document.Pages.Select(page => page.Id.Number)];

        document.Pages.Move(0, 3);
        Assert.Equal([order[1], order[2], order[3], order[0]], Numbers(document.ToIncrementalArray(Flat)));

        // Back in the first order, but the tree was rebuilt by the save in between.
        document.Pages.Move(3, 0);
        Assert.Equal(order, Numbers(document.ToIncrementalArray(Flat)));
        Assert.Equal(order, Numbers(document.ToArray(Flat)));

        document.Pages.RemoveAt(3);
        Assert.Equal(order[..3], Numbers(document.ToIncrementalArray(Flat)));
    }

    [Theory]
    [InlineData("/Count 4", "/Count 7")]
    [InlineData("/Type /Pages /Parent 2 0 R /Kids [5", "/Type /Pages /Parent 3 0 R /Kids [5")]
    [InlineData("/Kids [3 0 R 4 0 R]", "/Kids [3 0 R 4 0 R 3 0 R]")]
    [InlineData("/Kids [3 0 R 4 0 R]", "/Kids [3 0 R 4 0 R 99 0 R]")]
    public void ADamagedTreeIsStillRepaired(string sound, string damaged)
    {
        string text = Encoding.Latin1.GetString(Nested(Handed));
        Assert.Contains(sound, text, StringComparison.Ordinal);
        byte[] file = Build([.. Objects(Handed).Select(body => body.Replace(sound, damaged, StringComparison.Ordinal))]);

        using PdfDocument document = PdfDocument.Load(file);
        foreach (byte[] saved in new[] { document.ToArray(Flat), document.ToIncrementalArray(Flat) })
        {
            using PdfDocument repaired = PdfDocument.Load(saved, new IO.PdfReadOptions { Recover = false });
            Assert.Equal(4, repaired.Pages.Count);
        }
    }

    private static (int Rotation, PdfRectangle Media, PdfRectangle Crop) Turned =>
        (90, new PdfRectangle(0, 0, 400, 600), new PdfRectangle(10, 10, 200, 300));

    /// <summary>The catalog may be written again and names the page tree; nothing else about pages may be.</summary>
    private static void AssertWritesNoPages(byte[] file, byte[] updated)
    {
        string update = Encoding.Latin1.GetString(updated, file.Length, updated.Length - file.Length);
        Assert.DoesNotContain("/Page", update.Replace("/Pages 2 0 R", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static void AssertPages(byte[] file, IEnumerable<(int Rotation, PdfRectangle Media, PdfRectangle Crop)> expected)
    {
        using PdfDocument document = PdfDocument.Load(file, new IO.PdfReadOptions { Recover = false });
        Assert.Equal(expected, document.Pages.Select(page => (page.Rotation, page.MediaBox, page.CropBox)));
    }

    private static int[] Numbers(byte[] file)
    {
        using PdfDocument document = PdfDocument.Load(file, new IO.PdfReadOptions { Recover = false });
        return [.. document.Pages.Select(page => page.Id.Number)];
    }

    /// <summary>Four pages under two nodes, which hand down what the root states.</summary>
    private static byte[] Nested(string attributes) => Build(Objects(attributes));

    private static string[] Objects(string attributes) =>
    [
        "<< /Type /Catalog /Pages 2 0 R /Version /1.7 >>",
        $"<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 4 {attributes} >>",
        "<< /Type /Pages /Parent 2 0 R /Kids [5 0 R 6 0 R] /Count 2 >>",
        "<< /Type /Pages /Parent 2 0 R /Kids [7 0 R 8 0 R] /Count 2 >>",
        "<< /Type /Page /Parent 3 0 R >>",
        "<< /Type /Page /Parent 3 0 R >>",
        "<< /Type /Page /Parent 4 0 R >>",
        "<< /Type /Page /Parent 4 0 R >>",
    ];

    private static byte[] OneLevel(string attributes) => Build(
    [
        "<< /Type /Catalog /Pages 2 0 R /Version /1.7 >>",
        $"<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R 6 0 R] /Count 4 {attributes} >>",
        "<< /Type /Page /Parent 2 0 R >>",
        "<< /Type /Page /Parent 2 0 R >>",
        "<< /Type /Page /Parent 2 0 R >>",
        "<< /Type /Page /Parent 2 0 R >>",
    ]);

    private static byte[] Build(string[] objects) => MinimalPdf.Build(
        "%PDF-1.7\n" + string.Concat(objects.Select((body, index) => $"{index + 1} 0 obj\n{body}\nendobj\n")));
}
