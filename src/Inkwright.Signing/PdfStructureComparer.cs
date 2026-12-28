using Inkwright.Cos;

namespace Inkwright.Signing;

/// <summary>
/// Tells whether a structure tree changed only where it names annotations that were free to come or go.
/// A program that signs a tagged document, or comments on it, tags what it adds, so the tree grows
/// by an element for it, while all that is about the content of the pages has to stay as it was.
/// </summary>
/// <param name="graph">
/// Compares what an element says. A reference to another element has to be compared by identity
/// there, because every element is compared by itself here.
/// </param>
/// <param name="gone">The annotations of the signed revision that were removed and were allowed to.</param>
/// <param name="came">The annotations that are new and were allowed to appear.</param>
internal sealed class PdfStructureComparer(
    PdfGraphComparer graph, IReadOnlyDictionary<PdfObjectId, PdfDictionary> gone, IReadOnlySet<PdfObjectId> came)
{
    /// <summary>How deep the elements around one annotation may be nested.</summary>
    private const int MaxDepth = 8;

    private static readonly PdfName Children = PdfName.Get("K");
    private static readonly PdfName ObjectKey = PdfName.Get("Obj");
    private static readonly PdfName ParentTree = PdfName.Get("ParentTree");
    private static readonly PdfName ParentTreeNextKey = PdfName.Get("ParentTreeNextKey");

    private static readonly PdfName StructTreeRoot = PdfName.Get("StructTreeRoot");

    private readonly Dictionary<PdfDictionary, bool> _aboutAnnotations = [];
    private readonly HashSet<long> _goneKeys = [.. gone.Values
        .Where(annotation => annotation.ContainsKey(PdfName.Get("StructParent")))
        .Select(annotation => annotation.GetInteger(PdfName.Get("StructParent")))];

    /// <summary>Whether the trees of two catalogs are the same but for the elements about these annotations.</summary>
    /// <param name="before">The catalog of the signed revision.</param>
    /// <param name="after">The catalog as it is now.</param>
    internal bool AreTheSame(PdfDictionary before, PdfDictionary after)
    {
        PdfDictionary? was = before.GetDictionary(StructTreeRoot);
        PdfDictionary? now = after.GetDictionary(StructTreeRoot);

        return was is null || now is null
            ? was is null && now is null
            : SameElements(was, now) && SameParents(ReadParents(before), ReadParents(after));
    }

    /// <summary>
    /// Reads the parent tree, which leads from a number that a page or an annotation carries back to
    /// the structure elements of its content (§14.7.5.4).
    /// </summary>
    internal static Dictionary<long, (PdfValue Raw, PdfValue Value)> ReadParents(PdfDictionary catalog)
    {
        Dictionary<long, (PdfValue Raw, PdfValue Value)> entries = [];
        if (catalog.GetDictionary(StructTreeRoot)?.GetDictionary(ParentTree) is not { } root)
            return entries;

        var seen = new HashSet<PdfDictionary>();
        var pending = new Stack<PdfDictionary>([root]);

        while (pending.TryPop(out PdfDictionary? node))
        {
            if (!seen.Add(node))
                continue;

            if (node.GetArray(PdfName.Get("Nums")) is { } numbers)
            {
                for (int i = 0; i + 1 < numbers.Count; i += 2)
                    entries.TryAdd(numbers.GetInteger(i), (numbers[i + 1], numbers.Get(i + 1)));
            }

            if (node.GetArray(PdfName.Get("Kids")) is not { } kids)
                continue;

            for (int i = 0; i < kids.Count; i++)
            {
                if (kids.GetDictionary(i) is { } kid)
                    pending.Push(kid);
            }
        }

        return entries;
    }

    /// <summary>The root of the structure tree of a document and everything in it that has a number.</summary>
    internal static IEnumerable<PdfObjectId> ElementsOf(PdfDictionary catalog)
    {
        if (catalog.GetDictionary(StructTreeRoot) is not { } root)
            yield break;

        if (catalog[StructTreeRoot].IsReference)
            yield return catalog[StructTreeRoot].AsReference;

        var seen = new HashSet<PdfDictionary>();
        var pending = new Stack<PdfDictionary>([root]);

        while (pending.TryPop(out PdfDictionary? element))
        {
            foreach ((PdfValue raw, PdfValue value) in ChildrenOf(element))
            {
                if (value.AsDictionary is not { } child || !seen.Add(child))
                    continue;

                if (raw.IsReference)
                    yield return raw.AsReference;

                pending.Push(child);
            }
        }
    }

    private static IEnumerable<(PdfValue Raw, PdfValue Value)> ChildrenOf(PdfDictionary element)
    {
        PdfValue children = element.Get(Children);
        if (children.AsArray is not { } array)
        {
            if (!children.IsNull)
                yield return (element[Children], children);

            yield break;
        }

        for (int i = 0; i < array.Count; i++)
            yield return (array[i], array.Get(i));
    }

    private bool SameElements(PdfDictionary beforeRoot, PdfDictionary afterRoot)
    {
        var seen = new HashSet<PdfDictionary>();
        var pending = new Stack<(PdfDictionary Before, PdfDictionary After)>([(beforeRoot, afterRoot)]);

        while (pending.TryPop(out (PdfDictionary Before, PdfDictionary After) pair))
        {
            if (!seen.Add(pair.Before))
                continue;

            if (!SameEntries(pair.Before, pair.After))
                return false;

            List<(PdfValue Raw, PdfValue Value)> before = [.. ChildrenOf(pair.Before).Where(child => !IsAboutAnnotations(child.Value, gone.ContainsKey, 0))];
            List<(PdfValue Raw, PdfValue Value)> after = [.. ChildrenOf(pair.After).Where(child => !IsAboutAnnotations(child.Value, came.Contains, 0))];

            if (before.Count != after.Count)
                return false;

            for (int i = 0; i < before.Count; i++)
            {
                if (graph.Compare(before[i].Raw, before[i].Value, after[i].Raw, after[i].Value) != PdfGraphComparer.Outcome.Equal)
                    return false;

                if (before[i].Raw.IsReference && before[i].Value.AsDictionary is { } was && after[i].Value.AsDictionary is { } now)
                    pending.Push((was, now));
            }
        }

        return true;
    }

    private bool SameEntries(PdfDictionary before, PdfDictionary after)
    {
        foreach (PdfName key in before.Keys.ToArray().Union(after.Keys.ToArray()))
        {
            if (key != Children && key != ParentTree && key != ParentTreeNextKey &&
                graph.Compare(before, after, key) != PdfGraphComparer.Outcome.Equal)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether an element leads to nothing but annotations that came or went, and puts no words of
    /// its own in place of content.
    /// </summary>
    private bool IsAboutAnnotations(PdfValue value, Func<PdfObjectId, bool> isOneOfThem, int depth)
    {
        if (depth > MaxDepth || value.AsDictionary is not { } element)
            return false;

        if (_aboutAnnotations.TryGetValue(element, out bool known))
            return known;

        // An element inside itself is damage, and leads to no annotation.
        _aboutAnnotations[element] = false;
        return _aboutAnnotations[element] = LeadsToAnnotations(element, isOneOfThem, depth);
    }

    private bool LeadsToAnnotations(PdfDictionary element, Func<PdfObjectId, bool> isOneOfThem, int depth)
    {
        if (element[ObjectKey] is { IsReference: true } target)
            return isOneOfThem(target.AsReference);

        if (element.ContainsKey(PdfName.Get("ActualText")))
            return false;

        bool any = false;
        foreach ((_, PdfValue child) in ChildrenOf(element))
        {
            if (!IsAboutAnnotations(child, isOneOfThem, depth + 1))
                return false;

            any = true;
        }

        return any;
    }

    /// <summary>New annotations get entries of their own; all others have to lead where they led.</summary>
    private bool SameParents(
        Dictionary<long, (PdfValue Raw, PdfValue Value)> before,
        Dictionary<long, (PdfValue Raw, PdfValue Value)> after)
    {
        foreach ((long key, (PdfValue Raw, PdfValue Value) was) in before)
        {
            if (_goneKeys.Contains(key))
                continue;

            if (!after.TryGetValue(key, out (PdfValue Raw, PdfValue Value) now) ||
                graph.Compare(was.Raw, was.Value, now.Raw, now.Value) != PdfGraphComparer.Outcome.Equal)
            {
                return false;
            }
        }

        return true;
    }
}
