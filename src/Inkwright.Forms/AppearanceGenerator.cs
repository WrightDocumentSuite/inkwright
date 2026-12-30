using System.Globalization;
using System.Text;
using Inkwright.Annotations;
using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Diagnostics;
using Inkwright.Fonts;
using Inkwright.Syntax;

namespace Inkwright.Forms;

/// <summary>
/// Draws what a field looks like. Viewers are supposed to build appearances from a field's default
/// appearance string, and many do not, so the library builds them itself: a filled form should look
/// filled everywhere, not only in the one reader that bothers.
/// </summary>
internal sealed class AppearanceGenerator(PdfForm form)
{
    private const double Padding = 2;
    private const double LineHeight = 1.2;
    private const double SmallestSize = 4;
    private const double LargestMultilineSize = 11;
    private const double ListSize = 12;

    /// <summary>The colour behind a selected option, the one viewers commonly use.</summary>
    private const string Selection = "0.6 0.757 0.855 rg";

    private readonly PdfForm _form = form;
    private readonly List<PdfFont> _fallbacks = [];

    /// <summary>Draws a field for the value it has, or for one it is about to get.</summary>
    /// <param name="field">The field.</param>
    /// <param name="displayValue">The new value as it is shown.</param>
    /// <param name="selected">The new value as it is stored, for a list.</param>
    internal void Update(PdfFormField field, string? displayValue = null, IReadOnlyList<string>? selected = null)
    {
        switch (field.Type)
        {
            case PdfFieldType.Text:
            case PdfFieldType.ComboBox:
            case PdfFieldType.ListBox:
                foreach (var (widget, owner) in field.WidgetEntries())
                {
                    Draw(field, widget, displayValue ?? field.DisplayValue, selected ?? field.SelectedValues);
                    _form.Document.MarkChanged(owner);
                }

                break;

            default:
                // Buttons already carry an appearance for each state; only the selected state changes.
                break;
        }
    }

