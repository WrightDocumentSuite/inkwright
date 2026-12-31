namespace Inkwright.Images.Jbig2;

/// <summary>
/// The neighbourhood a pixel is predicted from, kept as it moves along a row. A template is a few
/// runs of pixels side by side, so one step to the right shifts every run by one bit and only the
/// pixel at the right end of each run has to be read: three reads instead of sixteen.
/// </summary>
/// <remarks>
/// A file may point an adaptive pixel at the pixel being decoded or beyond it, where the bitmap is
/// still empty. Such a pixel is always read itself: what was read there a step earlier is out of date
/// by the time the window has moved past it.
/// </remarks>
internal readonly struct Jbig2Window
{
    private readonly (int X, int Y)[] _offsets;
    private readonly (int X, int Y, int Bit)[] _ends;
    private readonly int _kept;

    /// <param name="offsets">
    /// The pixels of the template relative to the one being decoded, the first in the highest bit.
    /// </param>
    internal Jbig2Window((int X, int Y)[] offsets)
    {
        _offsets = offsets;
        var ends = new List<(int X, int Y, int Bit)>();

        for (int i = 0; i < offsets.Length; i++)
        {
            (int x, int y) = offsets[i];
            if (i + 1 == offsets.Length || offsets[i + 1] != (x + 1, y) || (y == 0 && x + 1 >= 0))
                ends.Add((x, y, offsets.Length - 1 - i));
        }

        _ends = [.. ends];
        _kept = (1 << offsets.Length) - 1;
        foreach ((int _, int _, int bit) in _ends)
            _kept &= ~(1 << bit);
    }

    /// <summary>The window one step to the left of a row's first pixel.</summary>
    /// <param name="bitmap">The bitmap it looks at.</param>
    /// <param name="y">The row.</param>
    /// <param name="first">Where the first pixel is, in the bitmap's own columns.</param>
    internal int Before(Jbig2Bitmap bitmap, int y, int first = 0)
    {
        int context = 0;
        foreach ((int dx, int dy) in _offsets)
            context = (context << 1) | bitmap[first - 1 + dx, y + dy];

        return context;
    }

    /// <summary>The window one step further to the right.</summary>
    /// <param name="bitmap">The bitmap it looks at.</param>
    /// <param name="context">The window at the pixel before.</param>
    /// <param name="x">The column it moves to.</param>
    /// <param name="y">The row.</param>
    internal int Next(Jbig2Bitmap bitmap, int context, int x, int y)
    {
        context = (context << 1) & _kept;
        foreach ((int dx, int dy, int bit) in _ends)
            context |= bitmap[x + dx, y + dy] << bit;

        return context;
    }
}
