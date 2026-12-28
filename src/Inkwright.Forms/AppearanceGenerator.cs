using System.Globalization;
using System.Text;
using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Fonts;

namespace Inkwright.Forms;

/// <summary>
/// Draws what a field looks like. Viewers are supposed to build appearances from a field's default
/// appearance string, and many do not, so the library builds them itself: a filled form should look
/// filled everywhere, not only in the one reader that bothers.
/// </summary>
internal sealed class AppearanceGenerator(PdfForm form)
{
    private readonly PdfForm _form = form;
    private readonly List<PdfFont> _fallbacks = [];

    internal void Update(PdfFormField field, string? displayValue = null)
    {
        switch (field.Type)
        {
            case PdfFieldType.Text:
            case PdfFieldType.ComboBox:
            case PdfFieldType.ListBox:
                foreach (var (widget, owner) in field.WidgetEntries())
                {
                    BuildTextAppearance(field, widget, displayValue ?? field.DisplayValue);
                    _form.Document.MarkChanged(owner);
                }

                break;

            default:
                // Buttons already carry an appearance for each state; only the selected state changes.
                break;
        }
    }

    internal void FlattenPage(PdfPage page, IReadOnlyList<PdfFormField> fields)
    {
        if (page.Dictionary.GetArray(PdfName.Get("Annots")) is not { Count: > 0 } annotations)
            return;

        Dictionary<PdfDictionary, PdfFormField> widgets = [];
        foreach (PdfFormField field in fields)
        {
            foreach (PdfDictionary widget in field.Widgets)
                widgets.TryAdd(widget, field);
        }

        var keep = new PdfArray();
        using ContentCanvas canvas = ContentCanvas.ForPage(page);
        bool drewAnything = false;

        for (int i = 0; i < annotations.Count; i++)
        {
            PdfValue entry = annotations[i];
            PdfDictionary? annotation = annotations.Get(i).AsDictionary;

            if (annotation is null ||
                annotation.GetName(PdfName.Get("Subtype"))?.Value != "Widget" ||
                !widgets.TryGetValue(annotation, out PdfFormField? field))
            {
                keep.Add(entry);
                continue;
            }

            if (Stamp(canvas, field, annotation))
                drewAnything = true;
        }

        if (drewAnything)
            canvas.Commit();

        if (keep.Count == 0)
            page.Dictionary.Remove(PdfName.Get("Annots"));
        else
            page.Dictionary.Set(PdfName.Get("Annots"), PdfValue.Array(keep));

        page.MarkChanged();
    }

    private bool Stamp(ContentCanvas canvas, PdfFormField field, PdfDictionary annotation)
    {
        if (FindAppearance(field, annotation) is not { } appearance)
            return false;

        PdfRectangle rect = PdfRectangle.FromArray(annotation.GetArray(PdfName.Get("Rect")));
        if (rect.IsEmpty)
            return false;

        PdfRectangle box = PdfRectangle.FromArray(appearance.Dictionary.GetArray(PdfName.Get("BBox")));
        PdfMatrix matrix = PdfMatrix.FromArray(appearance.Dictionary.GetArray(PdfName.Get("Matrix")));

        // §12.5.5: the transformed bounding box is mapped onto the annotation rectangle.
        PdfRectangle transformed = box.IsEmpty ? rect : box.Transform(matrix);
        double scaleX = transformed.Width > 0 ? rect.Width / transformed.Width : 1;
        double scaleY = transformed.Height > 0 ? rect.Height / transformed.Height : 1;

        var placement = new PdfMatrix(
            scaleX, 0, 0, scaleY,
            rect.Left - (transformed.Left * scaleX),
            rect.Bottom - (transformed.Bottom * scaleY));

        PdfObjectId id = _form.Document.AddObject(PdfValue.Stream(appearance));

        canvas.Save();
        canvas.Transform(placement);
        canvas.DrawXObject(canvas.Resources.AddXObject(PdfValue.Reference(id)));
        canvas.Restore();
        return true;
    }

    /// <summary>
    /// The drawing of the state a widget is in. A state without a drawing shows nothing: many forms
    /// describe only the ticked look of a box, and an unticked one then has nothing to draw.
    /// </summary>
    private static PdfStream? FindAppearance(PdfFormField field, PdfDictionary annotation)
    {
        PdfValue normal = annotation.GetDictionary(PdfName.Get("AP"))?.Get(PdfName.Get("N")) ?? PdfValue.Null;

        if (normal.AsStream is { } stream)
            return stream;

        if (normal.AsDictionary is not { } states)
            return null;

        PdfName? state = annotation.GetName(PdfName.Get("AS"));
        if (state is null)
        {
            // Files without the required AS exist. A box then goes by the value of its field, and
            // anything that has no states to choose from shows the one drawing it brings.
            state = field.Type is PdfFieldType.CheckBox or PdfFieldType.RadioButton
                ? field.Inherited(PdfName.Get("V")).AsName
                : states.Count == 1 ? states.Keys[0] : null;
        }

        return state is null ? null : states.GetStream(state);
    }

