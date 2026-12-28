using Inkwright.Annotations;
using Inkwright.Cos;
using Inkwright.Forms;

namespace Inkwright.Signing;

/// <summary>
/// Compares the revision a signature covers with the document as it stands now and names every
/// difference its rules do not allow. The comparison goes the other way round from looking for known
/// kinds of damage: everything has to be the same, except for what the rules let change.
/// </summary>
/// <remarks>
/// Pages, annotations, form fields and structure elements are compared one by one, because what may
/// change depends on which of them it is. Wherever anything else refers to one of them, only the identity counts.
/// </remarks>
internal sealed class PdfRevisionComparer
{
    private const int MaxDepth = 32;

    private static readonly PdfName Annots = PdfName.Get("Annots");
    private static readonly PdfName Appearance = PdfName.Get("AP");
    private static readonly PdfName Contents = PdfName.Get("Contents");
    private static readonly PdfName FieldFlags = PdfName.Get("Ff");
    private static readonly PdfName FieldType = PdfName.Get("FT");
    private static readonly PdfName Kids = PdfName.Get("Kids");
    private static readonly PdfName Lock = PdfName.Get("Lock");
    private static readonly PdfName Normal = PdfName.Get("N");
    private static readonly PdfName PartialName = PdfName.Get("T");
    private static readonly PdfName Resources = PdfName.Get("Resources");
    private static readonly PdfName SecurityStore = PdfName.Get("DSS");
    private static readonly PdfName Value = PdfName.Get("V");

    /// <summary>Page entries with a check of their own, or that say nothing about the page itself.</summary>
    private static readonly HashSet<PdfName> PageKeysElsewhere = Names(
        "Type", "Parent", "Annots", "Contents", "MediaBox", "CropBox", "Rotate", "LastModified");

    /// <summary>
    /// Catalog entries with a check of their own, and the ones an update that changes nothing still
    /// writes: the version, the extensions it declares, validation data (§12.8.4) and the metadata
    /// packet, which programs rewrite on every save and no page shows.
    /// </summary>
    private static readonly HashSet<PdfName> CatalogKeysElsewhere = Names(
        "Type", "Pages", "AcroForm", "StructTreeRoot", "DSS", "Extensions", "Version", "Metadata");

    private static readonly HashSet<PdfName> FormKeysElsewhere = Names("Fields", "SigFlags", "DR", "XFA");

    /// <summary>Entries that tie a field into the document or date it, and are not part of what it is.</summary>
    private static readonly HashSet<PdfName> FieldKeysElsewhere = Names("Parent", "Kids", "P", "M", "StructParent");

    /// <summary>The entries that tie a field to its parent and its page, which are the same only when they name the same object.</summary>
    private static readonly PdfName[] TyingKeys = [PdfName.Get("Parent"), PdfName.Get("P")];

    /// <summary>What a field takes from its ancestors when it does not say so itself (§12.7.4.1).</summary>
    private static readonly PdfName[] InheritedFieldKeys =
        [FieldType, FieldFlags, Value, PdfName.Get("DV"), PdfName.Get("Opt"), PdfName.Get("MaxLen"), PdfName.Get("DA"), PdfName.Get("Q")];

    /// <summary>What filling a field in changes besides its value and its look.</summary>
    private static readonly HashSet<PdfName> FillingKeys = Names("AS", "F", "DA", "Q");

    /// <summary>What signing an empty signature field that was already there writes into it.</summary>
    private static readonly HashSet<PdfName> SigningKeys = Names("V", "AP", "AS", "F", "DA", "DR", "MK");

    private readonly PdfDocument _before;
    private readonly PdfDocument _after;
    private readonly PdfForm? _beforeForm;
    private readonly PdfForm? _afterForm;
    private readonly PdfCertificationLevel _level;
    private readonly bool _certified;
    private readonly string _since;
    private readonly PdfFieldLock? _lock;
    private readonly string _signatureField;
    private readonly long _signedLength;

