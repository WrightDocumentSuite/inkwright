using System.Diagnostics.CodeAnalysis;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Inkwright.Cos;
using Inkwright.Forms;
using Inkwright.Syntax;

namespace Inkwright.Signing;

/// <summary>What checking one signature found.</summary>
/// <param name="FieldName">The name of the signature field.</param>
/// <param name="IsIntact">Whether the bytes the signature covers still hash to what it says.</param>
/// <param name="CoversWholeDocument">Whether the signature covers the file right to its last byte.</param>
/// <param name="SignerCertificate">The certificate the signature was made with.</param>
/// <param name="SigningTime">When the signature says it was made.</param>
/// <param name="TimestampTime">When a trusted timestamp says the signature existed, if there is one.</param>
/// <param name="Reason">Why the document was signed.</param>
/// <param name="Problem">What went wrong, when the signature could not be checked at all.</param>
public sealed record PdfSignatureInfo(
    string FieldName,
    bool IsIntact,
    bool CoversWholeDocument,
    X509Certificate2? SignerCertificate,
    DateTimeOffset? SigningTime,
    DateTimeOffset? TimestampTime,
    string? Reason,
    string? Problem)
{
    /// <summary>Whether the signature is intact and covers the whole file.</summary>
    public bool IsValid => IsIntact && CoversWholeDocument && Problem is null;

    /// <summary>
    /// Whether this is a document timestamp (ISO 32000-2 §12.8.5) rather than someone's signature:
    /// an RFC 3161 token vouching for when the file existed, with no signer of its own.
    /// </summary>
    public bool IsDocumentTimestamp { get; init; }

    /// <summary>
    /// Whether the embedded timestamp token checks out cryptographically — its own signature and
    /// its binding to this signature both. Nothing when there is no timestamp at all.
    /// </summary>
    public bool? TimestampIntact { get; init; }

    /// <summary>
    /// What this signature certifies, when it is the author's certification signature carrying a
    /// DocMDP transform (§12.8.2.2). Nothing for an ordinary approval signature.
    /// </summary>
    public PdfCertificationLevel? CertificationLevel { get; init; }

    /// <summary>
    /// Which form fields this signature freezes (§12.7.5.5 and §12.8.2.4), or <see langword="null"/>
    /// when the signature carries no field lock.
    /// </summary>
    public PdfFieldLock? FieldLock { get; init; }

    /// <summary>
    /// Whether everything that was appended after this signature was allowed: by the <c>DocMDP</c>
    /// level and the <c>FieldMDP</c> lock in force when it was made, or, when nothing was certified,
    /// by what every signature implies. Then filling in, signing and commenting are allowed, and
    /// changes to the document itself are not.
    /// </summary>
    public bool AreSubsequentChangesPermitted => ModificationViolations.Count == 0;

    /// <summary>
    /// The changes made after this signature that were not allowed, one sentence each. Empty when the
    /// signature covers the whole file or everything appended after it was allowed.
    /// </summary>
    public IReadOnlyList<string> ModificationViolations { get; init; } = [];
}

/// <summary>
/// Checks the signatures a document carries. Verification answers two separate questions — whether
/// the covered bytes are unchanged, and whether the signature covers all of them — because a
/// signature that is cryptographically perfect over the first half of a file is worth nothing.
/// </summary>
public static class PdfSignatureVerifier
{
    private const string SignatureTimestampOid = "1.2.840.113549.1.9.16.2.14";

    /// <summary>Checks every signature in a file.</summary>
    /// <param name="file">The complete file, exactly as it was stored.</param>
    public static IReadOnlyList<PdfSignatureInfo> Verify(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);

