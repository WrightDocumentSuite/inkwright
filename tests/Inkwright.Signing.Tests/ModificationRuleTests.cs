using System.Security.Cryptography.X509Certificates;
using System.Text;
using Inkwright.Annotations;
using Inkwright.Cos;
using Inkwright.Forms;
using Inkwright.IO;
using Xunit;

namespace Inkwright.Signing.Tests;

/// <summary>
/// What may happen to a document after it was signed. The verifier compares everything and lets
/// through what the rules allow, so each change here is made the way an attacker or an ordinary
/// program would make it: in an update that leaves every signed byte alone.
/// </summary>
public sealed class ModificationRuleTests : IDisposable
{
    private const PdfCertificationLevel NoChanges = PdfCertificationLevel.NoChanges;
    private const PdfCertificationLevel Filling = PdfCertificationLevel.FormFilling;
    private const PdfCertificationLevel Comments = PdfCertificationLevel.FormFillingAndAnnotations;

    private static readonly PdfSaveOptions Flat = new()
    {
        UseObjectStreams = false,
        Compress = false,
    };

    private readonly X509Certificate2 _certificate = TestDocuments.CreateCertificate("CN=Author");

    public void Dispose() => _certificate.Dispose();

    /// <summary>Changes that no level allows, and that nobody expects after an ordinary signature either.</summary>
    public static TheoryData<string> ForbiddenChanges => [.. Forbidden.Keys];

    private static readonly Dictionary<string, Action<PdfDocument>> Forbidden = new()
    {
        ["another look on a field that keeps its value"] = document => ShowInField(document, "total", "900.00"),
        ["another default value"] = document => ChangeField(document, "total", Name("DV"), PdfValue.TextString("900.00")),
        ["an action on a field"] = document => ChangeField(document, "total", Name("AA"), PdfValue.Dictionary(Script())),
        ["another name for a field"] = document => ChangeField(document, "total", Name("T"), PdfValue.TextString("sum")),
        ["a script on opening"] = document => ChangeCatalog(document, "OpenAction", PdfValue.Dictionary(Script())),
        ["layers"] = document => ChangeCatalog(document, "OCProperties", PdfValue.Dictionary(Script())),
        ["a script on opening a page"] = document =>
        {
            document.Pages[0].Dictionary.Set(Name("AA"), PdfValue.Dictionary(Script()));
            document.MarkChanged(document.Pages[0].Id);
        },
        ["another title"] = document => document.Info.Title = "Another contract",
        ["a new text field"] = document =>
            PdfForm.Open(document)!.AddTextField(document.Pages[0], PdfRectangle.FromSize(60, 750, 200, 24), "extra", "VOID"),
        ["a widget that no field accounts for"] = document => AddOrphanWidget(document),
        ["a field out of the form"] = document =>
        {
            PdfForm.Open(document)!.Root.GetArray(Name("Fields"))!.RemoveAt(0);
            MarkFormChanged(document);
        },
        ["another page"] = document => document.Pages.Add(PageSize.A4),
        ["another content"] = document => document.Pages[0].SetContent("BT ET"u8.ToArray(), compress: false),
    };

    [Theory]
    [MemberData(nameof(ForbiddenChanges))]
    public void NoSignatureAllowsThis(string change)
    {
        foreach (PdfCertificationLevel level in new[] { NoChanges, Filling, Comments, PdfCertificationLevel.None })
        {
            byte[] changed = Update(Sign(Form(), level), Forbidden[change]);
            PdfSignatureInfo info = First(changed);

            Assert.True(info.IsIntact, info.Problem);
            Assert.False(info.AreSubsequentChangesPermitted, $"{change} passed at {level}");
        }
    }

