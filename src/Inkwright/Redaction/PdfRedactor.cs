using Inkwright.Annotations;
using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Text;

namespace Inkwright.Redaction;

/// <summary>
/// Physically removes text glyphs, inline images, and image XObjects whose painted bounds intersect
/// redaction regions, then paints opaque redaction overlays in their place.
/// </summary>
internal static partial class PdfRedactor
{
    internal static PdfRedactionResult Redact(
        PdfPage page,
        IEnumerable<PdfRectangle> regions,
        PdfRedactionOptions? options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(regions);

        options ??= PdfRedactionOptions.Default;
        PdfRectangle[] targets = [.. regions.Where(r => !r.IsEmpty)];
        if (targets.Length == 0)
            return default;

        OverlaySpec[] specs = [.. targets.Select(r => new OverlaySpec(r, options.FillColor, options.OverlayText))];
        return Execute(page, targets, specs, options);
    }

    internal static PdfRedactionResult RedactText(
        PdfPage page, string phrase, PdfRedactionOptions? options, StringComparison comparison)
    {
        options ??= PdfRedactionOptions.Default;

        // The phrase is looked for in what the page shows, in what it does not show, and in both
        // together. Each view can hold a match that the others break up: a word cut by the edge of
        // the page is whole only in the last one, and recognised text running between the letters
        // of printed text hides the printed word from it.
        List<PdfLetter> all = TextExtractor.ExtractEveryLetter(page);
        List<PdfLetter> shown = all.FindAll(letter => !letter.IsUnseen);
        IEnumerable<PdfTextMatch> matches = TextSearch.Find(all, phrase, comparison);

        if (shown.Count < all.Count)
        {
            matches = matches
                .Concat(TextSearch.Find(shown, phrase, comparison))
                .Concat(TextSearch.Find(all.FindAll(letter => letter.IsUnseen), phrase, comparison));
        }

        HashSet<PdfRectangle> regions = [];
        List<OverlaySpec> specs = [];

        foreach (PdfTextMatch match in matches)
        {
            // An upright box around a slanted line covers whatever is written beside the line, so
            // such text is taken letter by letter. No label fits into boxes that small.
            bool slanted = match.Letters.Any(IsSlanted);

            foreach (PdfRectangle area in slanted ? match.Letters.Select(TextSearch.BoundsOf) : match.Areas)
            {
                if (!area.IsEmpty && regions.Add(area))
                    specs.Add(new OverlaySpec(area, options.FillColor, slanted ? null : options.OverlayText));
            }
        }

        return specs.Count == 0
            ? default
            : Execute(page, [.. specs.Select(spec => spec.Region)], [.. specs], options);
    }

    private static bool IsSlanted(PdfLetter letter) =>
        Math.Abs(Math.IEEERemainder(letter.Angle, 90)) > 1;

    internal static PdfRedactionResult ApplyAnnotationRedactions(PdfPage page, PdfRedactionOptions? options)
    {
        ArgumentNullException.ThrowIfNull(page);
        options ??= PdfRedactionOptions.Default;

        List<PdfAnnotation> redactions = [.. page.Annotations.Where(a => a.Type == PdfAnnotationType.Redact)];
        if (redactions.Count == 0)
            return default;

        List<PdfRectangle> targets = [];
        List<OverlaySpec> specs = [];
        foreach (PdfAnnotation annotation in redactions)
            CollectAnnotationSpecs(annotation, options, targets, specs);

        if (targets.Count == 0)
            return default;

        // Keep the user's instructions until the rewrite has actually succeeded.
        PdfRedactionResult result = Execute(page, [.. targets], [.. specs], options, applyingMarks: true);
        int removed = 0;
        foreach (PdfAnnotation annotation in redactions)
        {
            if (page.Annotations.Remove(annotation))
                removed++;
        }

        return result with { AnnotationsRemoved = result.AnnotationsRemoved + removed };
    }

    private static void CollectAnnotationSpecs(
        PdfAnnotation annotation,
        PdfRedactionOptions options,
        List<PdfRectangle> targets,
        List<OverlaySpec> specs)
    {
        PdfColor? fill = ReadInteriorColor(annotation.Dictionary) ?? options.FillColor;
        string? overlay = annotation.Dictionary.GetTextString(PdfName.Get("OverlayText")) ?? options.OverlayText;
        IReadOnlyList<PdfRectangle> quads = ReadQuadRectangles(annotation.Dictionary);

        if (quads.Count > 0)
        {
            foreach (PdfRectangle quad in quads)
            {
                if (!quad.IsEmpty)
                {
                    targets.Add(quad);
                    specs.Add(new OverlaySpec(quad, fill, overlay));
                }
            }
            return;
        }

        if (!annotation.Rectangle.IsEmpty)
        {
            targets.Add(annotation.Rectangle);
            specs.Add(new OverlaySpec(annotation.Rectangle, fill, overlay));
        }
    }

