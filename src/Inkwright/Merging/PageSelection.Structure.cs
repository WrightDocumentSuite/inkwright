using Inkwright.Cos;

namespace Inkwright.Merging;

internal sealed partial class PageSelection
{
    private void FilterStructure(HashSet<PdfObjectId> excluded, HashSet<int> excludedKeys)
    {
        if (document.Catalog.GetDictionary(PdfNames.StructTreeRoot) is not { } root)
            return;

        PdfValue raw = document.Catalog[PdfNames.StructTreeRoot];
        PdfObjectId owner = raw.IsReference ? raw.AsReference : document.CatalogId;
        HashSet<PdfDictionary> visited = [];
        var (children, changed) = Filter(root[PdfNames.K], owner, false, 0);
        if (changed)
            Edit(root, owner)[PdfNames.K] = children;

        if (root.GetDictionary(PdfNames.ParentTree) is { } tree)
        {
            // The array index is the MCID. Never compact a surviving page's array.
            var entries = PdfNumberTree.EnumerateRaw(tree)
                .Where(entry => !excludedKeys.Contains(entry.Key));
            Edit(root, owner)[PdfNames.ParentTree] = PdfValue.Dictionary(PdfNumberTree.Build(entries));
        }

        if (changed && root.GetDictionary(PdfName.Get("IDTree")) is { } ids)
        {
            var entries = PdfNameTree.EnumerateRaw(ids)
                .Where(entry => document.Resolve(entry.Value).AsDictionary is { } element && !_removed.Contains(element));
            Edit(root, owner)["IDTree"] = PdfValue.Dictionary(PdfNameTree.Build(entries));
        }

        (PdfValue Value, bool Changed) Filter(PdfValue value, PdfObjectId parent, bool omitted, int depth)
        {
            if (depth > 96)
                throw new InvalidOperationException("The structure tree is too deep to select pages safely.");

            PdfObjectId id = value.IsReference ? value.AsReference : parent;
            PdfValue resolved = document.Resolve(value);
            if (resolved.AsArray is { } array)
            {
                var kept = new PdfArray(array.Count);
                bool touched = false;
                foreach (PdfValue item in array)
                {
                    var (child, edited) = Filter(item, id, omitted, depth + 1);
                    touched |= edited;
                    if (!child.IsNull)
                        kept.Add(child);
                }

                if (!touched)
                    return (value, false);
                return (kept.Count == 0 ? PdfValue.Null : PdfValue.Array(kept), true);
            }

            if (resolved.AsDictionary is not { } node)
                return omitted ? (PdfValue.Null, true) : (value, false);

            if (!visited.Add(node))
                throw new InvalidOperationException("The structure tree contains a repeated child.");

            PdfValue page = node[PdfNames.Pg];
            bool outside = page.IsReference ? excluded.Contains(page.AsReference) : omitted;
            if (node[PdfNames.K].IsNull)
            {
                if (!outside)
                    return (value, false);
                _removed.Add(node);
                return (PdfValue.Null, true);
            }

            var (kids, modified) = Filter(node[PdfNames.K], id, outside, depth + 1);
            if (kids.IsNull)
            {
                _removed.Add(node);
                return (PdfValue.Null, true);
            }

            if (!modified && !outside)
                return (value, false);

            // The alternative for a group can describe all its descendants, including omitted ones.
            PdfDictionary copy = Edit(node, id);
            copy[PdfNames.K] = kids;
            if (outside)
                copy.Remove(PdfNames.Pg);
            copy.Remove(PdfNames.ActualText);
            copy.Remove(PdfNames.Alt);
            copy.Remove(PdfName.Get("E"));
            return (value, true);
        }
    }
}
