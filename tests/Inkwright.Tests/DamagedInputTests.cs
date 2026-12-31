using Inkwright.Cos;
using Inkwright.Filters;
using Inkwright.Fonts;
using Inkwright.Fonts.Cff;
using Inkwright.Images;
using Inkwright.Images.Jbig2;
using Inkwright.Security;
using Xunit;

namespace Inkwright.Tests;

/// <summary>
/// Damaged input the fuzzer found, reduced to the part that mattered. Each of these ended in an
/// exception no caller expects: an index out of range, an overflow, an error of the compression
/// library. A document may be refused or read in part, but only in the ways the library documents.
/// </summary>
public class DamagedInputTests
{
    [Fact]
    public void ADeflatedStreamThatAsksForAPresetDictionaryIsOnlyDamaged()
    {
        // The second byte says that the data needs a dictionary agreed on beforehand. There is no
        // such thing in PDF, and the framework reports it unlike any other damage.
        byte[] data = [0x78, 0xBB, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06];

        Assert.Null(Record.Exception(() => FlateFilter.Decode(data)));
    }

    [Fact]
    public void AJpegThatClaimsMorePixelsThanMemoryHoldsIsRefused()
    {
        // A frame of 65,535 by 65,535 pixels in three components, a scan header and no scan.
        byte[] data =
        [
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0x03,
            0x01, 0x11, 0x00, 0x02, 0x11, 0x00, 0x03, 0x11, 0x00,
            0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x00, 0x3F, 0x00,
            0xFF, 0xD9,
        ];

        NotSupportedException error = Assert.Throws<NotSupportedException>(() => JpegDecoder.Decode(data, null));
        Assert.Contains("too large", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyNameIsNoPredefinedCMap() => Assert.Null(CMap.Predefined(string.Empty));

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void AKeyLengthNoOldRevisionCanHaveDoesNotStopTheReader(int revision)
    {
        // Up to revision 4 the key comes from an MD5 hash of sixteen bytes; the file asks for 32.
        var encrypt = new PdfDictionary
        {
            [PdfNames.Filter] = PdfValue.Name(PdfName.Get("Standard")),
            [PdfNames.V] = PdfValue.Integer(revision == 3 ? 2 : 4),
            [PdfNames.R] = PdfValue.Integer(revision),
            [PdfNames.Length] = PdfValue.Integer(256),
            [PdfNames.O] = PdfValue.String(new byte[32]),
            [PdfNames.U] = PdfValue.String(new byte[32]),
        };

        Assert.False(StandardSecurityHandler.TryOpen(encrypt, [], "", out _, out string? failure));
        Assert.Contains("password", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void AFontWhosePrivatePartIsLongerThanAnyNumberIsStillCutDown()
    {
        // The dictionary gives a private part whose start and length add up to more than an integer.
        CffFont? font = CffFont.Read(Convert.FromHexString(
            "0100040400010101022c000101014101010000f395110000051e0000101b00010101020102410000f39512000000000001" +
            "000101022c00000000000101010102fc140c010241000100100101012c000000000000"));

        Assert.NotNull(font);
        Assert.Null(Record.Exception(() => CffSubsetter.Subset(font, [0], out _)));
    }

    [Fact]
    public void ASymbolBitmapOfNegativeSizeTakesNoData()
    {
        byte[] stream = Convert.FromHexString("a4a400010000000000003000010000001300000001ef7fff");

        Exception? error = Record.Exception(
            () => Jbig2Decoder.Decode(stream, ReadOnlyMemory<byte>.Empty, width: 3, height: 165));

        Assert.True(error is null or NotSupportedException, error?.ToString());
    }
}
