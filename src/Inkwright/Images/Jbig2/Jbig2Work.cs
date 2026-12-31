namespace Inkwright.Images.Jbig2;

/// <summary>
/// How many pixels one image may still have decoded. Arithmetic coding has no natural end: a few
/// bytes can go on yielding pixels for ever, so a file of forty bytes may claim thousands of symbols
/// of sixteen million pixels each. Every bitmap a segment builds is paid for here before it is made.
/// </summary>
internal sealed class Jbig2Work
{
    /// <summary>
    /// What any image may spend, and what each byte of its data adds to that. A small picture can
    /// share the symbols of a whole scanned book, and those are decoded for it in full, so the size
    /// of the picture says nothing about them. Their data does: a scanned letter takes a byte for
    /// every few dozen pixels. Of the 142 images in the test corpora none spends more than a quarter
    /// of what it has.
    /// </summary>
    private const long Shared = 1024 * 1024;
    private const long SharedPerByte = 1024;

    /// <summary>The most that data can add up to, however long it is.</summary>
    private const long MostShared = 64L * 1024 * 1024;

    /// <summary>
    /// How many times over a page may be decoded beyond that: once for its regions, and again for
    /// refinements and grey levels. An empty page takes no data at all, so this is not tied to it.
    /// </summary>
    private const int Passes = 4;

    /// <summary>
    /// What reading a symbol, the place of a symbol or a group of them costs besides its pixels.
    /// Without it an image could go on for ever with symbols and groups that have no pixels.
    /// </summary>
    private const int Item = 64;

    private long _left;

    /// <param name="width">The width of the image.</param>
    /// <param name="height">Its height.</param>
    /// <param name="bytes">How long its data is, together with the segments it shares with others.</param>
    internal Jbig2Work(int width, int height, long bytes) =>
        _left = Math.Min(MostShared, Shared + (bytes * SharedPerByte)) + ((long)width * height * Passes);

    /// <summary>Pays for something that is read besides any pixels it has.</summary>
    /// <exception cref="NotSupportedException">The image asks for more than it may have.</exception>
    internal void TakeItem() => Take(Item, 1);

    /// <summary>Pays for a bitmap that is about to be decoded or drawn.</summary>
    /// <param name="width">Its width in pixels.</param>
    /// <param name="height">Its height in pixels.</param>
    /// <exception cref="NotSupportedException">The image asks for more than it may have.</exception>
    internal void Take(long width, long height)
    {
        // Divided rather than multiplied: a header may give two sizes whose product overflows.
        if (width > 0 && height > _left / width)
        {
            throw new NotSupportedException(
                "The JBIG2 image asks for far more pixels to be decoded than its size and its data can need.");
        }

        _left -= width * height;
    }
}
