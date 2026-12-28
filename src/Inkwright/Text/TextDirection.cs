namespace Inkwright.Text;

/// <summary>
/// Letters whose baselines run the same way, with the places they would take if the page were turned
/// until they read from left to right. What looks for lines, gaps and columns works on those places
/// and needs to know nothing about angles.
/// </summary>
internal sealed class TextDirection
{
    /// <summary>
    /// How far two baselines may differ, in degrees, and still run the same way. The recognised text
    /// under a scan leans with the paper, a little differently on each line.
    /// </summary>
    private const double Tolerance = 5;

    private readonly double _angle;
    private readonly bool _mirrored;
    private readonly PdfMatrix _turn;

    private TextDirection(double angle, bool mirrored)
    {
        _angle = angle;
        _mirrored = mirrored;

        (double sin, double cos) = Math.SinCos(double.DegreesToRadians(angle));
        double rise = mirrored ? -1 : 1;
        _turn = new PdfMatrix(cos, -sin * rise, sin, cos * rise, 0, 0);
    }

    /// <summary>The letters as they stand on the page, in the order they were painted.</summary>
    internal List<PdfLetter> Letters { get; } = [];

    /// <summary>The same letters, one for one, where they would stand on the turned page.</summary>
    internal List<PdfLetter> Upright { get; } = [];

    /// <summary>
    /// Sorts letters by the way they run: the direction most of them share comes first, the others
    /// follow in the order they were painted.
    /// </summary>
    /// <param name="letters">The letters of a page, or some of them.</param>
    internal static List<TextDirection> Split(IReadOnlyList<PdfLetter> letters)
    {
        List<TextDirection> directions = [];
        TextDirection? current = null;

        foreach (PdfLetter letter in letters)
        {
            if (current?.Matches(letter) != true)
            {
                current = directions.Find(direction => direction.Matches(letter));
                if (current is null)
                {
                    // Close to an axis the axis is meant, and upright text stays exactly where it is.
                    // A reflection is no reason to read the lines of a page from the bottom up.
                    double axis = Math.Round(letter.Angle / 90) * 90;
                    double angle = Math.Abs(letter.Angle - axis) <= Tolerance ? axis : letter.Angle;
                    current = new TextDirection(angle, letter.IsMirrored && angle != 0);
                    directions.Add(current);
                }
            }

            current.Letters.Add(letter);
            current.Upright.Add(letter.IsUpright
                ? letter
                : letter with { Origin = current.Turn(letter.Origin), Angle = 0, IsMirrored = false });
        }

        if (directions.Count > 1 && directions.MaxBy(direction => direction.Letters.Count) is { } main)
        {
            directions.Remove(main);
            directions.Insert(0, main);
        }

        return directions;
    }

    /// <summary>The upright box around an area of the page once the page is turned.</summary>
    internal PdfRectangle Turn(PdfRectangle area) => _angle == 0 ? area : area.Transform(_turn);

    private PdfPoint Turn(PdfPoint point) => _angle == 0 ? point : _turn.Transform(point);

    private bool Matches(PdfLetter letter) =>
        Math.Abs(Math.IEEERemainder(letter.Angle - _angle, 360)) <= Tolerance &&
        (_angle == 0 || letter.IsMirrored == _mirrored);
}
