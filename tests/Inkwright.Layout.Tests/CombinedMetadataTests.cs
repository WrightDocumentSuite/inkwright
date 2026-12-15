using System.Text;
using System.Xml.Linq;
using Inkwright.Cos;
using Inkwright.Fonts;
using Inkwright.Metadata;
using Xunit;

namespace Inkwright.Layout.Tests;

public sealed class CombinedMetadataTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreservesAllDeclarationsAcrossProfileOrderAndReapplication(bool archivalFirst)
    {
        string? path = SystemFonts.Find("Arial") ?? SystemFonts.Find("DejaVuSans");
        Assert.SkipWhen(path is null, "Needs an embeddable font.");
        using var document = PdfDocument.Create();
        var font = document.Fonts.Embed(path!);
        document.Info.Title = "Invoice";
        Report.Create().Page(page =>
        {
            page.Tagged("en");
            page.DefaultTextStyle(TextStyle.Default.Font(font));
            page.Content().Text("Invoice");
        }).Render(document);

        void Archive() => PdfAProfile.Apply(document, PdfAConformance.A3A, new PdfAOptions { Language = "en" });
        if (archivalFirst)
            Archive();
        document.Attachments.AddFacturX("<invoice/>"u8.ToArray());
        PdfUaProfile.Declare(document, PdfUaConformance.Ua1, "Invoice");
        if (!archivalFirst)
            Archive();

        CheckPacket(document);
        PdfUaProfile.Declare(document, PdfUaConformance.Ua1, "Invoice");
        using var reopened = PdfDocument.Load(document.ToArray());
        CheckPacket(reopened);
        Assert.Equal("<invoice/>"u8.ToArray(), reopened.Attachments.Read("factur-x.xml"));
    }

    [Fact]
    public void PreservesCustomMetadataAndEscapesInvoiceProperties()
    {
        using var document = PdfDocument.Create();
        document.Pages.Add();
        var metadata = new XmpMetadata();
        metadata.AddSchema("""<rdf:Description rdf:about="" xmlns:org="urn:sample:meta" org:ref="ABC"/>""");
        metadata.ApplyTo(document);
        document.Attachments.AddFacturX("<invoice/>"u8.ToArray(), "a&b.xml", "X & Y");
        var packet = Packet(document);
        Assert.Equal("ABC", packet.Descendants().Attributes(XName.Get("ref", "urn:sample:meta")).Single().Value);
        Assert.Equal("a&b.xml", packet.Descendants().Single(e => e.Name.LocalName == "DocumentFileName").Value);
    }

    private static void CheckPacket(PdfDocument document)
    {
        var packet = Packet(document);
        Assert.Equal("3", packet.Descendants(XName.Get("part", "http://www.aiim.org/pdfa/ns/id/")).Single().Value);
        Assert.Equal("1", packet.Descendants(XName.Get("part", "http://www.aiim.org/pdfua/ns/id/")).Single().Value);
        Assert.Equal("factur-x.xml", packet.Descendants().Single(e => e.Name.LocalName == "DocumentFileName").Value);
        Assert.Single(packet.Descendants(XName.Get("schemas", "http://www.aiim.org/pdfa/ns/extension/")));
        Assert.Equal(2, packet.Descendants(XName.Get("namespaceURI", "http://www.aiim.org/pdfa/ns/schema#")).Count());
    }

    private static XDocument Packet(PdfDocument document) => XDocument.Parse(
        Encoding.UTF8.GetString(document.Catalog.GetStream(PdfName.Get("Metadata"))!.Decode().Span));
}