    [Theory]
    [InlineData(Filling)]
    [InlineData(Comments)]
    [InlineData(PdfCertificationLevel.None)]
    public void FillingSigningAndStampingStayPermitted(PdfCertificationLevel level)
    {
        using var authority = new TestTimestampAuthority();
        using X509Certificate2 second = TestDocuments.CreateCertificate("CN=Second");

        byte[] file = Update(Sign(Form(), level), document =>
        {
            PdfForm form = PdfForm.Open(document)!;
            form.Set("total", "120.00");
            form.Set("agreed", true);
            form.Set("country", "Spain");
        });

        file = TestDocuments.Sign(file, new PdfSignatureOptions
        {
            Certificate = second,
            FieldName = "Second",
            Appearance = PdfRectangle.FromSize(60, 60, 200, 60),
        });

        var data = new PdfValidationData();
        data.Certificates.Add(_certificate);
        file = PdfLongTermValidation.Add(file, data);
        file = PdfTimestamper.Timestamp(file, new PdfTimestampOptions { Client = authority });

        AssertPermitted(file);
    }

    [Theory]
    [InlineData(NoChanges, false)]
    [InlineData(Filling, false)]
    [InlineData(Comments, true)]
    [InlineData(PdfCertificationLevel.None, true)]
    public void CommentsArePermittedWhereTheLevelSaysSo(PdfCertificationLevel level, bool permitted)
    {
        byte[] commented = Update(Sign(Form(), level), document =>
            document.Pages[0].Annotations.AddNote(new PdfPoint(300, 500), "Is this right?"));

        Assert.Equal(permitted, First(commented).AreSubsequentChangesPermitted);
    }

    [Fact]
    public void ValidationDataAndATimestampArePermittedWhereNothingElseIs()
    {
        using var authority = new TestTimestampAuthority();
        var data = new PdfValidationData();
        data.Certificates.Add(_certificate);

        byte[] file = PdfLongTermValidation.Add(Sign(Form(), NoChanges), data);
        file = PdfTimestamper.Timestamp(file, new PdfTimestampOptions { Client = authority });
        AssertPermitted(file);

        // What the signature could be checked with must not go away again.
        byte[] stripped = Update(file, document =>
        {
            document.Catalog.Remove(Name("DSS"));
            document.MarkChanged(document.CatalogId);
        });
        Assert.Contains(Named(stripped, "Timestamp").ModificationViolations, v => v.Contains("/DSS", StringComparison.Ordinal));
    }

    [Fact]
    public void ATimestampThatShowsSomethingIsAChange()
    {
        using var authority = new TestTimestampAuthority();
        byte[] stamped = PdfTimestamper.Timestamp(
            Sign(Form(), NoChanges), new PdfTimestampOptions { Client = authority });

        byte[] visible = Update(stamped, document =>
        {
            PdfFormField field = PdfForm.Open(document)!.Single(f =>
                f.Type == PdfFieldType.Signature && f.FullName != "Author");
            field.Dictionary.Set(Name("Rect"), PdfValue.Array(PdfArray.OfNumbers(60, 700, 260, 724)));
            field.Dictionary.Set(Name("AP"), PdfValue.Dictionary(Look(document, "VOID")));
            field.Dictionary.Set(Name("F"), PdfValue.Integer(4));
            document.MarkChanged(field.Id);
        });

        Assert.False(First(visible).AreSubsequentChangesPermitted);
    }

    [Fact]
    public void DrawingAFieldAgainWithTheSameTextIsNotAChange()
    {
        byte[] redrawn = Update(Sign(Form(), Filling), document => ShowInField(document, "total", "100.00"));

        AssertPermitted(redrawn);
    }

