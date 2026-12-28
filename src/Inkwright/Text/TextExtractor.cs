using System.Text;
using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Fonts;

namespace Inkwright.Text;

/// <summary>
/// Recovers text from a page by replaying its content stream and tracking the graphics state the
/// way a renderer would. Nothing is guessed from the byte stream: every glyph's position comes from
/// the text and transformation matrices that were actually in effect when it was painted.
/// </summary>
public static class TextExtractor
{
    private const int MaxFormDepth = 12;

    /// <summary>Extracts every glyph on a page, in the order the content stream painted them.</summary>
    /// <param name="page">The page to read.</param>
    /// <param name="options">What to do beyond reading the glyphs; the defaults do nothing extra.</param>
    public static IReadOnlyList<PdfLetter> ExtractLetters(PdfPage page, TextExtractionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        options ??= TextExtractionOptions.Default;

        List<PdfLetter> letters = ExtractPaintedLetters(page, options);
        if (options.UseLogicalOrder)
            return Reorder(page, letters);

        return options.InferReadingOrder
            ? TextLayoutAnalyzer.Reorder(page.CropBox, letters)
            : letters;
    }

    /// <summary>
    /// Extracts every glyph the content stream holds, shown or not: text painted invisibly, clipped
    /// away or lying outside the page is still there for anyone who opens the file with a parser.
    /// </summary>
    internal static List<PdfLetter> ExtractEveryLetter(PdfPage page) =>
        ExtractPaintedLetters(page, TextExtractionOptions.Default, unseen: true);

    /// <summary>
    /// The characters a form XObject shows, such as the appearance of a form field, in the order it
    /// paints them. Nothing is added for the gaps between them.
    /// </summary>
    internal static string ExtractFormText(PdfDocument document, PdfStream form)
    {
        var state = new ExtractionState(
            document,
            layers: null,
            useActualText: false,
            keepUnseen: false,
            PdfRectangle.FromArray(form.Dictionary.GetArray(PdfName.Get("BBox"))));

        PdfDictionary resources = form.Dictionary.GetDictionary(PdfName.Get("Resources")) ?? new PdfDictionary();
        state.Run(form.Decode().Span, resources, PdfMatrix.Identity, 0);
        return string.Concat(state.Letters.Select(letter => letter.Text));
    }

    private static List<PdfLetter> ExtractPaintedLetters(
        PdfPage page, TextExtractionOptions options, bool unseen = false)
    {
        var state = new ExtractionState(
            page.Document,
            options.SkipHiddenLayers ? page.Document.OptionalContent : null,
            options.UseActualText,
            unseen,
            page.CropBox);

        state.Run(page.GetContent(), page.Resources, PdfMatrix.Identity, 0);
        return state.Letters;
    }

    /// <summary>
    /// Puts glyphs into the order the structure tree declares. Sequences the tree names come first,
    /// in the order it names them; glyphs the tree says nothing about keep their painted order and
    /// follow, because dropping them would lose text that is merely untagged rather than decorative.
    /// </summary>
    private static List<PdfLetter> Reorder(PdfPage page, List<PdfLetter> letters)
    {
        IReadOnlyList<Tagging.PdfContentReference> order =
            Tagging.StructureReader.ReadingReferences(page.Document.Structure, page);
        if (order.Count == 0)
            return letters;

        var rank = new Dictionary<(int Stream, int Mcid), int>(order.Count);
        for (int i = 0; i < order.Count; i++)
            rank.TryAdd((order[i].Stream.Number, order[i].MarkedContentId), i);

        var groups = new SortedDictionary<int, List<PdfLetter>>();
        List<PdfLetter> untagged = [];

        foreach (PdfLetter letter in letters)
        {
            if (letter.MarkedContentId is { } mcid &&
                rank.TryGetValue((letter.MarkedContentStream.Number, mcid), out int position))
            {
                if (!groups.TryGetValue(position, out List<PdfLetter>? group))
                    groups[position] = group = [];

                group.Add(letter);
                continue;
            }

            untagged.Add(letter);
        }

        var ordered = new List<PdfLetter>(letters.Count);
        foreach (List<PdfLetter> group in groups.Values)
            ordered.AddRange(group);

        ordered.AddRange(untagged);
        return ordered;
    }

