using Inkwright.Cos;
using Inkwright.Diagnostics;
using Inkwright.Text;

namespace Inkwright.Forms;

/// <summary>Reads what the drawing of a field says and compares it with what the field holds.</summary>
internal static class FieldLook
{
    /// <summary>
    /// Whether the look a widget brings is the one to keep. A viewer shows it whatever the value is,
    /// and it can differ on purpose: a script formats the number, a label stands for a code. So it
    /// stays unless there is a reason to draw another: the value was changed since, the form asks
    /// for new looks, or there is a value and the look shows nothing.
    /// </summary>
    internal static bool IsCurrent(PdfForm form, PdfFormField field, PdfDictionary widget)
    {
        // What a password field shows is never the look it came with.
        if (field.IsPassword || field.Value != field.DrawnValue ||
            widget.GetDictionary(PdfName.Get("AP"))?.GetStream(PdfName.Get("N")) is not { } look)
        {
            return false;
        }

        if (!form.NeedAppearances)
            return string.IsNullOrEmpty(field.DisplayValue) || Read(form.Document, look) is not "";

        // A value can also be kept as rich text only, which this library does not draw. A list shows
        // its options whatever is chosen, so its look cannot tell that it is out of date.
        return field.Type != PdfFieldType.ListBox &&
            ((field.Value is null && field.Dictionary.ContainsKey(PdfName.Get("RV"))) ||
             (Read(form.Document, look) is { } shown && ShowsValueOf(field, shown)));
    }

    /// <summary>The characters a look shows, without the space between them, or nothing when it cannot be read.</summary>
    internal static string? Read(PdfDocument document, PdfStream look)
    {
        try
        {
            return Squeeze(TextExtractor.ExtractFormText(document, look));
        }
        catch (Exception exception) when (exception is PdfFormatException or PdfResourceLimitException
            or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Whether these characters are the value of a field, as it is stored or as it is shown.</summary>
    internal static bool ShowsValueOf(PdfFormField field, string shown) =>
        shown == Squeeze(field.DisplayValue) || shown == Squeeze(field.Value);

    /// <summary>Whether these characters are some of the options of a list, one after another.</summary>
    internal static bool ShowsOptionsOf(PdfFormField field, string shown) =>
        Squeeze(string.Concat(field.Options)).Contains(shown, StringComparison.Ordinal);

    private static string Squeeze(string? text) =>
        string.Concat((text ?? string.Empty).Where(character => !char.IsWhiteSpace(character)));
}