    /// <summary>
    /// Draws a field again only where its look no longer says what the field holds. The look that
    /// came with a form has details that a new one would lose: its font, its spacing, its ornaments.
    /// </summary>
    internal void Refresh(PdfFormField field)
    {
        if (field.Type is not (PdfFieldType.Text or PdfFieldType.ComboBox or PdfFieldType.ListBox))
            return;

        foreach (var (widget, owner) in field.WidgetEntries())
        {
            if (IsHidden(widget) || FieldLook.IsCurrent(_form, field, widget))
                continue;

            Draw(field, widget, field.DisplayValue, field.SelectedValues);
            _form.Document.MarkChanged(owner);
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

            if (!IsHidden(annotation) && Stamp(canvas, field, annotation))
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

    /// <summary>Whether a viewer keeps the widget off the screen (§12.5.3, <c>Hidden</c> and <c>NoView</c>).</summary>
    private static bool IsHidden(PdfDictionary widget) =>
        ((PdfAnnotationFlags)widget.GetInteger(PdfName.Get("F")) & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0;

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

        // As the look of an annotation a stream is a form without saying so, and may use the fonts of
        // the interactive form. On the page neither holds.
        appearance.Dictionary.Set(PdfName.Get("Subtype"), PdfValue.Name("Form"));
        BringFonts(appearance);
        PdfObjectId id = _form.Document.AddObject(PdfValue.Stream(appearance));

        canvas.Save();
        canvas.Transform(placement);
        canvas.DrawXObject(canvas.Resources.AddXObject(PdfValue.Reference(id)));
        canvas.Restore();
        return true;
    }

    /// <summary>Gives a look the fonts it names but takes from the default resources of the form.</summary>
    private void BringFonts(PdfStream appearance)
    {
        if (_form.Root.GetDictionary(PdfName.Get("DR"))?.GetDictionary(PdfName.Get("Font")) is not { } shared)
            return;

        PdfDictionary? resources = appearance.Dictionary.GetDictionary(PdfName.Get("Resources"));
        PdfDictionary? own = resources?.GetDictionary(PdfName.Get("Font"));
        PdfName[] missing = [.. FontsNamedIn(appearance)
            .Where(name => own?.ContainsKey(name) != true && shared.ContainsKey(name)).Distinct()];

        if (missing.Length == 0)
            return;

        // Other looks may share these dictionaries, so the additions go into copies.
        PdfDictionary fonts = Copy(own);
        foreach (PdfName name in missing)
            fonts.Set(name, shared[name]);

        PdfDictionary completed = Copy(resources);
        completed.Set(PdfName.Get("Font"), PdfValue.Dictionary(fonts));
        appearance.Dictionary.Set(PdfName.Get("Resources"), PdfValue.Dictionary(completed));

        static PdfDictionary Copy(PdfDictionary? source)
        {
            var copy = new PdfDictionary();
            foreach (KeyValuePair<PdfName, PdfValue> entry in source ?? copy)
                copy.Set(entry.Key, entry.Value);

            return copy;
        }
    }

    private static List<PdfName> FontsNamedIn(PdfStream appearance)
    {
        List<PdfName> fonts = [];
        try
        {
            var lexer = new PdfLexer(appearance.Decode().Span);
            PdfName? name = null;

            while (lexer.Read() != PdfTokenType.EndOfInput)
            {
                if (lexer.TokenType == PdfTokenType.Name)
                    name = PdfName.Get(lexer.NameValue());
                else if (lexer.TokenType == PdfTokenType.Keyword && lexer.KeywordIs("Tf"u8) && name is not null)
                    fonts.Add(name);
            }
        }
        catch (Exception exception) when (exception is PdfFormatException or PdfResourceLimitException
            or NotSupportedException or InvalidDataException)
        {
            // A look that cannot be read names no font; it is stamped as it is.
        }

        return fonts;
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

    private void Draw(PdfFormField field, PdfDictionary widget, string text, IReadOnlyList<string> selected)
    {
        if (field.Type == PdfFieldType.ListBox && field.Options.Count > 0)
        {
            try
            {
                BuildTextAppearance(field, widget, text, selected);
                return;
            }
            catch (InvalidOperationException)
            {
                // An option that no font has is no reason to refuse another one, which goes in alone.
            }
        }

        BuildTextAppearance(field, widget, text, null);
    }

    /// <summary>
    /// The options a list has room for, from the one it is scrolled to, or further down when a
    /// selected one would be out of sight otherwise.
    /// </summary>
    private static List<(string Label, bool IsSelected)> VisibleOptions(
        PdfFormField field, IReadOnlyList<string> selected, double rows)
    {
        List<(string Label, bool IsSelected)> options =
            [.. field.OptionEntries().Select(option => (option.Label, selected.Contains(option.Value)))];

        int whole = Math.Max(1, (int)rows);
        int first = (int)Math.Clamp(field.Inherited(PdfName.Get("TI")).AsInteger, 0, options.Count - 1);
        int chosen = options.FindIndex(option => option.IsSelected);
        if (chosen >= 0 && (chosen < first || chosen >= first + whole))
            first = Math.Clamp(chosen, 0, Math.Max(0, options.Count - whole));

        // A row that is cut off is worth showing when at least half of it can be seen.
        return options.GetRange(first, Math.Min(options.Count - first, Math.Max(1, (int)(rows + 0.5))));
    }

    private void BuildTextAppearance(PdfFormField field, PdfDictionary widget, string text, IReadOnlyList<string>? selected)
    {
        PdfRectangle rect = PdfRectangle.FromArray(widget.GetArray(PdfName.Get("Rect")));
        if (rect.IsEmpty)
            return;

        // A viewer with a scripting engine runs the field's format action before painting; one
        // without shows whatever the appearance stream holds, so the formatting is baked in here.
        DefaultAppearance appearance = ReadDefaultAppearance(field);

        // The text of a turned widget runs along its own axes; the matrix turns the drawing back.
        PdfDictionary? characteristics = widget.GetDictionary(PdfName.Get("MK"));
        int turn = (int)(((characteristics?.GetInteger(PdfName.Get("R")) ?? 0) % 360 + 360) % 360);
        bool onItsSide = turn is 90 or 270;
        double boxWidth = onItsSide ? rect.Height : rect.Width;
        double boxHeight = onItsSide ? rect.Width : rect.Height;
        WidgetFrame frame = WidgetFrame.Read(widget, characteristics);
        double edge = Math.Max(1, frame.Border is null ? 0 : frame.Width);

        double listSize = appearance.Size > 0 ? appearance.Size : ListSize;
        List<(string Label, bool IsSelected)>? options = selected is null
            ? null
            : VisibleOptions(field, selected, (boxHeight - (edge * 2)) / (listSize * LineHeight));
        if (options is not null)
            text = string.Join('\n', options.Select(option => option.Label.ReplaceLineEndings(" ")));

        text = text.Replace('\t', ' ').ReplaceLineEndings(field.IsMultiline || options is not null ? "\n" : " ");
        var characters = text.EnumerateRunes().Where(r => r.Value != '\n').Select(r => r.Value).Distinct().ToArray();
        Dictionary<int, byte>? codes = _form.AppearanceFont is null
            ? SimpleCodes(appearance.Font, characters)
            : null;
        PdfFont? drawingFont = codes is null ? SelectFont(characters) : null;
        PdfDictionary resources = drawingFont is null
            ? EnsureResources(appearance)
            : FontResources(appearance.FontName, drawingFont);

        double Measure(string line, double size) => drawingFont?.Measure(line, size)
            ?? (appearance.Font is { } font
                ? line.EnumerateRunes().Sum(rune => font.GetWidth(codes![rune.Value])) * size / 1000
                : Standard14Font.Helvetica.Measure(line, FontEncoding.WinAnsi, size));

        long alignment = field.Inherited(PdfName.Get("Q")).AsInteger;
        (double size, List<PlacedText> lines) = field switch
        {
            { IsComb: true } => PlaceInCells(text, field.MaxLength, boxWidth, boxHeight, appearance.Size, alignment, Measure),
            _ when options is not null => PlaceOptions(text, boxWidth, boxHeight - edge, listSize, alignment, Measure),
            { IsMultiline: true } => PlaceLines(text, boxWidth, boxHeight, appearance.Size, alignment, Measure),
            _ => PlaceOneLine(text, boxWidth, boxHeight, appearance.Size, alignment, Measure),
        };

        var content = new StringBuilder(256);
        frame.Draw(content, boxWidth, boxHeight, field.IsComb ? field.MaxLength : 0);

        // The cells of a comb reach to the edge, and so does the first letter.
        double inset = field.IsComb ? 0 : edge;
        content.Append("/Tx BMC\nq\n");
        content.Append(CultureInfo.InvariantCulture, $"{inset:0.###} {edge:0.###} {Math.Max(0, boxWidth - (inset * 2)):0.###} {Math.Max(0, boxHeight - (edge * 2)):0.###} re\nW\nn\n");

        double row = listSize * LineHeight;
        for (int i = 0; i < options?.Count; i++)
        {
            if (options[i].IsSelected)
                content.Append(CultureInfo.InvariantCulture, $"q\n{Selection}\n{edge:0.###} {boxHeight - edge - ((i + 1) * row):0.###} {Math.Max(0, boxWidth - (edge * 2)):0.###} {row:0.###} re\nf\nQ\n");
        }

        content.Append("BT\n");
        content.Append(appearance.Operators).Append('\n');
        content.Append(CultureInfo.InvariantCulture, $"/{appearance.FontName} {size:0.###} Tf\n");

        foreach (PlacedText line in lines)
        {
            byte[] encoded = drawingFont?.Encode(line.Text) ?? line.Text.EnumerateRunes().Select(r => codes![r.Value]).ToArray();
            content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {line.X:0.###} {line.Y:0.###} Tm\n");
            content.Append(Escape(encoded)).Append(" Tj\n");
        }

        content.Append("ET\nQ\nEMC\n");

        var stream = PdfStream.FromData(Encoding.UTF8.GetBytes(content.ToString()), compress: false);
        stream.Dictionary.Set(PdfName.Get("Type"), PdfValue.Name("XObject"));
        stream.Dictionary.Set(PdfName.Get("Subtype"), PdfValue.Name("Form"));
        stream.Dictionary.Set(PdfName.Get("FormType"), PdfValue.Integer(1));
        stream.Dictionary.Set(PdfName.Get("BBox"), PdfValue.Array(PdfArray.OfNumbers(0, 0, boxWidth, boxHeight)));
        stream.Dictionary.Set(PdfName.Get("Resources"), PdfValue.Dictionary(resources));

        if (turn is 90 or 180 or 270)
        {
            stream.Dictionary.Set(PdfName.Get("Matrix"), PdfValue.Array(turn switch
            {
                90 => PdfArray.OfNumbers(0, 1, -1, 0, rect.Width, 0),
                180 => PdfArray.OfNumbers(-1, 0, 0, -1, rect.Width, rect.Height),
                _ => PdfArray.OfNumbers(0, -1, 1, 0, 0, rect.Height),
            }));
        }

        PdfObjectId id = _form.Document.AddObject(PdfValue.Stream(stream));

        var normal = new PdfDictionary(1);
        normal.Set(PdfName.Get("N"), PdfValue.Reference(id));
        widget.Set(PdfName.Get("AP"), PdfValue.Dictionary(normal));
    }

    /// <summary>
    /// An automatic size fills the height of the box, leaving room for ascenders and descenders, and
    /// shrinks for a text that would not fit the width.
    /// </summary>
    /// <param name="height">The height of the box.</param>
    /// <param name="width">The width the text may take.</param>
    /// <param name="textWidth">How wide the text is at a size of one point.</param>
    private static double SizeToFill(double height, double width, double textWidth)
    {
        double size = Math.Clamp(height * 0.66, SmallestSize, 24);
        return textWidth * size > width ? Math.Max(SmallestSize, width / textWidth) : size;
    }

    private static double BaselineInTheMiddle(double height, double size) => ((height - size) / 2) + (size * 0.22);

    private static double Align(double free, long alignment) => alignment switch
    {
        1 => free / 2,
        2 => free - Padding,
        _ => Padding,
    };

    private static (double Size, List<PlacedText> Lines) PlaceOneLine(
        string text, double width, double height, double size, long alignment, Func<string, double, double> measure)
    {
        if (size <= 0)
            size = SizeToFill(height, width - (Padding * 2), measure(text, 1));

        double x = Math.Max(Padding, Align(width - measure(text, size), alignment));
        return (size, [new PlacedText(text, x, BaselineInTheMiddle(height, size))]);
    }

    /// <summary>Breaks the text into lines the box is wide enough for. An automatic size shrinks until they all fit.</summary>
    private static (double Size, List<PlacedText> Lines) PlaceLines(
        string text, double width, double height, double size, long alignment, Func<string, double, double> measure)
    {
        double available = width - (Padding * 2);
        bool automatic = size <= 0;
        if (automatic)
            size = LargestMultilineSize;

        List<string> lines = Break(size);
        while (automatic && size > SmallestSize && (lines.Count * size * LineHeight) + (Padding * 2) > height)
        {
            size = Math.Max(SmallestSize, size - 0.5);
            lines = Break(size);
        }

        double y = height - Padding - size;
        List<PlacedText> placed = new(lines.Count);
        foreach (string line in lines)
        {
            placed.Add(new PlacedText(line, Math.Max(Padding, Align(width - measure(line, size), alignment)), y));
            y -= size * LineHeight;
        }

        return (size, placed);

        List<string> Break(double at)
        {
            Dictionary<string, double> widths = new(StringComparer.Ordinal);
            return [.. text.Split('\n').SelectMany(paragraph => LineBreaker.Break(paragraph, available, Width))];

            double Width(string letter)
            {
                if (!widths.TryGetValue(letter, out double known))
                    widths[letter] = known = measure(letter, at);

                return known;
            }
        }
    }

    /// <summary>Puts each option of a list in a row of its own, from the top down.</summary>
    private static (double Size, List<PlacedText> Lines) PlaceOptions(
        string text, double width, double top, double size, long alignment, Func<string, double, double> measure)
    {
        double row = size * LineHeight;
        return (size, [.. text.Split('\n').Select((option, index) => new PlacedText(
            option,
            Math.Max(Padding, Align(width - measure(option, size), alignment)),
            top - ((index + 1) * row) + BaselineInTheMiddle(row, size)))]);
    }

    /// <summary>
    /// Puts each letter in the middle of a cell of its own. The length limit of the field says how
    /// many cells its width is divided into (Table 231, <c>Comb</c>).
    /// </summary>
    private static (double Size, List<PlacedText> Lines) PlaceInCells(
        string text, int cells, double width, double height, double size, long alignment, Func<string, double, double> measure)
    {
        List<string> letters = [.. LineBreaker.Letters(text)];
        double cell = width / cells;

        if (size <= 0)
            size = SizeToFill(height, cell, letters.Count == 0 ? 0 : letters.Max(letter => measure(letter, 1)));

        int first = alignment switch
        {
            1 => Math.Max(0, (cells - letters.Count) / 2),
            2 => Math.Max(0, cells - letters.Count),
            _ => 0,
        };

        double y = BaselineInTheMiddle(height, size);
        return (size, [.. letters.Select((letter, index) =>
            new PlacedText(letter, ((first + index) * cell) + ((cell - measure(letter, size)) / 2), y))]);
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
        // A mark that shows nothing is left out by a font that has none.
        characters = [.. characters.Where(code => !PdfFont.IsInvisible(code))];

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

    /// <summary>A piece of text and where its baseline starts.</summary>
    private readonly record struct PlacedText(string Text, double X, double Y);

    private readonly record struct DefaultAppearance(string FontName, double Size, string Operators, LoadedFont? Font);
}
