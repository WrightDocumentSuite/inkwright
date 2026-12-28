using Inkwright.Cos;
using Inkwright.Diagnostics;

namespace Inkwright;

/// <summary>
/// Flattens the page tree of §7.7.3 into the ordered list the model works with, pushing inherited
/// attributes down onto each page so that a page dictionary is self-contained from then on.
/// </summary>
internal sealed class PageTreeWalker
{
    /// <summary>The attributes a page takes from the nodes above it when it states none (Table 30).</summary>
    internal static readonly PdfName[] Inheritable =
        [PdfNames.Resources, PdfNames.MediaBox, PdfNames.CropBox, PdfNames.Rotate];

    private const int MaxPages = 1_000_000;

    private readonly PdfDocument _document;
    private readonly LoadDiagnostics _diagnostics;
    private readonly bool _strict;
    private readonly List<PdfPage> _pages = [];
    private readonly HashSet<int> _visited = [];
    private bool _sound = true;

    private PageTreeWalker(PdfDocument document, LoadDiagnostics diagnostics)
    {
        _document = document;
        _diagnostics = diagnostics;
        _strict = document.Reader?.Recover == false;
    }

    /// <summary>Reads the pages in display order.</summary>
    /// <param name="document">The document being loaded.</param>
    /// <param name="catalog">Its catalog.</param>
    /// <param name="diagnostics">Where to note what had to be repaired.</param>
    /// <param name="sound">Whether the tree is as the specification describes it, so that it can stay in the file.</param>
    internal static List<PdfPage> Collect(
        PdfDocument document, PdfDictionary catalog, LoadDiagnostics diagnostics, out bool sound)
    {
        var walker = new PageTreeWalker(document, diagnostics);
        List<PdfPage> pages = walker._pages;

        PdfValue root = catalog.TryGetRaw(PdfNames.Pages, out PdfValue value) ? value : PdfValue.Null;
        _ = walker.Walk(root, [], 0, PdfObjectId.None);
        sound = walker._sound && root.IsReference && pages.Count > 0;

        if (pages.Count == 0 && document.Reader?.Recover == true)
        {
            List<PdfPage> scanned = ScanForPages(document);
            if (scanned.Count > 0)
            {
                diagnostics.Add(PdfWarningCode.PageTreeRecovered,
                    $"The page tree yielded no pages; {scanned.Count} were found by scanning.");
                return scanned;
            }
        }

        return pages;
    }

    private int Walk(PdfValue node, PdfDictionary? inherited, int depth, PdfObjectId expectedParent)
    {
        if (depth > 64)
        {
            Fault("The page tree exceeds the protected depth limit.");
            return 0;
        }

        if (_pages.Count >= MaxPages)
        {
            Fault($"The page tree exceeds the protected limit of {MaxPages} pages.");
            return 0;
        }

        if (depth > 0 && !node.IsReference)
            Fault("A page tree Kids entry must be an indirect reference.");

        PdfObjectId id = node.IsReference ? node.AsReference : PdfObjectId.None;
        if (id.IsValid && !_visited.Add(id.Number))
        {
            Fault("The page tree contains a cycle or repeated node.");
            _diagnostics.Add(PdfWarningCode.PageTreeCycle, "The page tree revisits a node.", id);
            return 0;
        }

        if (_document.Resolve(node).AsDictionary is not { } dictionary)
        {
            Fault("A page tree entry does not resolve to a dictionary.");
            return 0;
        }

        PdfName? type = dictionary.GetName(PdfNames.Type);
        PdfArray? kids = dictionary.GetArray(PdfNames.Kids);

        if (type != PdfNames.Page && type != PdfNames.Pages)
            Fault("Every page tree node must have Type Page or Pages.");

        if (depth == 0)
        {
            if (type != PdfNames.Pages)
                Fault("The page tree root must have Type Pages.");

            if (dictionary.ContainsKey(PdfNames.Parent))
                Fault("The page tree root must not have a Parent entry.");
        }
        else if (!dictionary.TryGetRaw(PdfNames.Parent, out PdfValue parent) ||
                 !parent.IsReference || parent.AsReference != expectedParent)
        {
            Fault("A page tree node's Parent entry must reference its actual parent.");
        }

        if (type == PdfNames.Page || (kids is null && type != PdfNames.Pages))
        {
            ApplyInherited(dictionary, inherited);

            if (!id.IsValid)
                id = _document.AddObject(PdfValue.Dictionary(dictionary));

            _pages.Add(new PdfPage(_document, id, dictionary));
            return 1;
        }

        if (kids is null)
        {
            Fault("A Pages node has no usable Kids array.");
            return 0;
        }

        PdfValue count = dictionary.Get(PdfNames.Count);
        if (count.Kind != PdfValueKind.Integer || count.AsInteger is < 0 or > MaxPages)
            Fault("A Pages node has no valid Count entry.");

        PdfDictionary? merged = Merge(inherited, dictionary);
        int descendants = 0;
        for (int i = 0; i < kids.Count; i++)
            descendants += Walk(kids[i], merged, depth + 1, id);

        if (descendants != count.AsInteger)
            Fault($"A Pages node declares Count {count.AsInteger}, but has {descendants} descendant pages.");

        return descendants;
    }

    /// <summary>
    /// Deals with a tree that breaks the rules: a strict reader refuses the file, a forgiving one
    /// carries on and remembers that this tree is not one to keep.
    /// </summary>
    private void Fault(string message)
    {
        if (_strict)
            throw new PdfFormatException(message);

        _sound = false;
    }

    private static PdfDictionary? Merge(PdfDictionary? inherited, PdfDictionary node)
    {
        PdfDictionary? merged = null;

        foreach (PdfName key in Inheritable)
        {
            if (!node.TryGetRaw(key, out PdfValue value))
                continue;

            merged ??= inherited?.Clone() ?? new PdfDictionary(Inheritable.Length);
            merged.Set(key, value);
        }

        return merged ?? inherited;
    }

    private static void ApplyInherited(PdfDictionary page, PdfDictionary? inherited)
    {
        if (inherited is null)
            return;

        foreach (PdfName key in Inheritable)
        {
            if (!page.ContainsKey(key) && inherited.TryGetRaw(key, out PdfValue value))
                page.Set(key, value);
        }
    }

    private static List<PdfPage> ScanForPages(PdfDocument document)
    {
        List<PdfPage> pages = [];
        IO.PdfReader reader = document.Reader!;

        foreach (int number in reader.LiveObjectNumbers.Order())
        {
            if (reader.GetObject(number).AsDictionary is not { } dictionary)
                continue;

            if (dictionary.GetName(PdfNames.Type) != PdfNames.Page)
                continue;

            pages.Add(new PdfPage(document, new PdfObjectId(number, reader.GetGeneration(number)), dictionary));
        }

        return pages;
    }
}