    [Fact]
    public void AFieldMayBeDrawnTheWayItAsksFor()
    {
        // What the drawing says is read back and compared with the value, so it has to be found
        // again in broken lines, in the cells of a comb and in text that runs up or upside down.
        const string Address = "12 Long Street Behind The Old Harbour, Second Floor, Rotterdam, Netherlands";
        (string Name, string Key, PdfValue Value, string Text)[] fields =
        [
            ("address", "Q", PdfValue.Integer(1), Address),
            ("code", "Ff", PdfValue.Integer(1 << 24), "7W1i"),
            ("up", "MK", Turned(90), "Sold as seen"),
            ("over", "MK", Turned(180), "Sold as seen"),
            ("down", "MK", Turned(270), "Sold as seen"),
        ];

        byte[] template = Build(document =>
        {
            PdfForm form = PdfForm.OpenOrCreate(document);
            for (int i = 0; i < fields.Length; i++)
            {
                PdfFormField field = form.AddTextField(
                    document.Pages[0], PdfRectangle.FromSize(60 + (i * 90), 500, 80, 80), fields[i].Name, multiline: i == 0);
                field.Dictionary.Set(Name(fields[i].Key), fields[i].Value);
                field.Dictionary.Set(Name("MaxLen"), PdfValue.Integer(i == 1 ? 8 : 200));
            }
        });

        byte[] filled = Update(Sign(template, Filling), document =>
        {
            foreach (var (name, _, _, text) in fields)
                PdfForm.Open(document)!.Set(name, text);
        });
        AssertPermitted(filled);

        // The second signature sees the same values, only drawn once more.
        byte[] redrawn = Update(TestDocuments.Sign(filled, new PdfSignatureOptions { Certificate = _certificate, FieldName = "Reader" }),
            document => Assert.True(PdfForm.Open(document)!.RegenerateAppearances() >= fields.Length));
        AssertPermitted(redrawn);
        PdfSignatureInfo second = Named(redrawn, "Reader");
        Assert.False(second.CoversWholeDocument);
        Assert.True(second.AreSubsequentChangesPermitted, string.Join("; ", second.ModificationViolations));

        static PdfValue Turned(int angle)
        {
            var characteristics = new PdfDictionary();
            characteristics.Set(Name("R"), PdfValue.Integer(angle));
            characteristics.Set(Name("BC"), PdfValue.Array(PdfArray.OfNumbers(0)));
            return PdfValue.Dictionary(characteristics);
        }
    }

    [Fact]
    public void FillingAnEncryptedDocumentStaysPermitted()
    {
        var options = new PdfReadOptions { Password = "open" };
        byte[] encrypted;
        using (PdfDocument document = PdfDocument.Load(Form()))
            encrypted = document.ToArray(new PdfSaveOptions { Encryption = new PdfEncryptionSettings { UserPassword = "open" } });

        byte[] certified;
        using (PdfDocument document = PdfDocument.Load(encrypted, options))
            certified = PdfSigner.Sign(document, Options(Filling));

        Assert.True(VerifyWith(Fill(certified, "total")).AreSubsequentChangesPermitted);
        Assert.False(VerifyWith(Fill(certified, null)).AreSubsequentChangesPermitted);

        byte[] Fill(byte[] file, string? field)
        {
            using PdfDocument document = PdfDocument.Load(file, options);
            if (field is null)
                ChangeCatalog(document, "OpenAction", PdfValue.Dictionary(Script()));
            else
                PdfForm.Open(document)!.Set(field, "120.00");

            return document.ToIncrementalArray();
        }

        PdfSignatureInfo VerifyWith(byte[] file)
        {
            using PdfDocument document = PdfDocument.Load(file, options);
            return Assert.Single(PdfSignatureVerifier.Verify(document, file));
        }
    }

    [Fact]
    public void TheRulesAreReadFromTheSignedRevision()
    {
        byte[] changed = Update(Sign(Form(), NoChanges), document =>
        {
            // The update writes the signature again without the entry that forbids changes.
            PdfForm form = PdfForm.Open(document)!;
            PdfFormField field = form["Author"]!;
            PdfObjectId id = field.Dictionary[Name("V")].AsReference;
            document.Resolve(PdfValue.Reference(id)).AsDictionary!.Remove(Name("Reference"));
            document.MarkChanged(id);
            document.Catalog.Remove(Name("Perms"));
            document.MarkChanged(document.CatalogId);
            form.Set("total", "900.00");
        });

        PdfSignatureInfo info = First(changed);
        Assert.True(info.IsIntact, info.Problem);
        Assert.Equal(NoChanges, info.CertificationLevel);
        Assert.Contains(info.ModificationViolations, v => v.Contains("replaced", StringComparison.Ordinal));
        Assert.Contains(info.ModificationViolations, v => v.Contains("'total'", StringComparison.Ordinal));
    }