    /// <summary>Extracts the text of a page, grouping glyphs into words and lines by position.</summary>
    /// <param name="page">The page to read.</param>
    /// <param name="options">What to do beyond reading the glyphs; the defaults do nothing extra.</param>
    public static string ExtractText(PdfPage page, TextExtractionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        options ??= TextExtractionOptions.Default;

        List<PdfLetter> letters = ExtractPaintedLetters(page, options);
        if (options.UseLogicalOrder)
            return Compose(Reorder(page, letters), options);

        return options.InferReadingOrder
            ? TextLayoutAnalyzer.Compose(page.CropBox, letters, options.ResolveBidirectional)
            : Compose(letters, options);
    }

    /// <summary>
    /// Groups letters into lines and joins them, inserting spaces where the gaps say so. Text that
    /// runs in another direction than most of it follows in lines of its own.
    /// </summary>
    /// <param name="letters">The letters to compose.</param>
    /// <param name="options">What to do beyond joining the glyphs; the defaults do nothing extra.</param>
    public static string Compose(IReadOnlyList<PdfLetter> letters, TextExtractionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(letters);

        if (letters.Count == 0)
            return string.Empty;

        options ??= TextExtractionOptions.Default;

        if (options.UseLogicalOrder)
            return ComposeInOrder(letters, options);

        if (options.InferReadingOrder)
            return TextLayoutAnalyzer.Compose(null, letters, options.ResolveBidirectional);

        var text = new StringBuilder(letters.Count + 16);
        foreach (TextDirection direction in TextDirection.Split(letters))
            ComposeLines(direction.Upright, options, text);

        return text.ToString();
    }

    private static void ComposeLines(List<PdfLetter> letters, TextExtractionOptions options, StringBuilder text)
    {
        // Group by baseline, allowing for the slight drift that superscripts and rounding introduce.
        List<List<PdfLetter>> lines = [];
        foreach (PdfLetter letter in letters)
        {
            double tolerance = Math.Max(1.0, letter.FontSize * 0.3);
            List<PdfLetter>? match = null;

            for (int i = lines.Count - 1; i >= 0 && i >= lines.Count - 4; i--)
            {
                if (Math.Abs(lines[i][0].Origin.Y - letter.Origin.Y) <= tolerance)
                {
                    match = lines[i];
                    break;
                }
            }

            if (match is null)
            {
                lines.Add([letter]);
                continue;
            }

            match.Add(letter);
        }

        lines.Sort((a, b) => b[0].Origin.Y.CompareTo(a[0].Origin.Y));

        var current = new StringBuilder(64);

        foreach (List<PdfLetter> line in lines)
        {
            line.Sort((a, b) => a.Origin.X.CompareTo(b.Origin.X));
            current.Clear();

            double previousEnd = double.NaN;
            foreach (PdfLetter letter in line)
            {
                if (!double.IsNaN(previousEnd))
                {
                    double gap = letter.Origin.X - previousEnd;
                    if (gap > letter.FontSize * 0.18 && !letter.IsWhiteSpace && current.Length > 0 && current[^1] != ' ')
                        current.Append(' ');
                }

                current.Append(letter.Text);
                previousEnd = letter.Origin.X + letter.Width;
            }

            // The line has to be whole before it can be reordered, because which way a run reads
            // depends on the characters around it.
            text.Append(options.ResolveBidirectional ? Bidi.Resolve(current.ToString()).Text : current);
            text.Append('\n');
        }
    }

    /// <summary>
    /// Joins glyphs that are already in reading order, so nothing is sorted by position: doing so
    /// would put a two-column page straight back into the order it was painted. A new line is begun
    /// wherever the structure moves to another marked-content sequence, or the glyphs move to
    /// another baseline within one.
    /// </summary>
    private static string ComposeInOrder(IReadOnlyList<PdfLetter> letters, TextExtractionOptions options)
    {
        var text = new StringBuilder(letters.Count + 16);
        var current = new StringBuilder(64);

        int? sequence = letters[0].MarkedContentId;
        PdfObjectId sequenceStream = letters[0].MarkedContentStream;
        PdfLetter? previous = null;

        foreach (PdfLetter letter in letters)
        {
            (double along, double across) = previous is { } last ? TextSearch.Offset(last, letter.Origin) : default;
            bool moved = Math.Abs(across) > Math.Max(1, letter.FontSize * 0.3);

            if (letter.MarkedContentId != sequence ||
                letter.MarkedContentStream != sequenceStream ||
                moved)
            {
                Flush(text, current, options);
                sequence = letter.MarkedContentId;
                sequenceStream = letter.MarkedContentStream;
            }
            else if (previous is { } before && along - before.Width > letter.FontSize * 0.18 &&
                     !letter.IsWhiteSpace && current.Length > 0 && current[^1] != ' ')
            {
                current.Append(' ');
            }

            current.Append(letter.Text);
            previous = letter;
        }

        Flush(text, current, options);
        return text.ToString();

        static void Flush(StringBuilder text, StringBuilder current, TextExtractionOptions options)
        {
            if (current.Length == 0)
                return;

            text.Append(options.ResolveBidirectional ? Bidi.Resolve(current.ToString()).Text : current);
            text.Append('\n');
            current.Clear();
        }
    }