    private void BuildTextAppearance(PdfFormField field, PdfDictionary widget, string text)
    {
        PdfRectangle rect = PdfRectangle.FromArray(widget.GetArray(PdfName.Get("Rect")));
        if (rect.IsEmpty)
            return;

        // A viewer with a scripting engine runs the field's format action before painting; one
        // without shows whatever the appearance stream holds, so the formatting is baked in here.
        DefaultAppearance appearance = ReadDefaultAppearance(field);
        text = text.Replace('\t', ' ').ReplaceLineEndings(field.IsMultiline ? "\n" : " ");
        string[] lines = text.Split('\n');
        var characters = text.EnumerateRunes().Where(r => r.Value != '\n').Select(r => r.Value).Distinct().ToArray();
        Dictionary<int, byte>? codes = _form.AppearanceFont is null
            ? SimpleCodes(appearance.Font, characters)
            : null;
        PdfFont? drawingFont = codes is null ? SelectFont(characters) : null;
        PdfDictionary resources = drawingFont is null
            ? EnsureResources(appearance)
            : FontResources(appearance.FontName, drawingFont);

        double padding = 2;
        double width = Math.Max(0, rect.Width - (padding * 2));
        double height = rect.Height;
        double size = appearance.Size;

        if (size <= 0)
        {
            // An automatic size fills the box, leaving room for ascenders and descenders.
            size = field.IsMultiline ? 11 : Math.Clamp(height * 0.66, 4, 24);
        }

        var content = new StringBuilder(256);
        content.Append("/Tx BMC\nq\n");
        content.Append(CultureInfo.InvariantCulture, $"{padding:0.###} {padding:0.###} {width:0.###} {Math.Max(0, height - (padding * 2)):0.###} re\nW\nn\n");
        content.Append("BT\n");
        content.Append(appearance.Operators).Append('\n');
        content.Append(CultureInfo.InvariantCulture, $"/{appearance.FontName} {size:0.###} Tf\n");

        double lineHeight = size * 1.2;

        double y = field.IsMultiline
            ? height - padding - size
            : ((height - size) / 2) + (size * 0.22);

        foreach (string line in lines)
        {
            byte[] encoded = drawingFont?.Encode(line) ?? line.EnumerateRunes().Select(r => codes![r.Value]).ToArray();
            double x = padding;
            if (!field.IsMultiline)
            {
                double textWidth = drawingFont?.Measure(line, size)
                    ?? (appearance.Font is { } font
                        ? encoded.Sum(code => font.GetWidth(code)) * size / 1000
                        : Standard14Font.Helvetica.Measure(line, FontEncoding.WinAnsi, size));
                long quadding = field.Inherited(PdfName.Get("Q")).AsInteger;
                x = quadding switch
                {
                    1 => Math.Max(padding, (rect.Width - textWidth) / 2),
                    2 => Math.Max(padding, rect.Width - textWidth - padding),
                    _ => padding,
                };
            }

            content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {x:0.###} {y:0.###} Tm\n");
            content.Append(Escape(encoded)).Append(" Tj\n");
            y -= lineHeight;
        }

        content.Append("ET\nQ\nEMC\n");

        var stream = PdfStream.FromData(Encoding.UTF8.GetBytes(content.ToString()), compress: false);
        stream.Dictionary.Set(PdfName.Get("Type"), PdfValue.Name("XObject"));
        stream.Dictionary.Set(PdfName.Get("Subtype"), PdfValue.Name("Form"));
        stream.Dictionary.Set(PdfName.Get("FormType"), PdfValue.Integer(1));
        stream.Dictionary.Set(PdfName.Get("BBox"), PdfValue.Array(PdfArray.OfNumbers(0, 0, rect.Width, rect.Height)));
        stream.Dictionary.Set(PdfName.Get("Resources"), PdfValue.Dictionary(resources));

        PdfObjectId id = _form.Document.AddObject(PdfValue.Stream(stream));

        var normal = new PdfDictionary(1);
        normal.Set(PdfName.Get("N"), PdfValue.Reference(id));
        widget.Set(PdfName.Get("AP"), PdfValue.Dictionary(normal));
    }

    // Text strings in /V use PDFDocEncoding or UTF-16. Tj instead needs actual font codes.
    private static Dictionary<int, byte>? SimpleCodes(LoadedFont? font, int[] characters)
    {
        if (font?.IsComposite == true)
            return null;

        var codes = new Dictionary<int, byte>();
        foreach (int value in characters)
        {
            string target = char.ConvertFromUtf32(value);
            if (value is >= 32 and < 127 && Text(value) == target)
            {
                codes.Add(value, (byte)value);
                continue;
            }

            int code = 0;
            while (code < 256 && Text(code) != target)
                code++;
            if (code == 256)
                return null;
            codes.Add(value, (byte)code);
        }

        return codes;

        string? Text(int code) => font is null ? FontEncoding.WinAnsi.GetText(code) : font.GetText((uint)code);
    }

    private PdfFont SelectFont(int[] characters)
    {
        if (_form.AppearanceFont is { } requested)
        {
            if (requested.Document != _form.Document)
                throw new InvalidOperationException("The appearance font belongs to another document.");
            foreach (int code in characters)
            {
                if (!requested.Supports(code))
                    throw new InvalidOperationException($"The appearance font lacks U+{code:X4}.");
            }

            return requested;
        }

        foreach (PdfFont font in _fallbacks)
        {
            if (characters.All(font.Supports))
                return font;
        }

        HashSet<string> tried = new(StringComparer.Ordinal);
        foreach (string family in FontFallback.AnyScript)
        {
            if (SystemFonts.Find(family) is not { } path || !tried.Add(path))
                continue;

            try
            {
                TrueTypeFont candidate = TrueTypeFont.Load(path);
                if (characters.All(code => candidate.GetGlyph(code) != 0))
                {
                    PdfFont embedded = _form.Document.Fonts.Embed(candidate);
                    _fallbacks.Add(embedded);
                    return embedded;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               InvalidDataException or ArgumentException or OverflowException)
            {
                // A missing or unreadable local font should not prevent trying the next family.
            }
        }

        throw new InvalidOperationException(
            "No available font covers this field. Set PdfForm.AppearanceFont to a font containing all required glyphs.");
    }

    private static PdfDictionary FontResources(string name, PdfFont font)
    {
        var fonts = new PdfDictionary(1);
        fonts.Set(PdfName.Get(name), font.Reference);
        var resources = new PdfDictionary(1);
        resources.Set(PdfName.Get("Font"), PdfValue.Dictionary(fonts));
        return resources;
    }

    private PdfDictionary EnsureResources(DefaultAppearance appearance)
    {
        PdfDictionary resources = _form.Root.GetDictionary(PdfName.Get("DR")) ?? CreateResources();
        PdfDictionary fonts = resources.GetDictionary(PdfName.Get("Font")) ?? CreateFonts(resources);

        if (!fonts.ContainsKey(PdfName.Get(appearance.FontName)))
        {
            fonts.Set(PdfName.Get(appearance.FontName), _form.Document.Fonts.Helvetica.Reference);
            if (resources["Font"].IsReference)
                _form.Document.MarkChanged(resources["Font"].AsReference);
            else if (_form.Root["DR"].IsReference)
                _form.Document.MarkChanged(_form.Root["DR"].AsReference);
            else
                _form.MarkChanged();
        }

        return resources;

        PdfDictionary CreateResources()
        {
            var created = new PdfDictionary(1);
            _form.Document.Attach(PdfValue.Dictionary(created));
            _form.Root.Set(PdfName.Get("DR"), PdfValue.Dictionary(created));
            return created;
        }

        PdfDictionary CreateFonts(PdfDictionary parent)
        {
            var created = new PdfDictionary(1);
            _form.Document.Attach(PdfValue.Dictionary(created));
            parent.Set(PdfName.Get("Font"), PdfValue.Dictionary(created));
            return created;
        }
    }

    private DefaultAppearance ReadDefaultAppearance(PdfFormField field)
    {
        string text = field.Inherited(PdfName.Get("DA")).AsTextString
                      ?? _form.Root.GetTextString(PdfName.Get("DA"))
                      ?? "0 g";

        string fontName = "Helv";
        double size = 0;
        var operators = new StringBuilder();

        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i] == "Tf" && i >= 2)
            {
                fontName = tokens[i - 2].TrimStart('/');
                _ = double.TryParse(tokens[i - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out size);
                continue;
            }

            // Everything that is not the font selection is colour and spacing state worth keeping.
            if (i + 1 < tokens.Length && tokens[i + 1] == "Tf")
                continue;

            if (i + 2 < tokens.Length && tokens[i + 2] == "Tf")
                continue;

            operators.Append(tokens[i]).Append(' ');
        }

        LoadedFont? font = null;
        if (_form.Root.GetDictionary(PdfName.Get("DR"))?.GetDictionary(PdfName.Get("Font"))
                ?.GetDictionary(PdfName.Get(fontName)) is { } dictionary)
        {
            font = LoadedFont.Read(dictionary);
        }

        return new DefaultAppearance(fontName, size, operators.ToString().Trim(), font);
    }

    private static string Escape(byte[] encoded)
    {
        if (encoded.Any(b => b is < 32 or > 126))
            return $"<{Convert.ToHexString(encoded)}>";

        var builder = new StringBuilder(encoded.Length + 2);
        builder.Append('(');
        foreach (byte b in encoded)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\')
                builder.Append('\\');
            builder.Append((char)b);
        }

        return builder.Append(')').ToString();
    }

    private readonly record struct DefaultAppearance(string FontName, double Size, string Operators, LoadedFont? Font);
}