    [Fact]
    public void FieldsWithTheSameNameAreToldApart()
    {
        byte[] file = Build(document =>
        {
            PdfForm form = PdfForm.OpenOrCreate(document);
            form.AddTextField(document.Pages[0], PdfRectangle.FromSize(60, 600, 200, 24), "total", "100.00");
            form.AddTextField(document.Pages[0], PdfRectangle.FromSize(60, 560, 200, 24), "other", "100.00");
            form["other"]!.Dictionary.Set(Name("T"), PdfValue.TextString("total"));
        });

        foreach (int index in new[] { 0, 1 })
        {
            byte[] changed = Update(Sign(file, NoChanges), document =>
            {
                PdfArray fields = PdfForm.Open(document)!.Root.GetArray(Name("Fields"))!;
                fields.GetDictionary(index)!.Set(Name("V"), PdfValue.TextString("900.00"));
                document.MarkChanged(fields[index].AsReference);
            });

            Assert.False(First(changed).AreSubsequentChangesPermitted);
        }
    }

    [Fact]
    public void ThePlaceForTheNextSignatureMayBePreparedUnlessTheDocumentIsCertified()
    {
        Assert.True(First(Update(Sign(Form(), PdfCertificationLevel.None), Prepare)).AreSubsequentChangesPermitted);
        Assert.False(First(Update(Sign(Form(), Filling), Prepare)).AreSubsequentChangesPermitted);

        static void Prepare(PdfDocument document)
        {
            var field = new PdfDictionary();
            field.Set(Name("Type"), PdfValue.Name("Annot"));
            field.Set(Name("Subtype"), PdfValue.Name("Widget"));
            field.Set(Name("FT"), PdfValue.Name("Sig"));
            field.Set(Name("T"), PdfValue.TextString("Next"));
            field.Set(Name("Rect"), PdfValue.Array(PdfArray.OfNumbers(60, 60, 260, 100)));
            PdfObjectId id = AddToPage(document, field);

            PdfForm.Open(document)!.Root.GetArray(Name("Fields"))!.Add(PdfValue.Reference(id));
            MarkFormChanged(document);
        }
    }

    // ---------------------------------------------------------------- field locks

