using Inkwright.Cos;
using Inkwright.Diagnostics;
using Inkwright.Forms;

namespace Inkwright.Signing;

/// <summary>
/// Evaluates whether incremental updates appended after a signature's byte range comply with the
/// <c>DocMDP</c> certification permissions (ISO 32000-2 §12.8.2.2) and <c>FieldMDP</c> locks
/// (§12.8.2.4) in effect when the signature was created.
/// </summary>
internal static class PdfModificationVerifier
{
    private const string LeavesOutMore = "The signature leaves out more of the file than its own value.";

    internal static PdfFieldLock? ReadFieldLock(PdfDictionary? fieldDictionary, PdfDictionary signature)
    {
        PdfCertificationLevel? lockPermissions = ReadLockPermissions(fieldDictionary);
        if (fieldDictionary?.GetDictionary(PdfName.Get("Lock")) is { } lockDict &&
            ParseLockDictionary(lockDict, lockPermissions) is { } fromField)
        {
            return fromField;
        }

        if (signature.GetArray(PdfName.Get("Reference")) is not { } references)
            return null;

        for (int i = 0; i < references.Count; i++)
        {
            if (references.GetDictionary(i) is not { } reference ||
                reference.GetName(PdfName.Get("TransformMethod"))?.Value != "FieldMDP")
            {
                continue;
            }

            if (reference.GetDictionary(PdfName.Get("TransformParams")) is { } parameters &&
                ParseLockDictionary(parameters, lockPermissions) is { } fromRef)
            {
                return fromRef;
            }
        }

        return null;
    }

    /// <summary>
    /// What the lock of a signature field allows in the whole document from then on (PDF 2.0). It
    /// holds even where the lock names no field to freeze.
    /// </summary>
    private static PdfCertificationLevel? ReadLockPermissions(PdfDictionary? fieldDictionary) =>
        fieldDictionary?.GetDictionary(PdfName.Get("Lock"))?.GetInteger(PdfName.Get("P")) is { } level and >= 1 and <= 3
            ? (PdfCertificationLevel)level
            : null;

    private static PdfFieldLock? ParseLockDictionary(
        PdfDictionary dictionary,
        PdfCertificationLevel? permissions)
    {
        string? action = dictionary.GetName(PdfName.Get("Action"))?.Value;
        if (action == "All")
            return PdfFieldLock.All() with { Permissions = permissions };

        if (action is not ("Include" or "Exclude"))
            return null;

        if (dictionary.GetArray(PdfName.Get("Fields")) is not { } fieldsArray)
            return null;

        List<string> names = [];
        for (int i = 0; i < fieldsArray.Count; i++)
        {
            if (fieldsArray.Get(i).AsTextString is { Length: > 0 } name)
                names.Add(name);
        }

        if (names.Count == 0)
            return null;

        PdfFieldLock parsed = action == "Include"
            ? PdfFieldLock.Include(names)
            : PdfFieldLock.Exclude(names);
        return parsed with { Permissions = permissions };
    }

    /// <summary>
    /// Reads what a signature says from the revision it covers and compares that revision with the
    /// document as it is now. Nothing about the signature is taken from the current document: an
    /// update can replace the signature dictionary, and with it the rules it sets, without touching
    /// a single covered byte.
    /// </summary>
    /// <param name="document">The document as it is now.</param>
    /// <param name="file">The complete file.</param>
    /// <param name="fieldName">The field of the signature.</param>
    /// <param name="fieldDictionary">The dictionary of that field.</param>
    /// <param name="signature">The signature dictionary.</param>
    /// <param name="parts">The parts of the file the signature covers.</param>
    internal static SignedState Analyze(
        PdfDocument document,
        byte[] file,
        string fieldName,
        PdfDictionary fieldDictionary,
        PdfDictionary signature,
        IReadOnlyList<(long Offset, long Length)> parts)
    {
        PdfSignatureCoverage coverage = PdfSignatureVerifier.FindCoverage(parts, file);
        if (coverage == PdfSignatureCoverage.WholeDocument &&
            !PdfSignatureVerifier.LeavesOutOnlyItsValue(signature, parts, file))
        {
            coverage = PdfSignatureCoverage.LeavesOutMore;
        }

        var current = new SignedState(
            signature,
            PdfSignatureVerifier.ReadCertificationLevel(signature),
            ReadFieldLock(fieldDictionary, signature),
            coverage,
            []);

        if (coverage == PdfSignatureCoverage.WholeDocument)
            return current;

        if (parts.Count < 2)
            return current with { Violations = ["The signature byte range is incomplete."] };

        if (coverage == PdfSignatureCoverage.LeavesOutMore)
            return current with { Violations = [LeavesOutMore] };

        long signedEnd = parts[^1].Offset + parts[^1].Length;
        if (!EndsWithEof(file.AsSpan(0, (int)signedEnd)))
        {
            return current with
            {
                Violations = ["Trailing bytes after the signature do not form a valid incremental revision."],
            };
        }

        PdfDocument revision;
        try
        {
            revision = document.OpenRevision(file, (int)signedEnd);
        }
        catch (Exception)
        {
            return current with { Violations = ["The signed revision prefix could not be parsed as a valid PDF document."] };
        }

        using (revision)
        {
            try
            {
                return Compare(revision, document, file, fieldName, signature, parts, signedEnd) ??
                    current with { Violations = ["The signed revision does not contain the signature."] };
            }
            catch (Exception exception) when (exception is PdfFormatException or PdfResourceLimitException
                or NotSupportedException or InvalidDataException or InvalidOperationException)
            {
                // What cannot be read cannot be shown to be unchanged.
                return current with { Violations = [$"The signed revision could not be compared: {exception.Message}"] };
            }
        }
    }

