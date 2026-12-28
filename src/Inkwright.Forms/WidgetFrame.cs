using System.Globalization;
using System.Text;
using Inkwright.Cos;

namespace Inkwright.Forms;

/// <summary>
/// The background and the border a widget asks for in its appearance characteristics (§12.5.6.19).
/// They are part of its drawing, so a drawing made for a new value has to bring them again.
/// </summary>
internal readonly record struct WidgetFrame(string? Background, string? Border, double Width, string Style, string Dash)
{
    internal static WidgetFrame Read(PdfDictionary widget, PdfDictionary? characteristics)
    {
        PdfDictionary? style = widget.GetDictionary(PdfName.Get("BS"));
        PdfArray? old = widget.GetArray(PdfName.Get("Border"));

        double width = style?.Get(PdfName.Get("W")) is { IsNumber: true } given ? given.AsNumber
            : style is null && old is { Count: >= 3 } ? old.GetNumber(2)
            : 1;

        PdfArray? dash = style?.GetArray(PdfName.Get("D"));
        return new WidgetFrame(
            Color(characteristics?.GetArray(PdfName.Get("BG")), stroking: false),
            width > 0 ? Color(characteristics?.GetArray(PdfName.Get("BC")), stroking: true) : null,
            width,
            style?.GetName(PdfName.Get("S"))?.Value ?? "S",
            dash is { Count: > 0 }
                ? string.Join(' ', Enumerable.Range(0, dash.Count).Select(index => Number(dash.GetNumber(index))))
                : "3");
    }

    /// <summary>Draws the frame, and the lines between the cells of a comb field.</summary>
    internal void Draw(StringBuilder content, double width, double height, int cells)
    {
        if (Background is not null)
            content.Append(CultureInfo.InvariantCulture, $"q\n{Background}\n0 0 {width:0.###} {height:0.###} re\nf\nQ\n");

        if (Border is null)
            return;

        content.Append(CultureInfo.InvariantCulture, $"q\n{Border}\n{Width:0.###} w\n");
        if (Style == "D")
            content.Append(CultureInfo.InvariantCulture, $"[{Dash}] 0 d\n");

        double half = Width / 2;
        if (Style == "U")
            content.Append(CultureInfo.InvariantCulture, $"0 {half:0.###} m\n{width:0.###} {half:0.###} l\n");
        else
            content.Append(CultureInfo.InvariantCulture, $"{half:0.###} {half:0.###} {Math.Max(0, width - Width):0.###} {Math.Max(0, height - Width):0.###} re\n");

        for (int i = 1; i < cells; i++)
        {
            double x = width * i / cells;
            content.Append(CultureInfo.InvariantCulture, $"{x:0.###} 0 m\n{x:0.###} {height:0.###} l\n");
        }

        content.Append("S\nQ\n");
    }

    private static string? Color(PdfArray? components, bool stroking)
    {
        string? name = components?.Count switch
        {
            1 => stroking ? "G" : "g",
            3 => stroking ? "RG" : "rg",
            4 => stroking ? "K" : "k",
            _ => null,
        };

        return name is null
            ? null
            : string.Join(' ', Enumerable.Range(0, components!.Count).Select(index => Number(components.GetNumber(index)))) + " " + name;
    }

    private static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
