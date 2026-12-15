using Xunit;

namespace Inkwright.Tests;

public sealed class SaveFileTests
{
    private sealed class TemporaryFolder : IDisposable
    {
        public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory();

        public void Dispose() => Folder.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectedSaveLeavesTheOriginalIntact(bool incremental)
    {
        using var temp = new TemporaryFolder();
        DirectoryInfo folder = temp.Folder;
        string path = Path.Combine(folder.FullName, "original.pdf");
        using var original = PdfDocument.Create();
        original.Pages.Add();
        byte[] before = original.ToArray();
        File.WriteAllBytes(path, before);

        using var doc = PdfDocument.Create();
        if (incremental)
            Assert.Throws<InvalidOperationException>(() => doc.SaveIncremental(path));
        else
        {
            doc.ArchivalClaim = "PDF/A-2b";
            var options = new PdfSaveOptions { Encryption = new PdfEncryptionSettings() };
            Assert.Throws<InvalidOperationException>(() => doc.Save(path, options));
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(folder.GetFiles());
    }

    [Fact]
    public async Task ReplacesAnExistingFileOnlyOnSuccess()
    {
        using var temp = new TemporaryFolder();
        DirectoryInfo folder = temp.Folder;
        string path = Path.Combine(folder.FullName, "edited.pdf");
        using var d = PdfDocument.Create();
        d.Pages.Add();
        d.Save(path);
        byte[] original = File.ReadAllBytes(path);
        using var opened = PdfDocument.Load(path);
        opened.Pages.Add();
        opened.SaveIncremental(path);
        Assert.True(File.ReadAllBytes(path).AsSpan().StartsWith(original));
        using var edited = PdfDocument.Load(path);
        Assert.Equal(2, edited.Pages.Count);
        await d.SaveAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        using var last = PdfDocument.Load(path);
        Assert.Single(last.Pages);
        Assert.Single(folder.GetFiles());
    }
}