    private static PdfRedactionResult Execute(
        PdfPage page,
        PdfRectangle[] targets,
        OverlaySpec[] specs,
        PdfRedactionOptions options,
        bool applyingMarks = false)
    {
        var fields = options.RemoveAnnotations ? Merging.PageSelection.ForRedaction(page, targets) : null;
        var rewriter = new StreamRewriter(page.Document, targets, options.RemoveImages);
        PdfDictionary resources = page.Resources;
        PdfObjectId resourcesOwner = page.Dictionary.TryGetRaw(PdfNames.Resources, out PdfValue rawResources) && rawResources.IsReference
            ? rawResources.AsReference
            : page.Id;

        byte[] rewritten = rewriter.Rewrite(
            page.GetContent(),
            resources,
            resourcesOwner,
            PdfMatrix.Identity,
            depth: 0,
            page.Dictionary.GetInteger(PdfNames.StructParents, -1));
        page.SetContent(rewritten);

        int removedAnnotations = 0;
        if (options.RemoveAnnotations)
        {
            fields?.Apply();
            removedAnnotations += page.Annotations.RemoveAll(
                annotation => (!applyingMarks || annotation.Type != PdfAnnotationType.Redact) &&
                              IntersectsAny(annotation.Rectangle, targets));
        }

        rewriter.Commit(page);
        PaintOverlays(page, specs, options);
        return new PdfRedactionResult(
            targets.Length,
            rewriter.GlyphsRemoved,
            rewriter.ImagesRemoved,
            removedAnnotations)
        {
            SemanticEntriesRemoved = rewriter.SemanticEntriesRemoved,
        };
    }

    private static void PaintOverlays(PdfPage page, OverlaySpec[] specs, PdfRedactionOptions options)
    {
        bool anyVisual = specs.Any(s => s.FillColor is not null || !string.IsNullOrEmpty(s.OverlayText));
        if (!anyVisual)
            return;

        using ContentCanvas canvas = ContentCanvas.ForPage(page);
        canvas.BeginMarkedContent(PdfNames.Artifact);

        foreach (OverlaySpec spec in specs)
            PaintSingleOverlay(canvas, page, spec, options);

        canvas.EndMarkedContent();
        canvas.Commit(append: true);
    }

    private static void PaintSingleOverlay(
        ContentCanvas canvas,
        PdfPage page,
        OverlaySpec spec,
        PdfRedactionOptions options)
    {
        if (spec.FillColor is null && string.IsNullOrEmpty(spec.OverlayText))
            return;

        canvas.Save().ClipTo(spec.Region);
        if (spec.FillColor is { } fill)
            canvas.FillColor(fill).Rectangle(spec.Region).Fill();

        if (!string.IsNullOrEmpty(spec.OverlayText))
        {
            Fonts.PdfFont font = page.Document.Fonts.Fallback.ForLabel(Fonts.Standard14Font.Helvetica, spec.OverlayText);
            string text = Fonts.FontFallback.Drawable(font, spec.OverlayText);
            double size = options.OverlayFontSize ?? FitFontSize(spec.Region, text);
            double textWidth = font.Measure(text, size);
            double x = spec.Region.Left + Math.Max(1, (spec.Region.Width - textWidth) / 2);
            double y = spec.Region.Bottom + Math.Max(1, (spec.Region.Height - (size * 0.72)) / 2);
            canvas.DrawText(text, x, y, font, size, options.OverlayTextColor);
        }

        canvas.Restore();
    }

    private static double FitFontSize(PdfRectangle region, string text)
    {
        double byHeight = region.Height * 0.65;
        double byWidth = region.Width / Math.Max(1.0, text.Length * 0.55);
        return Math.Clamp(Math.Min(byHeight, byWidth), 4.0, 24.0);
    }

    private static PdfColor? ReadInteriorColor(PdfDictionary dictionary)
    {
        if (dictionary.GetArray(PdfName.Get("IC")) is not { } array)
            return null;

        return array.Count switch
        {
            1 => PdfColor.Gray((float)array.GetNumber(0)),
            3 => PdfColor.Rgb((float)array.GetNumber(0), (float)array.GetNumber(1), (float)array.GetNumber(2)),
            4 => PdfColor.Cmyk(
                (float)array.GetNumber(0),
                (float)array.GetNumber(1),
                (float)array.GetNumber(2),
                (float)array.GetNumber(3)),
            _ => null,
        };
    }

    private static List<PdfRectangle> ReadQuadRectangles(PdfDictionary dictionary)
    {
        List<PdfRectangle> areas = [];
        if (dictionary.GetArray(PdfName.Get("QuadPoints")) is not { } quads)
            return areas;

        for (int i = 0; i + 7 < quads.Count; i += 8)
        {
            double left = double.MaxValue, bottom = double.MaxValue;
            double right = double.MinValue, top = double.MinValue;
            for (int corner = 0; corner < 4; corner++)
            {
                double x = quads.GetNumber(i + (corner * 2));
                double y = quads.GetNumber(i + (corner * 2) + 1);
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                bottom = Math.Min(bottom, y);
                top = Math.Max(top, y);
            }

            areas.Add(new PdfRectangle(left, bottom, right, top));
        }

        return areas;
    }

    internal static bool IntersectsAny(PdfRectangle candidate, ReadOnlySpan<PdfRectangle> targets)
    {
        foreach (PdfRectangle target in targets)
        {
            if (Overlaps(candidate, target))
                return true;
        }

        return false;
    }

    private static bool Overlaps(PdfRectangle candidate, PdfRectangle target)
    {
        if (candidate.IsEmpty)
            return target.Contains(candidate.Center);

        PdfRectangle overlap = candidate.Intersect(target);
        if (overlap.IsEmpty)
            return false;

        // Allow for floating-point roundoff at shared edges only.
        return overlap.Width > 1e-8 && overlap.Height > 1e-8;
    }

    private readonly record struct OverlaySpec(
        PdfRectangle Region,
        PdfColor? FillColor,
        string? OverlayText);
}