        using PdfDocument document = PdfDocument.Load(file);
        return Verify(document, file);
    }

    /// <summary>Checks every signature in a file on disk.</summary>
    /// <param name="path">The file to check.</param>
    public static IReadOnlyList<PdfSignatureInfo> VerifyFile(string path) => Verify(File.ReadAllBytes(path));

    /// <summary>Checks every signature of a document against the bytes it was read from.</summary>
    /// <param name="document">The document, opened from <paramref name="file"/>.</param>
    /// <param name="file">The complete file.</param>
    public static IReadOnlyList<PdfSignatureInfo> Verify(PdfDocument document, byte[] file)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(file);

        List<PdfSignatureInfo> results = [];

        if (PdfForm.Open(document) is not { } form)
            return results;

        foreach (PdfFormField field in form)
        {
            if (field.Type != PdfFieldType.Signature)
                continue;

            if (field.Inherited(PdfName.Get("V")).AsDictionary is not { } signature)
                continue;

            results.Add(Check(document, field.FullName, field.Dictionary, signature, file));
        }

        return results;
    }

    private static PdfSignatureInfo Check(
        PdfDocument document,
        string fieldName,
        PdfDictionary fieldDictionary,
        PdfDictionary signature,
        byte[] file)
    {
        if (signature.GetArray(PdfName.Get("ByteRange")) is not { } ranges)
        {
            return new PdfSignatureInfo(
                fieldName, false, false, null, ReadDate(signature), null, ReadReason(signature), "The signature has no byte range.");
        }

        if (!TryCollectCoveredBytes(ranges, file, out byte[] covered, out List<(long Offset, long Length)> parts,
                out string? rangeProblem))
        {
            return new PdfSignatureInfo(
                fieldName, false, false, null, ReadDate(signature), null, ReadReason(signature), rangeProblem);
        }

        // From here on the signature is what the signed revision says it is.
        PdfModificationVerifier.SignedState state = PdfModificationVerifier.Analyze(
            document, file, fieldName, fieldDictionary, signature, parts);
        bool coversEverything = state.Coverage == PdfSignatureCoverage.WholeDocument;
        signature = state.Signature;
        PdfCertificationLevel? certificationLevel = state.CertificationLevel;
        PdfFieldLock? fieldLock = state.FieldLock;
        IReadOnlyList<string> violations = state.Violations;
        DateTimeOffset? signingTime = ReadDate(signature);
        string? reason = ReadReason(signature);

        ReadOnlySpan<byte> contents = signature.Get(PdfName.Get("Contents")).AsStringBytes;
        if (contents.IsEmpty)
            return new PdfSignatureInfo(fieldName, false, coversEverything, null, signingTime, null, reason, "The signature is empty.");

        if (IsDocumentTimestamp(signature))
        {
            return CheckDocumentTimestamp(fieldName, covered, coversEverything, contents) with
            {
                ModificationViolations = violations,
            };
        }

        try
        {
            byte[] encoded = ReadEncodedValue(contents);

            // Windows SignedCms rejects Ed25519/Ed448 while decoding the structure, before a
            // custom signature verifier can run. Select the signer certificate from ASN.1 first
            // and keep the whole EdDSA path independent of the platform CMS implementation.
            if (EdwardsCms.TryGetSignerCertificate(encoded, out X509Certificate2? edwardsCertificate) &&
                edwardsCertificate is not null &&
                PdfSignatureAlgorithms.IsEdwardsCurve(edwardsCertificate))
            {
                bool edwardsIntact;
                string? edwardsProblem = null;

                if (edwardsCertificate.PublicKey.Oid.Value == PdfSignatureAlgorithms.Ed448Oid &&
                    !EdwardsCurve.Ed448Available)
                {
                    edwardsIntact = false;
                    edwardsProblem = "Checking an Ed448 signature needs SHAKE256, which this machine cannot compute.";
                }
                else
                {
                    edwardsIntact = EdwardsCms.Verify(encoded, covered, edwardsCertificate);
                }

                return new PdfSignatureInfo(
                    fieldName,
                    edwardsIntact,
                    coversEverything,
                    edwardsCertificate,
                    EdwardsCms.ReadSigningTime(encoded) ?? signingTime,
                    null,
                    reason,
                    edwardsProblem)
                {
                    CertificationLevel = certificationLevel,
                    FieldLock = fieldLock,
                    ModificationViolations = violations,
                };
            }

            var cms = new SignedCms(new ContentInfo(covered), detached: true);
            cms.Decode(encoded);

            SignerInfo signer = cms.SignerInfos[0];
            bool intact = CheckSignerIntact(cms, signer, encoded, covered, out string? problem);
            (DateTimeOffset? timestampTime, bool? timestampIntact) = ReadTimestamp(signer);

            return new PdfSignatureInfo(
                fieldName,
                intact,
                coversEverything,
                signer.Certificate,
                ReadSigningTime(signer) ?? signingTime,
                timestampTime,
                reason,
                problem)
            {
                TimestampIntact = timestampIntact,
                CertificationLevel = certificationLevel,
                FieldLock = fieldLock,
                ModificationViolations = violations,
            };
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or AsnContentException)
        {
            return new PdfSignatureInfo(fieldName, false, coversEverything, null, signingTime, null, reason, ex.Message)
            {
                CertificationLevel = certificationLevel,
                FieldLock = fieldLock,
                ModificationViolations = violations,
            };
        }
    }

    private static DateTimeOffset? ReadDate(PdfDictionary signature) =>
        PdfDate.TryParse(signature.GetTextString(PdfName.Get("M")), out DateTimeOffset moment) ? moment : null;

    private static string? ReadReason(PdfDictionary signature) => signature.GetTextString(PdfName.Get("Reason"));

    internal static bool IsDocumentTimestamp(PdfDictionary signature) =>
        signature.GetName(PdfName.Get("SubFilter"))?.Value == "ETSI.RFC3161" ||
        signature.GetName(PdfName.Get("Type"))?.Value == "DocTimeStamp";

    /// <summary>
    /// A document timestamp is checked the way §12.8.5.2 lays it out: the token's message imprint
    /// must be the digest of the covered bytes, and the token's own signature must hold, which the
    /// platform checks along with the timestamping key usage of the authority's certificate.
    /// </summary>
    private static PdfSignatureInfo CheckDocumentTimestamp(
        string fieldName, byte[] covered, bool coversEverything, ReadOnlySpan<byte> contents)
    {
        if (!TryDecodeToken(contents, out Rfc3161TimestampToken? token))
        {
            return new PdfSignatureInfo(fieldName, false, coversEverything, null, null, null, null,
                "The timestamp token could not be decoded.")
            { IsDocumentTimestamp = true };
        }

        if (HashName(token.TokenInfo.HashAlgorithmId.Value) is not { } algorithm ||
            !PdfSignatureAlgorithms.IsSupported(algorithm))
        {
            return new PdfSignatureInfo(
                fieldName, false, coversEverything, null, null, token.TokenInfo.Timestamp, null,
                $"The timestamp digest {token.TokenInfo.HashAlgorithmId.Value} cannot be computed here.")
            { IsDocumentTimestamp = true, TimestampIntact = false };
        }

        byte[] digest = CmsBuilder.Hash(covered, algorithm);
        bool intact = token.VerifySignatureForHash(digest, token.TokenInfo.HashAlgorithmId, out X509Certificate2? authority);

        return new PdfSignatureInfo(
            fieldName, intact, coversEverything, authority, null, token.TokenInfo.Timestamp, null, null)
        {
            IsDocumentTimestamp = true,
            TimestampIntact = intact,
        };
    }

    private static bool TryDecodeToken(ReadOnlySpan<byte> contents, [NotNullWhen(true)] out Rfc3161TimestampToken? token)
    {
        try
        {
            return Rfc3161TimestampToken.TryDecode(ReadEncodedValue(contents), out token, out _) && token is not null;
        }
        catch (AsnContentException)
        {
            token = null;
            return false;
        }
    }

    /// <summary>
    /// Whether the signer's signature holds. The platform handles everything it knows; an Edwards
    /// curve, which ISO/TS 32002 admits and the platform does not carry, is checked by the
    /// library's own arithmetic.
    /// </summary>
    private static bool CheckSignerIntact(
        SignedCms cms, SignerInfo signer, byte[] encoded, byte[] covered, out string? problem)
    {
        problem = null;

        if (signer.Certificate is { } certificate && PdfSignatureAlgorithms.IsEdwardsCurve(certificate))
        {
            if (certificate.PublicKey.Oid.Value == PdfSignatureAlgorithms.Ed448Oid && !EdwardsCurve.Ed448Available)
            {
                problem = "Checking an Ed448 signature needs SHAKE256, which this machine cannot compute.";
                return false;
            }

            return EdwardsCms.Verify(encoded, covered, certificate);
        }

        try
        {
            cms.CheckSignature(verifySignatureOnly: true);
            return true;
        }
        catch (CryptographicException)
        {
            if (signer.DigestAlgorithm.Value == "2.16.840.1.101.3.4.2.18" && signer.Certificate is { } shakeCert)
                return EdwardsCms.VerifyShake256(encoded, covered, shakeCert);

            return false;
        }
    }

    internal static PdfCertificationLevel? ReadCertificationLevel(PdfDictionary signature)
    {
        if (signature.GetArray(PdfName.Get("Reference")) is not { } references)
            return null;

        for (int i = 0; i < references.Count; i++)
        {
            if (references.GetDictionary(i) is not { } reference ||
                reference.GetName(PdfName.Get("TransformMethod"))?.Value != "DocMDP")
            {
                continue;
            }

            long permission = reference.GetDictionary(PdfName.Get("TransformParams"))
                ?.GetInteger(PdfName.Get("P"), 2) ?? 2;

            return permission is >= 1 and <= 3 ? (PdfCertificationLevel)permission : PdfCertificationLevel.FormFilling;
        }

        return null;
    }

    private static HashAlgorithmName? HashName(string? oid) => oid switch
    {
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        "2.16.840.1.101.3.4.2.8" => PdfSignatureAlgorithms.Sha3_256,
        "2.16.840.1.101.3.4.2.9" => PdfSignatureAlgorithms.Sha3_384,
        "2.16.840.1.101.3.4.2.10" => PdfSignatureAlgorithms.Sha3_512,
        "2.16.840.1.101.3.4.2.18" => PdfSignatureAlgorithms.Shake256,
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        _ => null,
    };

    private static DateTimeOffset? ReadSigningTime(SignerInfo signer)
    {
        foreach (CryptographicAttributeObject attribute in signer.SignedAttributes)
        {
            if (attribute.Oid?.Value == "1.2.840.113549.1.9.5" && attribute.Values.Count > 0 &&
                attribute.Values[0] is Pkcs9SigningTime time)
            {
                return time.SigningTime;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the signature timestamp and checks it properly: the token's message imprint must be
    /// the digest of this signature's value, and the token's own signature must hold. A time from
    /// a token that fails either check is still reported, marked as not to be trusted.
    /// </summary>
    private static (DateTimeOffset? Time, bool? Intact) ReadTimestamp(SignerInfo signer)
    {
        foreach (CryptographicAttributeObject attribute in signer.UnsignedAttributes)
        {
            if (attribute.Oid?.Value != SignatureTimestampOid || attribute.Values.Count == 0)
                continue;

            try
            {
                if (!Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out Rfc3161TimestampToken? token, out _) ||
                    token is null)
                {
                    return (null, false);
                }

                bool intact = token.VerifySignatureForSignerInfo(signer, out _);
                return (token.TokenInfo.Timestamp, intact);
            }
            catch (CryptographicException)
            {
                return (null, false);
            }
        }

        return (null, null);
    }

    internal static byte[] ReadEncodedValue(ReadOnlySpan<byte> contents)
    {
        // /Contents reserves more space than most CMS objects need. Read the exact top-level ASN.1
        // value instead of trimming zero bytes: a DER signature is allowed to end in 00 itself.
        var reader = new AsnReader(contents.ToArray(), AsnEncodingRules.BER);
        return reader.ReadEncodedValue().ToArray();
    }

    private static bool TryCollectCoveredBytes(
        PdfArray ranges,
        byte[] file,
        out byte[] covered,
        out List<(long Offset, long Length)> parts,
        out string? problem)
    {
        covered = [];
        parts = [];
        problem = null;

        if (ranges.Count < 2 || (ranges.Count & 1) != 0)
        {
            problem = "The signature byte range is not an array of offset-length pairs.";
            return false;
        }

        long total = 0;
        long previousEnd = 0;

        for (int i = 0; i < ranges.Count; i += 2)
        {
            long offset = ranges.GetInteger(i);
            long length = ranges.GetInteger(i + 1);
            long end;

            try
            {
                end = checked(offset + length);
                total = checked(total + length);
            }
            catch (OverflowException)
            {
                problem = "The signature byte range overflows the file address space.";
                return false;
            }

            if (offset < 0 || length < 0 || end > file.Length)
            {
                problem = "The signature byte range lies outside the file.";
                return false;
            }

            if (i > 0 && offset < previousEnd)
            {
                problem = "The signature byte ranges overlap or are out of order.";
                return false;
            }

            parts.Add((offset, length));
            previousEnd = end;
        }

        if (total > int.MaxValue)
        {
            problem = "The signature byte range is too large to verify on this platform.";
            return false;
        }

        covered = new byte[(int)total];
        int destination = 0;
        foreach ((long offset, long length) in parts)
        {
            file.AsSpan((int)offset, (int)length).CopyTo(covered.AsSpan(destination));
            destination += (int)length;
        }

        return true;
    }

    /// <summary>
    /// Works out what the covered parts leave out. The only gap allowed is the value of the
    /// signature itself: anything else in there could be changed without the signature noticing.
    /// </summary>
    internal static PdfSignatureCoverage FindCoverage(
        IReadOnlyList<(long Offset, long Length)> parts,
        ReadOnlySpan<byte> file)
    {
        if (parts.Count != 2 || parts[0].Offset != 0)
            return PdfSignatureCoverage.LeavesOutMore;

        long firstEnd = parts[0].Length;
        if (firstEnd >= parts[1].Offset || firstEnd > int.MaxValue || parts[1].Offset > int.MaxValue)
            return PdfSignatureCoverage.LeavesOutMore;

        if (!IsOneString(file[(int)firstEnd..(int)parts[1].Offset]))
            return PdfSignatureCoverage.LeavesOutMore;

        return parts[1].Offset + parts[1].Length == file.Length
            ? PdfSignatureCoverage.WholeDocument
            : PdfSignatureCoverage.EarlierRevision;
    }

    /// <summary>
    /// Whether the gap between the two parts holds the value of this signature. Where the string
    /// stands does not matter: a comment may come before it, or the entry may refer to it.
    /// </summary>
    internal static bool LeavesOutOnlyItsValue(
        PdfDictionary signature,
        IReadOnlyList<(long Offset, long Length)> parts,
        ReadOnlySpan<byte> file)
    {
        var lexer = new PdfLexer(file[(int)parts[0].Length..(int)parts[1].Offset]);
        return lexer.Read() is PdfTokenType.HexString or PdfTokenType.LiteralString &&
            signature.Get(PdfName.Get("Contents")).AsStringBytes.SequenceEqual(lexer.StringValue());
    }

    /// <summary>Whether the bytes are one string from the first to the last, with nothing after its end.</summary>
    private static bool IsOneString(ReadOnlySpan<byte> gap)
    {
        if (gap.Length < 2)
            return false;

        if (gap[0] == (byte)'<' && gap[^1] == (byte)'>')
            return gap[1..^1].IndexOfAnyExcept("0123456789abcdefABCDEF \t\r\n\f\0"u8) < 0;

        if (gap[0] != (byte)'(')
            return false;

        int open = 0;
        for (int i = 0; i < gap.Length; i++)
        {
            if (gap[i] == (byte)'\\')
                i++;
            else if (gap[i] == (byte)'(')
                open++;
            else if (gap[i] == (byte)')' && --open == 0)
                return i == gap.Length - 1;
        }

        return false;
    }
}
