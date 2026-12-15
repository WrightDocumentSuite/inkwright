using Inkwright.Cos;

namespace Inkwright.Merging;

/// <summary>
/// Plans edits to the catalog objects that reference an omitted page or widget. An importer reads
/// the projected dictionaries without mutating its source. In-place operations apply the same edits
/// after preflight, retaining object identity for existing handles and incremental updates.
/// </summary>
internal sealed partial class PageSelection(PdfDocument document)
{
    private readonly Dictionary<PdfDictionary, (PdfObjectId Owner, PdfDictionary Copy)> _edits = [];
    private readonly HashSet<PdfDictionary> _removed = [];

    internal PdfDictionary Project(PdfDictionary original) =>
        _edits.TryGetValue(original, out var edit) ? edit.Copy : original;

    private PdfDictionary Edit(PdfDictionary original, PdfObjectId owner)
    {
        if (_edits.TryGetValue(original, out var edit))
            return edit.Copy;

        var copy = new PdfDictionary(original.Count) { Resolver = document };
        foreach (var entry in original)
            copy.Set(entry.Key, entry.Value);
        _edits.Add(original, (owner, copy));
        return copy;
    }

    internal void Apply()
    {
        foreach (var (original, edit) in _edits)
        {
            foreach (PdfName key in original.Keys.ToArray())
            {
                if (!edit.Copy.ContainsKey(key))
                    original.Remove(key);
            }
            foreach (var entry in edit.Copy)
                original.Set(entry.Key, entry.Value);
            document.MarkChanged(edit.Owner);
        }
    }

    internal static PageSelection? Excluding(PdfDocument source, IEnumerable<PdfPage> pages)
    {
        if (source.Catalog[PdfNames.AcroForm].IsNull && source.Catalog[PdfNames.StructTreeRoot].IsNull)
            return null;

        var selection = new PageSelection(source);
        HashSet<PdfObjectId> excluded = [];
        HashSet<int> excludedKeys = [];
        HashSet<PdfDictionary> widgets = [];
        foreach (PdfPage page in pages)
        {
            excluded.Add(page.Id);
            if (page.Dictionary.GetInteger(PdfNames.StructParents, -1) is >= 0 and <= int.MaxValue)
                excludedKeys.Add((int)page.Dictionary.GetInteger(PdfNames.StructParents));
            if (page.Dictionary.GetArray(PdfNames.Annots) is not { } annotations)
                continue;
            for (int i = 0; i < annotations.Count; i++)
            {
                if (annotations.GetDictionary(i) is not { } annotation)
                    continue;
                if (annotation.GetInteger(PdfNames.StructParent, -1) is >= 0 and <= int.MaxValue)
                    excludedKeys.Add((int)annotation.GetInteger(PdfNames.StructParent));
                if (annotation.GetName(PdfNames.Subtype) == PdfNames.Widget)
                    widgets.Add(annotation);
            }
        }

        if (excluded.Count == 0)
            return null;
        selection.FilterFields(widgets, excluded);
        selection.FilterStructure(excluded, excludedKeys);
        return selection;
    }

    internal static PageSelection? ForRedaction(PdfPage page, PdfRectangle[] regions)
    {
        HashSet<PdfDictionary> widgets = [];
        foreach (var annotation in page.Annotations)
        {
            if (annotation.Type == Annotations.PdfAnnotationType.Widget &&
                Redaction.PdfRedactor.IntersectsAny(annotation.Rectangle, regions))
                widgets.Add(annotation.Dictionary);
        }

        if (widgets.Count == 0)
            return null;

        var selection = new PageSelection(page.Document);
        selection.FilterFields(widgets, null);
        return selection;
    }

    private void FilterFields(HashSet<PdfDictionary> widgets, HashSet<PdfObjectId>? excluded)
    {
        if (document.Catalog.GetDictionary(PdfNames.AcroForm) is not { } form)
            return;
        bool redacting = excluded is null;
        if (redacting && !form["XFA"].IsNull)
            throw new PdfRedactionException("The selected widget may also hold a value in an XFA data set.");

        if (form.GetArray(PdfNames.Fields) is not { } fields)
            return;

        PdfValue raw = document.Catalog[PdfNames.AcroForm];
        PdfObjectId owner = raw.IsReference ? raw.AsReference : document.CatalogId;
        HashSet<PdfDictionary> visited = [];
        PdfArray kept = Filter(fields, owner, 0);
        if (kept.Count != fields.Count)
            Edit(form, owner)[PdfNames.Fields] = PdfValue.Array(kept);

        if (form.GetArray(PdfName.Get("CO")) is { } order)
        {
            var retained = new PdfArray();
            for (int i = 0; i < order.Count; i++)
            {
                if (order.GetDictionary(i) is not { } field || !_removed.Contains(field))
                    retained.Add(order[i]);
            }
            if (retained.Count != order.Count)
                Edit(form, owner)["CO"] = retained.Count == 0 ? PdfValue.Null : PdfValue.Array(retained);
        }

        PdfArray Filter(PdfArray entries, PdfObjectId parent, int depth)
        {
            var result = new PdfArray(entries.Count) { Resolver = document };
            for (int i = 0; i < entries.Count; i++)
            {
                PdfValue entry = entries[i];
                if (entries.GetDictionary(i) is not { } field)
                    continue;

                if (depth > 64 || !visited.Add(field))
                {
                    if (redacting)
                        throw new PdfRedactionException("The form field tree cannot be checked for shared widgets.");
                    throw new InvalidOperationException("The form field tree contains a repeated or excessively deep field.");
                }

                PdfObjectId id = entry.IsReference ? entry.AsReference : parent;
                bool drop = widgets.Contains(field) || (field[PdfNames.P].IsReference &&
                    excluded?.Contains(field[PdfNames.P].AsReference) == true);
                if (!drop && field.GetArray(PdfNames.Kids) is { Count: > 0 } children)
                {
                    PdfArray remaining = Filter(children, id, depth + 1);
                    drop = remaining.Count == 0;
                    if (!drop && remaining.Count != children.Count)
                    {
                        // A terminal field shares one value among all its unnamed widgets.
                        if (redacting && children.Any(child => document.Resolve(child).AsDictionary is { } widget &&
                            widget.GetName(PdfNames.Subtype) == PdfNames.Widget && widget[PdfNames.T].IsNull))
                            throw new PdfRedactionException("A selected field still has a widget outside the redaction area.");
                        Edit(field, id)[PdfNames.Kids] = PdfValue.Array(remaining);
                    }
                }

                if (drop)
                    _removed.Add(field);
                else
                    result.Add(entry);
            }
            return result;
        }
    }
}
