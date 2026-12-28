using Inkwright.Content;
using Xunit;

namespace Inkwright.Layout.Tests;

/// <summary>What a report does with content it cannot place: it says so instead of leaving it out.</summary>
public sealed class ReportLimitTests
{
    [Theory]
    [InlineData("header")]
    [InlineData("footer")]
    public void AHeaderNoPageCanHoldIsAnError(string which)
    {
        Report report = Report.Create().Page(page =>
        {
            page.Size(new PageSize(200, 300));
            page.Margin(20);
            (which == "header" ? page.Header() : page.Footer()).Height(400).Text("Letterhead");
            page.Content().Text("Body");
        });

        LayoutException exception = Assert.Throws<LayoutException>(report.ToArray);
        Assert.Contains($"The {which} does not fit on the page", exception.Message, StringComparison.Ordinal);
        Assert.NotNull(exception.ElementTrace);
    }

    [Fact]
    public void ATableHeaderNoPageCanHoldIsAnError()
    {
        Report report = Report.Create().Page(page =>
        {
            page.Size(new PageSize(200, 300));
            page.Margin(20);
            page.Content().Table(table =>
            {
                table.RelativeColumns(1);
                table.Header().Text(string.Join('\n', Enumerable.Range(1, 60)));
                table.Row().Text("Body");
            });
        });

        Assert.Throws<LayoutException>(report.ToArray);
    }

    [Fact]
    public void ASectionThatNeverEndsIsAnError()
    {
        Report report = Lines(20_001);

        LayoutException exception = Assert.Throws<LayoutException>(report.ToArray);
        Assert.Contains("20000 pages", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALongReportMayBeDividedIntoSections()
    {
        // The limit counts each section on its own, which is what the message advises.
        using PdfDocument document = Lines(1_000, 1_001).ToDocument();
        Assert.Equal(2_001, document.Pages.Count);
    }

    /// <summary>Sections of pages just high enough for one line.</summary>
    private static Report Lines(params int[] sections)
    {
        var report = Report.Create();
        foreach (int lines in sections)
        {
            report.Page(page =>
            {
                page.Size(new PageSize(60, 20));
                page.Margin(1);
                page.Content().Text(string.Join('\n', Enumerable.Range(1, lines)));
            });
        }

        return report;
    }
}