    private readonly PdfGraphComparer _graph;
    private readonly HashSet<PdfObjectId> _comparedOnTheirOwn = [];
    private readonly HashSet<PdfObjectId> _fields = [];
    private readonly HashSet<PdfObjectId> _newWidgets = [];
    private readonly HashSet<PdfObjectId> _reportedWidgets = [];
    private readonly HashSet<PdfDictionary> _visited = [];
    private readonly List<string> _violations = [];
    private Dictionary<long, (PdfValue Raw, PdfValue Value)>? _beforeParents;
    private Dictionary<long, (PdfValue Raw, PdfValue Value)>? _afterParents;

    private PdfRevisionComparer(
        PdfDocument before,
        PdfDocument after,
        PdfCertificationLevel level,
        PdfFieldLock? fieldLock,
        string signatureField,
        long signedLength)
    {
        _before = before;
        _after = after;
        _beforeForm = PdfForm.Open(before);
        _afterForm = PdfForm.Open(after);
        _certified = level != PdfCertificationLevel.None;
        _level = _certified ? level : PdfCertificationLevel.FormFillingAndAnnotations;
        _since = _certified ? $"after certification ({level})" : "after signing";
        _lock = fieldLock;
        _signatureField = signatureField;
        _signedLength = signedLength;
        _graph = new PdfGraphComparer(_comparedOnTheirOwn);
    }

    /// <summary>Names every change that the rules in force do not allow.</summary>
    /// <param name="before">The revision the signature covers.</param>
    /// <param name="after">The document as it is now.</param>
    /// <param name="level">
    /// What may change in the document as a whole. <c>None</c> when nothing says; then a reader expects
    /// what every signature implies: that people go on filling, signing and commenting on this
    /// document, not that it turns into another one.
    /// </param>
    /// <param name="fieldLock">The fields the signature freezes, if it does.</param>
    /// <param name="signatureField">The field of the signature.</param>
    /// <param name="signedLength">Where the signed revision ends in the file.</param>
    internal static List<string> Compare(
        PdfDocument before,
        PdfDocument after,
        PdfCertificationLevel level,
        PdfFieldLock? fieldLock,
        string signatureField,
        long signedLength)
    {
        var comparer = new PdfRevisionComparer(before, after, level, fieldLock, signatureField, signedLength);
        comparer.Run();
        return comparer._violations;
    }

    private void Run()
    {
        CollectObjectsComparedOnTheirOwn(_before, _beforeForm);
        CollectObjectsComparedOnTheirOwn(_after, _afterForm);

        // Fields go first: they decide which new widgets the pages may show.
        CompareFields(FieldArray(_beforeForm), FieldArray(_afterForm), string.Empty, inExistingField: false, 0);
        CompareFormDictionary();
        ComparePages();
        CompareCatalog();
        CompareInformation();
    }

    private void CollectObjectsComparedOnTheirOwn(PdfDocument document, PdfForm? form)
    {
        _comparedOnTheirOwn.Add(document.CatalogId);
        _comparedOnTheirOwn.Add(document.PageTreeRootId);
        _comparedOnTheirOwn.UnionWith(PdfStructureComparer.ElementsOf(document.Catalog));

        foreach (PdfPage page in document.Pages)
        {
            _comparedOnTheirOwn.Add(page.Id);
            if (page.Dictionary.GetArray(Annots) is not { } annotations)
                continue;

            foreach (PdfValue entry in annotations)
            {
                if (entry.IsReference)
                    _comparedOnTheirOwn.Add(entry.AsReference);
            }
        }

        var seen = new HashSet<PdfDictionary>();
        var pending = new Stack<PdfArray>([FieldArray(form)]);

        while (pending.TryPop(out PdfArray? nodes))
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes.GetDictionary(i) is not { } node || !seen.Add(node))
                    continue;