    private sealed class ExtractionState(
        PdfDocument document,
        PdfOptionalContent? layers,
        bool useActualText,
        bool keepUnseen,
        PdfRectangle visibleBounds)
    {
        private readonly Dictionary<PdfDictionary, LoadedFont> _fonts = [];
        private readonly Stack<GraphicsState> _stack = new();
        private readonly TextPathBuilder _path = new();
        private readonly TextPathBuilder _textClipPath = new();
        private GraphicsState _state = GraphicsState.Initial(visibleBounds);
        private bool? _pendingClipEvenOdd;

        /// <summary>How many marked-content sequences deep the hidden one we are inside started.</summary>
        private int _hiddenDepth;
        private int _markedDepth;

        /// <summary>
        /// The identifier of each open marked-content sequence, innermost last. A sequence that
        /// states no identifier of its own inherits the one it sits inside.
        /// </summary>
        private readonly Stack<MarkedContentContext?> _marked = new();
        private readonly Stack<ActualTextFrame?> _actualText = new();
        private PdfObjectId _contentStream;

        internal List<PdfLetter> Letters { get; } = [];

        internal void Run(ReadOnlySpan<byte> content, PdfDictionary resources, PdfMatrix baseMatrix, int depth)
        {
            if (depth > MaxFormDepth)
                return;

            _state = _state with { Transform = baseMatrix * _state.Transform };
            ContentOperations operations = ContentOperations.Parse(content, document);

            PdfMatrix textMatrix = PdfMatrix.Identity;
            PdfMatrix lineMatrix = PdfMatrix.Identity;

            for (int i = 0; i < operations.Count; i++)
            {
                ReadOnlySpan<PdfValue> operands = operations.GetOperands(i);

                switch (operations.GetOperator(i))
                {
                    case PdfOperator.SaveState:
                        _stack.Push(_state);
                        break;

                    case PdfOperator.RestoreState:
                        if (_stack.Count > 0)
                            _state = _stack.Pop();

                        break;

                    case PdfOperator.ConcatMatrix when operands.Length >= 6:
                        _state = _state with { Transform = Matrix(operands) * _state.Transform };
                        break;

                    case PdfOperator.MoveTo when operands.Length >= 2:
                        _path.MoveTo(_state.Transform.Transform(new PdfPoint(
                            operands[0].AsNumber,
                            operands[1].AsNumber)));
                        break;

                    case PdfOperator.LineTo when operands.Length >= 2:
                        _path.LineTo(_state.Transform.Transform(new PdfPoint(
                            operands[0].AsNumber,
                            operands[1].AsNumber)));
                        break;

                    case PdfOperator.CurveTo when operands.Length >= 6:
                        _path.CurveTo(
                            _state.Transform.Transform(new PdfPoint(operands[0].AsNumber, operands[1].AsNumber)),
                            _state.Transform.Transform(new PdfPoint(operands[2].AsNumber, operands[3].AsNumber)),
                            _state.Transform.Transform(new PdfPoint(operands[4].AsNumber, operands[5].AsNumber)));
                        break;

                    case PdfOperator.CurveToV when operands.Length >= 4:
                        _path.CurveTo(
                            _path.CurrentPoint,
                            _state.Transform.Transform(new PdfPoint(operands[0].AsNumber, operands[1].AsNumber)),
                            _state.Transform.Transform(new PdfPoint(operands[2].AsNumber, operands[3].AsNumber)));
                        break;

                    case PdfOperator.CurveToY when operands.Length >= 4:
                        {
                            PdfPoint end = _state.Transform.Transform(new PdfPoint(
                                operands[2].AsNumber,
                                operands[3].AsNumber));
                            _path.CurveTo(
                                _state.Transform.Transform(new PdfPoint(operands[0].AsNumber, operands[1].AsNumber)),
                                end,
                                end);
                            break;
                        }

                    case PdfOperator.ClosePath:
                        _path.Close();
                        break;

                    case PdfOperator.Rectangle when operands.Length >= 4:
                        _path.Rectangle(
                            PdfRectangle.FromSize(
                                operands[0].AsNumber,
                                operands[1].AsNumber,
                                operands[2].AsNumber,
                                operands[3].AsNumber),
                            _state.Transform);
                        break;

                    case PdfOperator.Clip:
                        _pendingClipEvenOdd = false;
                        break;

                    case PdfOperator.ClipEvenOdd:
                        _pendingClipEvenOdd = true;
                        break;

                    case PdfOperator.Stroke:
                    case PdfOperator.CloseStroke:
                    case PdfOperator.Fill:
                    case PdfOperator.FillEvenOdd:
                    case PdfOperator.FillStroke:
                    case PdfOperator.FillStrokeEvenOdd:
                    case PdfOperator.CloseFillStroke:
                    case PdfOperator.CloseFillStrokeEvenOdd:
                    case PdfOperator.EndPath:
                        EndPath();
                        break;

                    case PdfOperator.BeginText:
                        _textClipPath.Reset();
                        textMatrix = PdfMatrix.Identity;
                        lineMatrix = PdfMatrix.Identity;
                        break;

                    case PdfOperator.EndText:
                        ApplyTextClip();
                        break;

                    case PdfOperator.SetFont when operands.Length >= 2:
                        {
                            LoadedFont? font = ResolveFont(resources, operands[0].AsName);
                            _state = _state with
                            {
                                Font = font,
                                FontName = font?.BaseFont ?? operands[0].AsName?.Value ?? string.Empty,
                                FontSize = operands[1].AsNumber,
                            };
                            break;
                        }

                    case PdfOperator.SetCharSpacing when operands.Length >= 1:
                        _state = _state with { CharSpacing = operands[0].AsNumber };
                        break;

                    case PdfOperator.SetWordSpacing when operands.Length >= 1:
                        _state = _state with { WordSpacing = operands[0].AsNumber };
                        break;

                    case PdfOperator.SetHorizontalScale when operands.Length >= 1:
                        _state = _state with { HorizontalScale = operands[0].AsNumber / 100 };
                        break;

                    case PdfOperator.SetLeading when operands.Length >= 1:
                        _state = _state with { Leading = operands[0].AsNumber };
                        break;

                    case PdfOperator.SetTextRise when operands.Length >= 1:
                        _state = _state with { Rise = operands[0].AsNumber };
                        break;

                    case PdfOperator.SetTextRenderMode when operands.Length >= 1:
                        _state = _state with { RenderMode = (int)operands[0].AsInteger };
                        break;

                    case PdfOperator.SetTextMatrix when operands.Length >= 6:
                        textMatrix = lineMatrix = Matrix(operands);
                        break;

                    case PdfOperator.TextMove when operands.Length >= 2:
                        lineMatrix = PdfMatrix.Translation(operands[0].AsNumber, operands[1].AsNumber) * lineMatrix;
                        textMatrix = lineMatrix;
                        break;

                    case PdfOperator.TextMoveSetLeading when operands.Length >= 2:
                        _state = _state with { Leading = -operands[1].AsNumber };
                        lineMatrix = PdfMatrix.Translation(operands[0].AsNumber, operands[1].AsNumber) * lineMatrix;
                        textMatrix = lineMatrix;
                        break;

                    case PdfOperator.TextNextLine:
                        lineMatrix = PdfMatrix.Translation(0, -_state.Leading) * lineMatrix;
                        textMatrix = lineMatrix;
                        break;

                    case PdfOperator.ShowText when operands.Length >= 1:
                        Show(operands[0], ref textMatrix);
                        break;

                    case PdfOperator.NextLineShowText when operands.Length >= 1:
                        lineMatrix = PdfMatrix.Translation(0, -_state.Leading) * lineMatrix;
                        textMatrix = lineMatrix;
                        Show(operands[0], ref textMatrix);
                        break;

                    case PdfOperator.NextLineShowTextSpacing when operands.Length >= 3:
                        _state = _state with { WordSpacing = operands[0].AsNumber, CharSpacing = operands[1].AsNumber };
                        lineMatrix = PdfMatrix.Translation(0, -_state.Leading) * lineMatrix;
                        textMatrix = lineMatrix;
                        Show(operands[2], ref textMatrix);
                        break;

                    case PdfOperator.ShowTextAdjusted when operands.Length >= 1:
                        ShowAdjusted(operands[0].AsArray, ref textMatrix);
                        break;

                    case PdfOperator.DrawXObject when operands.Length >= 1:
                        RunForm(resources, operands[0].AsName, depth);
                        break;

                    case PdfOperator.BeginMarkedContent:
                    case PdfOperator.BeginMarkedContentProperties:
                        EnterMarkedContent(operations.GetOperator(i), operands, resources);
                        break;

                    case PdfOperator.EndMarkedContent:
                        LeaveMarkedContent();
                        break;

                    default:
                        break;
                }
            }
        }

        /// <summary>
        /// Tracks marked-content nesting so that a sequence tagged with a hidden layer suppresses
        /// everything up to its matching <c>EMC</c>, however many plain sequences sit inside it.
        /// </summary>
        private void EnterMarkedContent(PdfOperator @operator, ReadOnlySpan<PdfValue> operands, PdfDictionary resources)
        {
            _markedDepth++;

            PdfValue properties = @operator == PdfOperator.BeginMarkedContentProperties && operands.Length >= 2
                ? Resolve(operands[1], resources)
                : PdfValue.Null;

            MarkedContentContext? inherited = _marked.Count > 0 ? _marked.Peek() : null;
            PdfValue markedContentId = properties.AsDictionary?.Get(PdfNames.MCID) ?? PdfValue.Null;
            MarkedContentContext? context = markedContentId.Kind == PdfValueKind.Integer &&
                                            markedContentId.AsInteger is >= 0 and <= int.MaxValue
                ? new MarkedContentContext((int)markedContentId.AsInteger, _contentStream)
                : inherited;

            _marked.Push(context);

            if (layers is not null && _hiddenDepth == 0 && !properties.IsNull &&
                operands.Length >= 2 && operands[0].AsName == PdfNames.OC &&
                !layers.IsVisible(Raw(operands[1], resources)))
            {
                _hiddenDepth = _markedDepth;
            }

            string? replacement = useActualText && _hiddenDepth == 0
                ? properties.AsDictionary?.GetTextString(PdfNames.ActualText)
                : null;
            _actualText.Push(replacement is null
                ? null
                : new ActualTextFrame(Letters.Count, context, replacement));
        }

        private void LeaveMarkedContent()
        {
            if (_actualText.Count > 0 && _actualText.Pop() is { } replacement)
                ApplyActualText(replacement);

            if (_hiddenDepth == _markedDepth)
                _hiddenDepth = 0;

            if (_markedDepth > 0)
                _markedDepth--;

            if (_marked.Count > 0)
                _marked.Pop();
        }

        private void ApplyActualText(ActualTextFrame replacement)
        {
            int count = Math.Max(0, Letters.Count - replacement.Start);
            PdfLetter basis;
            PdfPoint origin;
            double width;

            if (count > 0)
            {
                basis = Letters[replacement.Start];
                origin = basis.Origin;
                width = 0;
                for (int i = replacement.Start; i < Letters.Count; i++)
                    width += Letters[i].Width;
                Letters.RemoveRange(replacement.Start, count);
            }
            else if (replacement.Start > 0)
            {
                basis = Letters[replacement.Start - 1];
                origin = basis.End;
                width = 0;
            }
            else
            {
                basis = new PdfLetter(
                    string.Empty,
                    PdfPoint.Origin,
                    0,
                    Math.Abs(_state.FontSize),
                    Math.Abs(_state.FontSize),
                    _state.FontName,
                    0);
                origin = basis.Origin;
                width = 0;
            }

            if (replacement.Text.Length == 0)
                return;

            Letters.Add(new PdfLetter(
                replacement.Text,
                origin,
                width,
                basis.Height,
                basis.FontSize,
                basis.FontName,
                basis.Angle)
            {
                MarkedContentId = replacement.Context?.MarkedContentId,
                MarkedContentStream = replacement.Context?.Stream ?? PdfObjectId.None,
                IsActualText = true,
                IsMirrored = basis.IsMirrored,
            });
        }

        /// <summary>The property list an operand names, given inline or through the page's resources.</summary>
        private static PdfValue Resolve(PdfValue operand, PdfDictionary resources) =>
            operand.AsName is { } named
                ? resources.GetDictionary(PdfName.Get("Properties"))?.Get(named) ?? PdfValue.Null
                : operand;

        /// <summary>
        /// The same property list, left unresolved. Which optional content group governs a sequence
        /// is a question of object identity, so the reference itself is what the layers are asked about.
        /// </summary>
        private static PdfValue Raw(PdfValue operand, PdfDictionary resources) =>
            operand.AsName is { } named
                ? resources.GetDictionary(PdfName.Get("Properties"))?[named] ?? PdfValue.Null
                : operand;

        private void RunForm(PdfDictionary resources, PdfName? name, int depth)
        {
            if (name is null)
                return;

            PdfDictionary? xObjects = resources.GetDictionary(PdfNames.XObject);
            PdfValue rawForm = xObjects?[name] ?? PdfValue.Null;
            PdfStream? form = xObjects?.GetStream(name);
            if (form is null || form.Dictionary.GetName(PdfNames.Subtype) != PdfNames.Form)
                return;

            // A form can carry its own visibility, which hides everything it paints (§8.11.3.2).
            if (layers is not null && form.Dictionary[PdfNames.OC] is { IsNull: false } group &&
                !layers.IsVisible(group))
            {
                return;
            }

            GraphicsState saved = _state;
            int savedDepth = _stack.Count;
            int savedMarkedCount = _marked.Count;
            int savedActualTextCount = _actualText.Count;
            int savedMarkedDepth = _markedDepth;
            int savedHiddenDepth = _hiddenDepth;
            PdfObjectId savedContentStream = _contentStream;
            TextPath savedPath = _path.BuildAndReset();
            TextPath savedTextClipPath = _textClipPath.BuildAndReset();
            bool? savedPendingClip = _pendingClipEvenOdd;

            PdfMatrix matrix = PdfMatrix.FromArray(form.Dictionary.GetArray(PdfNames.Matrix));
            PdfDictionary formResources = form.Dictionary.GetDictionary(PdfNames.Resources) ?? resources;
            _contentStream = rawForm.IsReference ? rawForm.AsReference : PdfObjectId.None;
            try
            {
                PdfRectangle formBox = PdfRectangle.FromArray(
                    form.Dictionary.GetArray(PdfName.Get("BBox")));
                if (!formBox.IsEmpty)
                {
                    var boxPath = new TextPathBuilder();
                    boxPath.Rectangle(formBox, matrix * _state.Transform);
                    _state = _state with
                    {
                        Clip = _state.Clip.Intersect(boxPath.BuildAndReset(), evenOdd: false),
                    };
                }

                _pendingClipEvenOdd = null;
                Run(form.DecodedSpan(), formResources, matrix, depth + 1);
            }
            finally
            {
                while (_stack.Count > savedDepth)
                    _stack.Pop();
                while (_marked.Count > savedMarkedCount)
                    _marked.Pop();
                while (_actualText.Count > savedActualTextCount)
                    _actualText.Pop();

                _state = saved;
                _markedDepth = savedMarkedDepth;
                _hiddenDepth = savedHiddenDepth;
                _contentStream = savedContentStream;
                _path.Load(savedPath);
                _textClipPath.Load(savedTextClipPath);
                _pendingClipEvenOdd = savedPendingClip;
            }
        }

        private void EndPath()
        {
            TextPath path = _path.BuildAndReset();
            if (_pendingClipEvenOdd is { } evenOdd)
                _state = _state with { Clip = _state.Clip.Intersect(path, evenOdd) };

            _pendingClipEvenOdd = null;
        }

        private void ApplyTextClip()
        {
            if (_textClipPath.IsEmpty)
                return;

            _state = _state with
            {
                Clip = _state.Clip.Intersect(_textClipPath.BuildAndReset(), evenOdd: false),
            };
        }

        private LoadedFont? ResolveFont(PdfDictionary resources, PdfName? name)
        {
            if (name is null)
                return null;

            PdfDictionary? dictionary = resources.GetDictionary(PdfNames.Font)?.GetDictionary(name);
            if (dictionary is null)
                return null;

            if (_fonts.TryGetValue(dictionary, out LoadedFont? cached))
                return cached;

            LoadedFont font = LoadedFont.Read(dictionary);
            _fonts[dictionary] = font;
            return font;
        }

        private void ShowAdjusted(PdfArray? parts, ref PdfMatrix textMatrix)
        {
            if (parts is null)
                return;

            for (int i = 0; i < parts.Count; i++)
            {
                PdfValue part = parts.Get(i);

                if (part.Kind == PdfValueKind.String)
                {
                    Show(part, ref textMatrix);
                    continue;
                }

                if (!part.IsNumber)
                    continue;

                double shift = -part.AsNumber / 1000 * _state.FontSize * _state.HorizontalScale;
                textMatrix = PdfMatrix.Translation(shift, 0) * textMatrix;
            }
        }

        private void Show(PdfValue value, ref PdfMatrix textMatrix)
        {
            if (value.Kind != PdfValueKind.String || _state.Font is not { } font)
                return;

            ReadOnlySpan<byte> bytes = value.AsStringBytes;
            for (int index = 0; index < bytes.Length;)
            {
                int length = font.ReadCode(bytes, index, out uint code);
                index += length;

                double glyphWidth = font.GetWidth(code) / 1000;
                double width = glyphWidth * _state.FontSize;
                double spacing = _state.CharSpacing;

                // Word spacing applies only to the single-byte code 32 (§9.3.3).
                if (length == 1 && code == 32)
                    spacing += _state.WordSpacing;

                PdfMatrix render = new PdfMatrix(
                    _state.FontSize * _state.HorizontalScale, 0,
                    0, _state.FontSize,
                    0, _state.Rise) * textMatrix * _state.Transform;

                PdfPoint origin = render.Transform(PdfPoint.Origin);
                PdfPoint advance = render.Transform(new PdfPoint(glyphWidth, 0));
                PdfPoint up = render.Transform(new PdfPoint(0, 1));
                bool hidden = _hiddenDepth > 0;
                bool paints = _state.RenderMode is 0 or 1 or 2 or 4 or 5 or 6;
                bool clips = _state.RenderMode is 4 or 5 or 6 or 7;

                if (!hidden && clips)
                {
                    PdfPoint offset = up - origin;
                    _textClipPath.Polygon(origin, advance, advance + offset, up);
                }

                bool seen = !hidden && paints && _state.Clip.Intersects(origin, advance, up);

                if ((seen || keepUnseen) && font.GetText(code) is { Length: > 0 } text)
                {
                    double drawn = origin.DistanceTo(advance);
                    double height = origin.DistanceTo(up);
                    double angle = double.RadiansToDegrees(Math.Atan2(advance.Y - origin.Y, advance.X - origin.X));

                    PdfPoint along = advance - origin;
                    PdfPoint rise = up - origin;

                    MarkedContentContext? context = _marked.Count > 0 ? _marked.Peek() : null;
                    Letters.Add(new PdfLetter(
                        text, origin, drawn, height, height, _state.FontName, double.IsNaN(angle) ? 0 : angle)
                    {
                        IsUnseen = !seen,
                        IsMirrored = (along.X * rise.Y) - (along.Y * rise.X) < 0,
                        MarkedContentId = context?.MarkedContentId,
                        MarkedContentStream = context?.Stream ?? PdfObjectId.None,
                    });
                }

                double tx = (width + spacing) * _state.HorizontalScale;
                textMatrix = PdfMatrix.Translation(tx, 0) * textMatrix;
            }
        }

        private static PdfMatrix Matrix(ReadOnlySpan<PdfValue> operands) => new(
            operands[0].AsNumber, operands[1].AsNumber, operands[2].AsNumber,
            operands[3].AsNumber, operands[4].AsNumber, operands[5].AsNumber);

        private readonly record struct MarkedContentContext(int MarkedContentId, PdfObjectId Stream);

        private readonly record struct ActualTextFrame(
            int Start,
            MarkedContentContext? Context,
            string Text);
    }

    private readonly record struct GraphicsState(
        PdfMatrix Transform,
        LoadedFont? Font,
        string FontName,
        double FontSize,
        double CharSpacing,
        double WordSpacing,
        double HorizontalScale,
        double Leading,
        double Rise,
        int RenderMode,
        TextClipRegion Clip)
    {
        internal static GraphicsState Initial(PdfRectangle visibleBounds) =>
            new(
                PdfMatrix.Identity,
                null,
                string.Empty,
                0,
                0,
                0,
                1,
                0,
                0,
                0,
                TextClipRegion.FromRectangle(visibleBounds));
    }
}