    private static SignedState? Compare(
        PdfDocument revision,
        PdfDocument document,
        byte[] file,
        string fieldName,
        PdfDictionary signature,
        IReadOnlyList<(long Offset, long Length)> parts,
        long signedEnd)
    {
        if (FindSignature(revision, fieldName, parts) is not { } field)
            return null;

        PdfDictionary signed = field.Inherited(PdfName.Get("V")).AsDictionary!;
        var state = new SignedState(
            signed,
            PdfSignatureVerifier.ReadCertificationLevel(signed),
            ReadFieldLock(field.Dictionary, signed),
            PdfSignatureCoverage.EarlierRevision,
            []);

        if (!PdfSignatureVerifier.LeavesOutOnlyItsValue(signed, parts, file))
            return state with { Coverage = PdfSignatureCoverage.LeavesOutMore, Violations = [LeavesOutMore] };

        // A field lock names the catalog as its data, and from there everything can be reached.
        var graph = new PdfGraphComparer(new HashSet<PdfObjectId> { revision.CatalogId, document.CatalogId });
        List<string> violations = [];

        if (graph.Compare(PdfValue.Dictionary(signed), PdfValue.Dictionary(signature)) != PdfGraphComparer.Outcome.Equal)
            violations.Add("The signature dictionary was replaced after signing.");

        PdfCertificationLevel level = Strictest(
            state.CertificationLevel, ReadLockPermissions(field.Dictionary), CertificationInForce(revision));

        violations.AddRange(PdfRevisionComparer.Compare(
            revision, document, level, state.FieldLock, field.FullName, signedEnd));

        return state with { Violations = violations };
    }

    /// <summary>Finds the signature with this byte range, preferring the field that carries it now.</summary>
    private static PdfFormField? FindSignature(
        PdfDocument revision, string fieldName, IReadOnlyList<(long Offset, long Length)> parts)
    {
        PdfFormField? found = null;

        foreach (PdfFormField field in (IEnumerable<PdfFormField>?)PdfForm.Open(revision) ?? [])
        {
            if (field.Type != PdfFieldType.Signature ||
                field.Inherited(PdfName.Get("V")).AsDictionary?.GetArray(PdfName.Get("ByteRange")) is not { } range ||
                range.Count != parts.Count * 2)
            {
                continue;
            }

            bool same = true;
            for (int i = 0; i < parts.Count; i++)
                same &= range.GetInteger(i * 2) == parts[i].Offset && range.GetInteger((i * 2) + 1) == parts[i].Length;

            if (same && (found is null || field.FullName == fieldName))
                found = field;
        }

        return found;
    }

    /// <summary>
    /// The level the author's certification sets for the whole document (§12.8.6). It binds everyone
    /// who signs after the author, so a later signature is held to it as well.
    /// </summary>
    private static PdfCertificationLevel? CertificationInForce(PdfDocument revision) =>
        revision.Catalog.GetDictionary(PdfName.Get("Perms"))?.GetDictionary(PdfName.Get("DocMDP")) is { } certification
            ? PdfSignatureVerifier.ReadCertificationLevel(certification)
            : null;

    private static PdfCertificationLevel Strictest(params ReadOnlySpan<PdfCertificationLevel?> levels)
    {
        PdfCertificationLevel strictest = PdfCertificationLevel.None;
        foreach (PdfCertificationLevel? level in levels)
        {
            if (level is { } set and not PdfCertificationLevel.None &&
                (strictest == PdfCertificationLevel.None || set < strictest))
            {
                strictest = set;
            }
        }

        return strictest;
    }

    private static bool EndsWithEof(ReadOnlySpan<byte> prefix)
    {
        int end = prefix.Length;
        while (end > 0 && prefix[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            end--;

        return end >= 5 && prefix[..end].EndsWith("%%EOF"u8);
    }

    /// <summary>What a signature said when it was made, and what later updates did against it.</summary>
    /// <param name="Signature">The signature dictionary of the revision it covers.</param>
    /// <param name="CertificationLevel">What the signature certifies, if it is the author's.</param>
    /// <param name="FieldLock">The fields the signature freezes.</param>
    /// <param name="Coverage">What the covered parts of the file leave out.</param>
    /// <param name="Violations">The changes its rules do not allow.</param>
    internal sealed record SignedState(
        PdfDictionary Signature,
        PdfCertificationLevel? CertificationLevel,
        PdfFieldLock? FieldLock,
        PdfSignatureCoverage Coverage,
        IReadOnlyList<string> Violations);
}

/// <summary>What the parts of the file that a signature covers leave out.</summary>
internal enum PdfSignatureCoverage
{
    /// <summary>Something else than the signature's own value.</summary>
    LeavesOutMore,

    /// <summary>The signature's own value and whatever was appended later.</summary>
    EarlierRevision,

    /// <summary>Only the signature's own value.</summary>
    WholeDocument,
}
