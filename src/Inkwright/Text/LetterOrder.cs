namespace Inkwright.Text;

/// <summary>Puts the letters of a line in the order they are read.</summary>
internal static class LetterOrder
{
    /// <summary>
    /// The letters from left to right. Letters at the same place keep the order they came in, which
    /// <see cref="List{T}.Sort()"/> does not promise: an accent or the joiner inside an emoji takes
    /// no room, so the letter after it starts where it does.
    /// </summary>
    /// <param name="letters">The letters of one line.</param>
    internal static List<PdfLetter> LeftToRight(IEnumerable<PdfLetter> letters) =>
        [.. letters.OrderBy(letter => letter.Origin.X)];
}