    [Fact]
    public void ALockHoldsMoreThanTheValue()
    {
        byte[] locked = Lock(PdfFieldLock.Include("total"));

        Assert.True(First(Update(locked, d => PdfForm.Open(d)!.Set("note", "Later"))).AreSubsequentChangesPermitted);

        foreach (Action<PdfDocument> change in new Action<PdfDocument>[]
        {
            document => ShowInField(document, "total", "900.00"),
            document => ChangeField(document, "total", Name("DV"), PdfValue.TextString("900.00")),
            document => ChangeField(document, "total", Name("Rect"), PdfValue.Array(PdfArray.OfNumbers(0, 0, 1, 1))),
        })
        {
            PdfSignatureInfo info = First(Update(locked, change));
            Assert.Contains(info.ModificationViolations, v => v.StartsWith("Locked form field 'total'", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("customer", "customer", true)]
    [InlineData("customer", "customer.name", true)]
    [InlineData("customer", "customers", false)]
    [InlineData("customer.name", "customer", false)]
    public void TheNameOfAGroupStandsForItsFields(string named, string field, bool covered)
    {
        Assert.Equal(covered, PdfFieldLock.Include(named).IsFieldLocked(field));
        Assert.Equal(!covered, PdfFieldLock.Exclude(named).IsFieldLocked(field));
        Assert.True(PdfFieldLock.All().IsFieldLocked(field));
    }

    [Fact]
    public void TheLevelOfALockCountsEvenWhenItNamesNoField()
    {
        // The library refuses to write a lock without fields; other programs do write one.
        byte[] file = Build(document =>
        {
            PdfForm form = PdfForm.OpenOrCreate(document);
            form.AddTextField(document.Pages[0], PdfRectangle.FromSize(60, 600, 200, 24), "total", "100.00");

            var level = new PdfDictionary();
            level.Set(Name("Action"), PdfValue.Name("Include"));
            level.Set(Name("Fields"), PdfValue.Array(new PdfArray()));
            level.Set(Name("P"), PdfValue.Integer(1));

            var field = new PdfDictionary();
            field.Set(Name("Type"), PdfValue.Name("Annot"));
            field.Set(Name("Subtype"), PdfValue.Name("Widget"));
            field.Set(Name("FT"), PdfValue.Name("Sig"));
            field.Set(Name("T"), PdfValue.TextString("Author"));
            field.Set(Name("Rect"), PdfValue.Array(PdfArray.OfNumbers(0, 0, 0, 0)));
            field.Set(Name("Lock"), PdfValue.Dictionary(level));
            PdfObjectId id = AddToPage(document, field);
            form.Root.GetArray(Name("Fields"))!.Add(PdfValue.Reference(id));
        });

        byte[] signed = Sign(file, PdfCertificationLevel.None);
        byte[] filled = Update(signed, document => PdfForm.Open(document)!.Set("total", "900.00"));

        Assert.False(First(filled).AreSubsequentChangesPermitted);
    }

    // ---------------------------------------------------------------- tagged documents

    [Fact]
    public void TheTagsOfANewSignatureArePermittedAndOthersAreNot()
    {
        using X509Certificate2 second = TestDocuments.CreateCertificate("CN=Second");
        byte[] signed = TestDocuments.Sign(Sign(Tagged(), Filling), new PdfSignatureOptions
        {
            Certificate = second,
            FieldName = "Second",
        });

        AssertPermitted(Update(signed, document => Tag(document, PdfForm.Open(document)!["Second"]!.Id, "Form")));

        byte[] reworded = Update(signed, document =>
        {
            Tag(document, PdfForm.Open(document)!["Second"]!.Id, "Form");
            PdfValue paragraph = Structure(document).GetArray(Name("K"))![0];
            document.Resolve(paragraph).AsDictionary!.Set(Name("ActualText"), PdfValue.TextString("REJECTED"));
            document.MarkChanged(paragraph.AsReference);
        });
        Assert.Contains(First(reworded).ModificationViolations, v => v.Contains("structure tree", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Comments, true)]
    [InlineData(Filling, false)]
    public void TheTagsOfACommentFollowTheComment(PdfCertificationLevel level, bool permitted)
    {
        byte[] commented = Update(Sign(Tagged(), level), document =>
        {
            document.Pages[0].Annotations.AddRectangle(PdfRectangle.FromSize(300, 500, 40, 40));
            PdfArray annotations = document.Pages[0].Dictionary.GetArray(Name("Annots"))!;
            Tag(document, annotations[annotations.Count - 1].AsReference, "Annot");
        });

        Assert.Equal(permitted, First(commented).AreSubsequentChangesPermitted);
    }

    // ---------------------------------------------------------------- what the signature covers

    [Fact]
    public void AGapWiderThanTheSignatureIsReported()
    {
        byte[] signed = Sign(Form(), Filling);
        string text = Encoding.Latin1.GetString(signed);
        int at = text.LastIndexOf("/ByteRange", StringComparison.Ordinal);
        int open = text.IndexOf('[', at);
        int close = text.IndexOf(']', at);
        long[] range = [.. text[(open + 1)..close].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse)];

        string wider = $"{range[0]} {range[1] - 1} {range[2]} {range[3]}".PadRight(close - open - 1);
        Encoding.Latin1.GetBytes(wider).CopyTo(signed.AsSpan(open + 1));

        PdfSignatureInfo info = First(signed);
        Assert.False(info.CoversWholeDocument);
        Assert.False(info.AreSubsequentChangesPermitted);
    }

    [Theory]
    [InlineData("/Contents <0102>", true)]
    [InlineData("/Contents %why it was signed\n<0102>", true)]
    [InlineData("/Contents <0103>", false)]
    [InlineData("/Contents <01 02>", true)]
    public void TheGapHoldsTheValueOfTheSignatureWhereverItStands(string entry, bool holds)
    {
        byte[] file = Encoding.Latin1.GetBytes("<<" + entry + ">>");
        int start = entry.LastIndexOf('<') + 2;
        int end = entry.Length + 2;
        (long, long)[] parts = [(0, start), (end, file.Length - end)];

        var signature = new PdfDictionary();
        signature.Set(Name("Contents"), PdfValue.String([1, 2]));

        Assert.Equal(PdfSignatureCoverage.WholeDocument, PdfSignatureVerifier.FindCoverage(parts, file));
        Assert.Equal(holds, PdfSignatureVerifier.LeavesOutOnlyItsValue(signature, parts, file));
    }

    [Fact]
    public void OneUnreadableSignatureDoesNotHideTheOthers()
    {
        byte[] file = Update(Sign(Form(), PdfCertificationLevel.None), document =>
        {
            var broken = new PdfDictionary();
            broken.Set(Name("Type"), PdfValue.Name("Sig"));
            broken.Set(Name("ByteRange"), PdfValue.Array(PdfArray.OfNumbers(0, 10, 20, 10)));
            broken.Set(Name("Contents"), PdfValue.String([0x30, 0x82, 0xFF]));

            var field = new PdfDictionary();
            field.Set(Name("Type"), PdfValue.Name("Annot"));
            field.Set(Name("Subtype"), PdfValue.Name("Widget"));
            field.Set(Name("FT"), PdfValue.Name("Sig"));
            field.Set(Name("T"), PdfValue.TextString("Broken"));
            field.Set(Name("V"), PdfValue.Reference(document.AddObject(PdfValue.Dictionary(broken))));
            PdfObjectId id = AddToPage(document, field);
            PdfForm.Open(document)!.Root.GetArray(Name("Fields"))!.Add(PdfValue.Reference(id));
            MarkFormChanged(document);
        });

        Assert.True(First(file).IsIntact);
        PdfSignatureInfo unreadable = Named(file, "Broken");
        Assert.False(unreadable.IsIntact);
        Assert.NotNull(unreadable.Problem);
    }

    // ---------------------------------------------------------------- helpers

    private static PdfName Name(string name) => PdfName.Get(name);

    private static byte[] Build(Action<PdfDocument> fill)
    {
        using PdfDocument document = PdfDocument.Load(TestDocuments.Build());
        document.Info.Title = "Contract";
        fill(document);
        return document.ToArray(Flat);
    }

    private static byte[] Form() => Build(document =>
    {
        PdfPage page = document.Pages[0];
        PdfForm form = PdfForm.OpenOrCreate(document);
        form.AddTextField(page, PdfRectangle.FromSize(60, 600, 200, 24), "total", "100.00");
        form.AddTextField(page, PdfRectangle.FromSize(60, 560, 200, 24), "note", "Now");
        form.AddCheckBox(page, PdfRectangle.FromSize(60, 520, 16, 16), "agreed");
        form.AddComboBox(page, PdfRectangle.FromSize(60, 480, 200, 24), "country", ["France", "Spain"], "France");
    });

    /// <summary>A form whose page has one tagged paragraph.</summary>
    private static byte[] Tagged()
    {
        using PdfDocument document = PdfDocument.Load(Form());
        PdfPage page = document.Pages[0];
        PdfObjectId root = document.AddObject(PdfValue.Dictionary(new PdfDictionary()));

        var paragraph = new PdfDictionary();
        paragraph.Set(Name("Type"), PdfValue.Name("StructElem"));
        paragraph.Set(Name("S"), PdfValue.Name("P"));
        paragraph.Set(Name("P"), PdfValue.Reference(root));
        paragraph.Set(Name("Pg"), PdfValue.Reference(page.Id));
        paragraph.Set(Name("K"), PdfValue.Integer(0));
        PdfObjectId id = document.AddObject(PdfValue.Dictionary(paragraph));

        var parents = new PdfDictionary();
        parents.Set(Name("Nums"), PdfValue.Array(ArrayOf(PdfValue.Integer(0), PdfValue.Array(ArrayOf(PdfValue.Reference(id))))));

        PdfDictionary structure = document.Resolve(PdfValue.Reference(root)).AsDictionary!;
        structure.Set(Name("Type"), PdfValue.Name("StructTreeRoot"));
        structure.Set(Name("K"), PdfValue.Array(ArrayOf(PdfValue.Reference(id))));
        structure.Set(Name("ParentTree"), PdfValue.Reference(document.AddObject(PdfValue.Dictionary(parents))));

        page.Dictionary.Set(Name("StructParents"), PdfValue.Integer(0));
        document.Catalog.Set(Name("StructTreeRoot"), PdfValue.Reference(root));
        return document.ToArray(Flat);
    }

    private static PdfDictionary Structure(PdfDocument document) => document.Catalog.GetDictionary(Name("StructTreeRoot"))!;

    /// <summary>Adds a structure element for an annotation, as a program that keeps the document tagged does.</summary>
    private static void Tag(PdfDocument document, PdfObjectId annotation, string role)
    {
        PdfDictionary structure = Structure(document);

        var target = new PdfDictionary();
        target.Set(Name("Type"), PdfValue.Name("OBJR"));
        target.Set(Name("Obj"), PdfValue.Reference(annotation));

        var element = new PdfDictionary();
        element.Set(Name("Type"), PdfValue.Name("StructElem"));
        element.Set(Name("S"), PdfValue.Name(role));
        element.Set(Name("P"), document.Catalog[Name("StructTreeRoot")]);
        element.Set(Name("K"), PdfValue.Dictionary(target));
        PdfObjectId id = document.AddObject(PdfValue.Dictionary(element));

        structure.GetArray(Name("K"))!.Add(PdfValue.Reference(id));
        PdfArray numbers = structure.GetDictionary(Name("ParentTree"))!.GetArray(Name("Nums"))!;
        numbers.Add(PdfValue.Integer(numbers.Count / 2));
        numbers.Add(PdfValue.Reference(id));

        document.MarkChanged(document.Catalog[Name("StructTreeRoot")].AsReference);
        document.MarkChanged(structure[Name("ParentTree")].AsReference);
    }

    private static PdfArray ArrayOf(params PdfValue[] values)
    {
        var array = new PdfArray();
        foreach (PdfValue value in values)
            array.Add(value);

        return array;
    }

    private static PdfDictionary Script()
    {
        var script = new PdfDictionary();
        script.Set(Name("S"), PdfValue.Name("JavaScript"));
        script.Set(Name("JS"), PdfValue.TextString("app.alert(1)"));
        return script;
    }

    private static PdfDictionary Look(PdfDocument document, string text)
    {
        var font = new PdfDictionary();
        font.Set(Name("Type"), PdfValue.Name("Font"));
        font.Set(Name("Subtype"), PdfValue.Name("Type1"));
        font.Set(Name("BaseFont"), PdfValue.Name("Courier"));
        var fonts = new PdfDictionary();
        fonts.Set(Name("F1"), PdfValue.Dictionary(font));
        var resources = new PdfDictionary();
        resources.Set(Name("Font"), PdfValue.Dictionary(fonts));

        PdfStream drawing = PdfStream.FromData(Encoding.ASCII.GetBytes($"BT /F1 12 Tf 2 6 Td ({text}) Tj ET"), compress: false);
        drawing.Dictionary.Set(Name("Type"), PdfValue.Name("XObject"));
        drawing.Dictionary.Set(Name("Subtype"), PdfValue.Name("Form"));
        drawing.Dictionary.Set(Name("BBox"), PdfValue.Array(PdfArray.OfNumbers(0, 0, 200, 24)));
        drawing.Dictionary.Set(Name("Resources"), PdfValue.Dictionary(resources));

        var look = new PdfDictionary();
        look.Set(Name("N"), PdfValue.Reference(document.AddObject(PdfValue.Stream(drawing))));
        return look;
    }

    private static void ShowInField(PdfDocument document, string field, string text) =>
        ChangeField(document, field, Name("AP"), PdfValue.Dictionary(Look(document, text)));

    private static void ChangeField(PdfDocument document, string field, PdfName key, PdfValue value)
    {
        PdfFormField target = PdfForm.Open(document)![field]!;
        target.Dictionary.Set(key, value);
        document.MarkChanged(target.Id);
    }

    private static void ChangeCatalog(PdfDocument document, string key, PdfValue value)
    {
        document.Catalog.Set(Name(key), value);
        document.MarkChanged(document.CatalogId);
    }

    private static void MarkFormChanged(PdfDocument document)
    {
        PdfForm.Open(document)!.MarkChanged();
        document.MarkChanged(document.CatalogId);
    }

    private static PdfObjectId AddToPage(PdfDocument document, PdfDictionary annotation)
    {
        PdfPage page = document.Pages[0];
        annotation.Set(Name("P"), PdfValue.Reference(page.Id));
        PdfObjectId id = document.AddObject(PdfValue.Dictionary(annotation));
        page.Dictionary.GetArray(Name("Annots"))!.Add(PdfValue.Reference(id));
        document.MarkChanged(page.Id);
        return id;
    }

    private static void AddOrphanWidget(PdfDocument document)
    {
        var widget = new PdfDictionary();
        widget.Set(Name("Type"), PdfValue.Name("Annot"));
        widget.Set(Name("Subtype"), PdfValue.Name("Widget"));
        widget.Set(Name("Rect"), PdfValue.Array(PdfArray.OfNumbers(60, 690, 460, 720)));
        widget.Set(Name("AP"), PdfValue.Dictionary(Look(document, "VOID")));
        AddToPage(document, widget);
    }

    private PdfSignatureOptions Options(PdfCertificationLevel level) => new()
    {
        Certificate = _certificate,
        FieldName = "Author",
        CertificationLevel = level,
    };

    private byte[] Sign(byte[] file, PdfCertificationLevel level) => TestDocuments.Sign(file, Options(level));

    private byte[] Lock(PdfFieldLock fieldLock) => TestDocuments.Sign(Form(), new PdfSignatureOptions
    {
        Certificate = _certificate,
        FieldName = "Author",
        FieldLock = fieldLock,
    });

    private static byte[] Update(byte[] file, Action<PdfDocument> change)
    {
        using PdfDocument document = PdfDocument.Load(file);
        change(document);
        return document.ToIncrementalArray(Flat);
    }

    private static PdfSignatureInfo Named(byte[] file, string field) =>
        PdfSignatureVerifier.Verify(file).First(info => info.FieldName.StartsWith(field, StringComparison.Ordinal));

    private static PdfSignatureInfo First(byte[] file) => Named(file, "Author");

    private static void AssertPermitted(byte[] file)
    {
        PdfSignatureInfo info = First(file);
        Assert.True(info.IsIntact, info.Problem);
        Assert.False(info.CoversWholeDocument);
        Assert.True(info.AreSubsequentChangesPermitted, string.Join("; ", info.ModificationViolations));
    }
}