                if (nodes[i].IsReference)
                {
                    _fields.Add(nodes[i].AsReference);
                    _comparedOnTheirOwn.Add(nodes[i].AsReference);
                }

                if (node.GetArray(Kids) is { } kids)
                    pending.Push(kids);
            }
        }
    }

    // ---------------------------------------------------------------- form fields

    private static PdfArray FieldArray(PdfForm? form) => form?.Root.GetArray(PdfName.Get("Fields")) ?? new PdfArray();

    /// <summary>
    /// Compares two lists of fields or widgets. An incremental update keeps the number of every
    /// object it does not remove, so a field is recognised by that number and not by its name,
    /// which two fields can share.
    /// </summary>
    private void CompareFields(PdfArray before, PdfArray after, string prefix, bool inExistingField, int depth)
    {
        if (depth > MaxDepth)
            return;

        var current = new Counterparts(ReadNodes(after, prefix));

        foreach (FieldNode was in ReadNodes(before, prefix))
        {
            if (!current.TryTake(was.Id, out FieldNode now))
            {
                string what = depth > 0 && !was.Dictionary.ContainsKey(PartialName) ? "The widget of form field" : "Form field";
                _violations.Add(IsLocked(was.Name)
                    ? $"Locked form field '{was.Name}' was removed after signing."
                    : $"{what} '{was.Name}' was removed {_since}.");

                continue;
            }

            // A tree that leads back into itself is damage; each field is compared once.
            if (!_visited.Add(was.Dictionary))
                continue;

            CompareField(was, now);
            CompareFields(
                was.Dictionary.GetArray(Kids) ?? new PdfArray(),
                now.Dictionary.GetArray(Kids) ?? new PdfArray(),
                now.Name,
                inExistingField: !HasNamedKids(was.Dictionary),
                depth + 1);
        }

        foreach (FieldNode node in current.Remaining)
            CheckNewField(node, inExistingField, depth);
    }

    private static List<FieldNode> ReadNodes(PdfArray array, string prefix)
    {
        List<FieldNode> nodes = [];
        for (int i = 0; i < array.Count; i++)
        {
            if (array.GetDictionary(i) is not { } dictionary)
                continue;

            string partial = dictionary.GetTextString(PartialName) ?? string.Empty;
            string name = prefix.Length == 0 ? partial : partial.Length == 0 ? prefix : prefix + "." + partial;
            nodes.Add(new FieldNode(array[i].IsReference ? array[i].AsReference : PdfObjectId.None, dictionary, name));
        }

        return nodes;
    }

    private static bool HasNamedKids(PdfDictionary node)
    {
        if (node.GetArray(Kids) is not { } kids)
            return false;

        for (int i = 0; i < kids.Count; i++)
        {
            if (kids.GetDictionary(i)?.ContainsKey(PartialName) == true)
                return true;
        }

        return false;
    }

    private bool IsLocked(string name) => name != _signatureField && _lock?.IsFieldLocked(name) == true;

    private void CompareField(FieldNode was, FieldNode now)
    {
        bool locked = IsLocked(was.Name);
        var before = new PdfFormField(_beforeForm!, was.Id, was.Dictionary, was.Name);
        var after = new PdfFormField(_afterForm!, now.Id, now.Dictionary, now.Name);
        List<PdfName> changed = [];

        foreach (PdfName key in KeysOf(was.Dictionary, now.Dictionary))
        {
            if (!FieldKeysElsewhere.Contains(key) &&
                !Same(was.Dictionary, now.Dictionary, key) &&
                !MayChange(before, after, key, locked))
            {
                changed.Add(key);
            }
        }

        changed.AddRange(TyingKeys.Where(key => was.Dictionary[key].IsReference && was.Dictionary[key] != now.Dictionary[key]));

        // What a locked field takes from above is as much a part of it as what it says itself.
        if (locked && !HasNamedKids(was.Dictionary))
        {
            foreach (PdfName key in InheritedFieldKeys)
            {
                if (!was.Dictionary.ContainsKey(key) && !now.Dictionary.ContainsKey(key) &&
                    _graph.Compare(before.Inherited(key), after.Inherited(key)) != PdfGraphComparer.Outcome.Equal)
                {
                    changed.Add(key);
                }
            }
        }

        if (changed.Count == 0)
            return;

        string entries = string.Join(", ", changed.Select(key => "/" + key.Value));
        _violations.Add(locked
            ? $"Locked form field '{was.Name}' was modified after signing ({entries})."
            : $"Form field '{was.Name}' was modified {_since}: {entries}.");
    }

    private bool MayChange(PdfFormField before, PdfFormField after, PdfName key, bool locked)
    {
        // Signing with a field lock marks the fields it freezes as read-only.
        if (key == FieldFlags && _level != PdfCertificationLevel.NoChanges && after.Flags == (before.Flags | 1))
            return true;

        if (locked)
            return false;

        if (before.Type == PdfFieldType.Signature)
            return before.Inherited(Value).IsNull && IsNewSignature(after) && MayChangeWhenSigning(before, key);

        if (_level == PdfCertificationLevel.NoChanges)
            return false;

        if (FillingKeys.Contains(key))
            return true;

        // The colours and the caption a widget is drawn with. On a button they are what it says.
        if (key.Value == "MK" && _level == PdfCertificationLevel.FormFillingAndAnnotations && before.Type != PdfFieldType.PushButton)
            return true;

        return before.Type switch
        {
            PdfFieldType.Text => key == Value || key.Value == "RV" ||
                (key == Appearance && ShowsItsValue(before, after)),
            PdfFieldType.ComboBox or PdfFieldType.ListBox => key == Value || key.Value is "I" or "TI" ||
                (key == Appearance && ShowsItsValue(before, after)),

            // Ticking a box only picks another of the looks it has. A box without any gets them now.
            PdfFieldType.CheckBox or PdfFieldType.RadioButton => key == Value ||
                (key == Appearance && before.Dictionary.GetDictionary(Appearance)?.ContainsKey(Normal) != true),
            _ => false,
        };
    }

    private bool MayChangeWhenSigning(PdfFormField before, PdfName key) => _level == PdfCertificationLevel.NoChanges
        ? key == Value
        : SigningKeys.Contains(key) || (key == Lock && !before.Dictionary.ContainsKey(Lock));

    /// <summary>
    /// Whether the value of a field is a signature made after this one. A signature copied from
    /// another field, or one that ends inside the revision signed here, was not.
    /// </summary>
    private bool IsNewSignature(PdfFormField field)
    {
        if (field.Inherited(Value).AsDictionary is not { } signature ||
            signature.Get(Contents).AsStringBytes.IsEmpty ||
            signature.GetArray(PdfName.Get("ByteRange")) is not { Count: >= 2 } range ||
            range.GetInteger(range.Count - 2) < _signedLength)
        {
            return false;
        }

        return _level != PdfCertificationLevel.NoChanges ||
            (PdfSignatureVerifier.IsDocumentTimestamp(signature) && !IsVisible(field));
    }

    private static bool IsVisible(PdfFormField field) => field.Widgets.Any(widget =>
        widget.GetDictionary(Appearance)?.ContainsKey(Normal) == true &&
        (widget.GetInteger(PdfName.Get("F")) & 2) == 0 &&
        !PdfRectangle.FromArray(widget.GetArray(PdfName.Get("Rect"))).IsEmpty);

    /// <summary>
    /// Whether a new look of a field still shows what the field holds. A program that fills a form
    /// may draw every field again in its own way; the text has to stay what it was or be the value.
    /// </summary>
    private bool ShowsItsValue(PdfFormField before, PdfFormField after)
    {
        PdfDictionary? looks = after.Dictionary.GetDictionary(Appearance);

        if (before.IsPassword || looks?.ContainsKey(Normal) != true ||
            _graph.Compare(before.Inherited(Value), after.Inherited(Value)) != PdfGraphComparer.Outcome.Equal)
        {
            return true;
        }

        if (looks.GetStream(Normal) is not { } drawing)
            return false;

        if (FieldLook.Read(_after, drawing) is not { } shown)
            return false;

        if (before.Dictionary.GetDictionary(Appearance)?.GetStream(Normal) is { } earlier &&
            shown == FieldLook.Read(_before, earlier))
        {
            return true;
        }

        return after.Type == PdfFieldType.ListBox
            ? FieldLook.ShowsOptionsOf(after, shown)
            : FieldLook.ShowsValueOf(after, shown);
    }

    /// <summary>
    /// Checks a field that was not there. Only a signature may appear, or a branch that leads to
    /// one; under a certification that allows nothing, only a document timestamp nobody sees. Where
    /// nobody certified the document, the place for the next signature may be prepared as well.
    /// </summary>
    private void CheckNewField(FieldNode node, bool inExistingField, int depth)
    {
        if (depth > MaxDepth || !_visited.Add(node.Dictionary))
            return;

        if (HasNamedKids(node.Dictionary))
        {
            foreach (FieldNode kid in ReadNodes(node.Dictionary.GetArray(Kids)!, node.Name))
                CheckNewField(kid, inExistingField: false, depth + 1);

            return;
        }

        bool locked = IsLocked(node.Name);
        var field = new PdfFormField(_afterForm!, node.Id, node.Dictionary, node.Name);
        PdfObjectId[] widgets = [.. field.WidgetEntries().Select(entry => entry.Owner)];

        // Another widget of an existing field would show its value, or a signature, a second time.
        bool allowed = !inExistingField &&
            field.Type == PdfFieldType.Signature &&
            (IsNewSignature(field) || (!_certified && field.Inherited(Value).IsNull)) &&
            field.Widgets.All(widget => !widget.ContainsKey(PdfName.Get("A")) && !widget.ContainsKey(PdfName.Get("AA"))) &&
            (!locked || (field.Inherited(Value).AsDictionary is { } value && PdfSignatureVerifier.IsDocumentTimestamp(value)));

        if (allowed)
        {
            _newWidgets.UnionWith(widgets);
            return;
        }

        _violations.Add(locked
            ? $"Locked form field '{node.Name}' was added after signing."
            : $"Form field '{node.Name}' was added {_since}.");

        _reportedWidgets.UnionWith(widgets);
    }

    /// <summary>
    /// Compares what the form says about all its fields at once. Filling may bring fonts for the
    /// new values, never replace one that the existing fields already use.
    /// </summary>
    private void CompareFormDictionary()
    {
        PdfDictionary before = _beforeForm?.Root ?? new PdfDictionary();
        PdfDictionary after = _afterForm?.Root ?? new PdfDictionary();
        bool filling = _level != PdfCertificationLevel.NoChanges;

        foreach (PdfName key in KeysOf(before, after))
        {
            if (FormKeysElsewhere.Contains(key) || Same(before, after, key))
                continue;

            bool allowed = filling && (key.Value == "NeedAppearances" ||
                (key.Value is "DA" or "Q" && !before.ContainsKey(key)));

            if (!allowed)
                _violations.Add($"The form entry /{key.Value} changed {_since}.");
        }

        PdfName resources = PdfName.Get("DR");
        if (!Same(before, after, resources) && !(filling && OnlyAdds(before.GetDictionary(resources), after.GetDictionary(resources))))
            _violations.Add($"The form entry /DR changed {_since}.");

        PdfName xfa = PdfName.Get("XFA");
        if (!Same(before, after, xfa) && !(filling && OnlyChangesTheData(before.GetArray(xfa), after.GetArray(xfa))))
            _violations.Add($"The form entry /XFA changed {_since}.");
    }

    private bool OnlyAdds(PdfDictionary? before, PdfDictionary? after)
    {
        if (before is null)
            return true;

        if (after is null)
            return false;

        foreach (PdfName category in before.Keys.ToArray())
        {
            if (Same(before, after, category))
                continue;

            if (before.GetDictionary(category) is not { } was || after.GetDictionary(category) is not { } now)
                return false;

            foreach (PdfName name in was.Keys.ToArray())
            {
                if (!Same(was, now, name))
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The XFA description of a form is a list of named packets. Filling the form in changes the one
    /// with the data; the template is what the form looks like and has to stay.
    /// </summary>
    private bool OnlyChangesTheData(PdfArray? before, PdfArray? after)
    {
        if (before is null || after is null || before.Count != after.Count)
            return false;

        for (int i = 0; i < before.Count; i++)
        {
            bool data = i > 0 && (i & 1) == 1 && before.Get(i - 1).AsTextString is "datasets" or "form";
            if (!data && _graph.Compare(before[i], before.Get(i), after[i], after.Get(i)) != PdfGraphComparer.Outcome.Equal)
                return false;
        }

        return true;
    }

    // ---------------------------------------------------------------- pages

    private void ComparePages()
    {
        if (_before.Pages.Count != _after.Pages.Count)
        {
            _violations.Add($"The number of pages changed from {_before.Pages.Count} to {_after.Pages.Count} {_since}.");
            return;
        }

        for (int i = 0; i < _before.Pages.Count; i++)
        {
            ComparePage(i + 1, _before.Pages[i], _after.Pages[i]);
            CompareAnnotations(i + 1, _before.Pages[i], _after.Pages[i]);
        }
    }

    /// <summary>
    /// A page's content stream only names what it draws. The forms, images and fonts behind those
    /// names decide what actually appears, so changing one changes the page as surely as editing its
    /// content stream does, and the rest of the page's entries can make it act on its own.
    /// </summary>
    private void ComparePage(int number, PdfPage before, PdfPage after)
    {
        if (before.MediaBox != after.MediaBox || before.CropBox != after.CropBox || before.Rotation != after.Rotation)
            _violations.Add($"Page {number} geometry changed {_since}.");

        if (!before.GetContent().AsSpan().SequenceEqual(after.GetContent()))
            _violations.Add($"Page {number} content stream changed {_since}.");

        foreach (PdfName key in KeysOf(before.Dictionary, after.Dictionary))
        {
            if (PageKeysElsewhere.Contains(key))
                continue;

            // The tab order of a page that never had one is written along with a new widget or comment.
            if (key.Value == "Tabs" && !before.Dictionary.ContainsKey(key) &&
                (_level == PdfCertificationLevel.FormFillingAndAnnotations || ShowsNewWidget(after)))
            {
                continue;
            }

            if (key.Value == "StructParents" && LeadToTheSameElements(before, after))
                continue;

            PdfGraphComparer.Outcome outcome = _graph.Compare(before.Dictionary, after.Dictionary, key);
            if (outcome == PdfGraphComparer.Outcome.Different)
                _violations.Add($"Page {number} /{key.Value} changed {_since}.");
            else if (outcome == PdfGraphComparer.Outcome.TooLargeToCompare)
                _violations.Add($"Page {number} /{key.Value} is too large to confirm that nothing changed {_since}.");
        }
    }

    private bool ShowsNewWidget(PdfPage page) =>
        page.Dictionary.GetArray(Annots)?.Any(entry => entry.IsReference && _newWidgets.Contains(entry.AsReference)) == true;

    /// <summary>
    /// Whether the marked content of a page belongs to the same structure elements. The number that
    /// leads there says nothing by itself, and a page without marked content may get one.
    /// </summary>
    private bool LeadToTheSameElements(PdfPage before, PdfPage after)
    {
        _beforeParents ??= PdfStructureComparer.ReadParents(_before.Catalog);
        _afterParents ??= PdfStructureComparer.ReadParents(_after.Catalog);

        PdfName key = PdfName.Get("StructParents");
        return _graph.Compare(
            before.Dictionary.ContainsKey(key) ? _beforeParents.GetValueOrDefault(before.Dictionary.GetInteger(key)).Value : PdfValue.Null,
            after.Dictionary.ContainsKey(key) ? _afterParents.GetValueOrDefault(after.Dictionary.GetInteger(key)).Value : PdfValue.Null)
            == PdfGraphComparer.Outcome.Equal;
    }

    private void CompareAnnotations(int page, PdfPage before, PdfPage after)
    {
        var current = new Counterparts(ReadNodes(after.Dictionary.GetArray(Annots) ?? new PdfArray(), string.Empty));
        bool comments = _level == PdfCertificationLevel.FormFillingAndAnnotations;
        bool countChanged = false;

        foreach (FieldNode was in ReadNodes(before.Dictionary.GetArray(Annots) ?? new PdfArray(), string.Empty))
        {
            bool free = comments && !IsWidget(was.Dictionary);

            if (!current.TryTake(was.Id, out FieldNode now))
            {
                if (IsWidget(was.Dictionary))
                    _violations.Add($"Page {page} lost the widget of a form field {_since}.");
                else
                    countChanged |= !free;

                continue;
            }

            // The widget of a field was compared with its field. A comment may be edited where the
            // level says so, but not turned into a widget that no field accounts for.
            if (_fields.Contains(was.Id) || (free && !IsWidget(now.Dictionary)))
                continue;

            if (!SameAnnotation(was.Dictionary, now.Dictionary))
            {
                string subtype = was.Dictionary.GetName(PdfName.Get("Subtype"))?.Value ?? string.Empty;
                _violations.Add($"Page {page} annotation '{subtype}' was modified {_since}.");
            }
        }

        foreach (FieldNode now in current.Remaining)
        {
            if (!IsWidget(now.Dictionary))
                countChanged |= !comments;
            else if (!_newWidgets.Contains(now.Id) && !_reportedWidgets.Contains(now.Id))
                _violations.Add($"Page {page} shows a new widget {_since} that belongs to no signature field.");
        }

        if (countChanged)
            _violations.Add($"Page {page} annotations were added or removed {_since}.");
    }

    private static bool IsWidget(PdfDictionary annotation) =>
        annotation.GetName(PdfName.Get("Subtype"))?.Value == "Widget";

    private bool SameAnnotation(PdfDictionary before, PdfDictionary after)
    {
        foreach (PdfName key in KeysOf(before, after))
        {
            if (key.Value is not ("P" or "Parent") && !Same(before, after, key))
                return false;
        }

        return true;
    }

    // ---------------------------------------------------------------- the rest of the document

    /// <summary>
    /// The catalog can make a document act or read differently without touching a page: a script on
    /// opening, layers, named scripts, attachments, the outline.
    /// </summary>
    private void CompareCatalog()
    {
        foreach (PdfName key in KeysOf(_before.Catalog, _after.Catalog))
        {
            if (!CatalogKeysElsewhere.Contains(key) && !Same(_before.Catalog, _after.Catalog, key))
                _violations.Add($"The document catalog entry /{key.Value} changed {_since}.");
        }

        // Validation data may be added at any level. What a signature was checked with may not go away.
        if (_before.Catalog.GetDictionary(SecurityStore) is not null && _after.Catalog.GetDictionary(SecurityStore) is null)
            _violations.Add($"The validation data (/DSS) was removed {_since}.");

        // Signatures bring elements of their own, and so do comments, which take them along when they go.
        var came = new HashSet<PdfObjectId>(_newWidgets);
        Dictionary<PdfObjectId, PdfDictionary> gone = [];

        if (_level == PdfCertificationLevel.FormFillingAndAnnotations)
        {
            Dictionary<PdfObjectId, PdfDictionary> earlier = CommentsOf(_before);
            Dictionary<PdfObjectId, PdfDictionary> current = CommentsOf(_after);

            came.UnionWith(current.Keys.Where(id => !earlier.ContainsKey(id)));
            gone = earlier.Where(comment => !current.ContainsKey(comment.Key)).ToDictionary();
        }

        if (!new PdfStructureComparer(_graph, gone, came).AreTheSame(_before.Catalog, _after.Catalog))
            _violations.Add($"The structure tree changed {_since}.");
    }

    private static Dictionary<PdfObjectId, PdfDictionary> CommentsOf(PdfDocument document)
    {
        Dictionary<PdfObjectId, PdfDictionary> comments = [];
        foreach (PdfPage page in document.Pages)
        {
            foreach (FieldNode annotation in ReadNodes(page.Dictionary.GetArray(Annots) ?? new PdfArray(), string.Empty))
            {
                if (annotation.Id != PdfObjectId.None && !IsWidget(annotation.Dictionary))
                    comments.TryAdd(annotation.Id, annotation.Dictionary);
            }
        }

        return comments;
    }

    /// <summary>
    /// Compares what the information dictionary said. An update may date itself, name the program
    /// that wrote it, and fill in what was missing.
    /// </summary>
    private void CompareInformation()
    {
        if (_before.Trailer.GetDictionary(PdfName.Get("Info")) is not { } before)
            return;

        PdfDictionary after = _after.Trailer.GetDictionary(PdfName.Get("Info")) ?? new PdfDictionary();
        foreach (PdfName key in before.Keys.ToArray())
        {
            if (key.Value is "ModDate" or "Producer" || Same(before, after, key))
                continue;

            if (before.GetTextString(key) is not { } text || text != after.GetTextString(key))
                _violations.Add($"The document information entry /{key.Value} changed {_since}.");
        }
    }

    // ---------------------------------------------------------------- helpers

    private bool Same(PdfDictionary before, PdfDictionary after, PdfName key) =>
        _graph.Compare(before, after, key) == PdfGraphComparer.Outcome.Equal;

    private static List<PdfName> KeysOf(PdfDictionary before, PdfDictionary after)
    {
        List<PdfName> keys = [.. before.Keys];
        foreach (PdfName key in after.Keys)
        {
            if (!before.ContainsKey(key))
                keys.Add(key);
        }

        return keys;
    }

    private static HashSet<PdfName> Names(params string[] names) => [.. names.Select(PdfName.Get)];

    private readonly record struct FieldNode(PdfObjectId Id, PdfDictionary Dictionary, string Name);

    /// <summary>
    /// The entries of a list as it is now, handed out by object number. Entries written straight
    /// into the list have no number and are handed out in order.
    /// </summary>
    private sealed class Counterparts
    {
        private readonly List<FieldNode> _nodes;
        private readonly bool[] _taken;
        private readonly Dictionary<PdfObjectId, Queue<int>> _byId = [];

        internal Counterparts(List<FieldNode> nodes)
        {
            _nodes = nodes;
            _taken = new bool[nodes.Count];

            for (int i = 0; i < nodes.Count; i++)
            {
                if (!_byId.TryGetValue(nodes[i].Id, out Queue<int>? places))
                    _byId[nodes[i].Id] = places = new Queue<int>();

                places.Enqueue(i);
            }
        }

        internal IEnumerable<FieldNode> Remaining => _nodes.Where((_, index) => !_taken[index]);

        internal bool TryTake(PdfObjectId id, out FieldNode node)
        {
            node = default;
            if (!_byId.TryGetValue(id, out Queue<int>? places) || !places.TryDequeue(out int index))
                return false;

            _taken[index] = true;
            node = _nodes[index];
            return true;
        }
    }
}
