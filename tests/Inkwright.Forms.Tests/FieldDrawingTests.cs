using System.Text;
using Inkwright.Annotations;
using Inkwright.Cos;
using Inkwright.Text;
using Xunit;

namespace Inkwright.Forms.Tests;

/// <summary>
/// What a field looks like after its value was written: lines that fit the box, a cell for each
/// letter where the form asks for cells, and the frame the widget describes.
/// </summary>
public sealed class FieldDrawingTests
{
    private const string LongText =
        "The quick brown fox jumps over the lazy dog while seventeen patient auditors compare every " +
        "line of the annual report with its source, and nobody notices that the coffee went cold.";

    private const long Comb = 1 << 24;

    [Theory]
    [InlineData(0, 100)]
    [InlineData(9, 100)]
    [InlineData(0, 24)]
    public void ALongTextIsBrokenIntoLinesThatFit(double size, double height)
    {
        PdfRectangle box = PdfRectangle.FromSize(60, 600, 200, height);
        IReadOnlyList<PdfLetter> letters = Draw(form =>
            form.AddTextField(form.Document.Pages[0], box, "notes", LongText, multiline: true, fontSize: size));

        Assert.Equal(Squeeze(LongText), Squeeze(string.Concat(letters.Select(letter => letter.Text))));
        Assert.All(letters, letter => Assert.True(
            letter.Bounds.Left >= box.Left && letter.Bounds.Right <= box.Right && letter.Bounds.Bottom >= box.Bottom,
            $"'{letter.Text}' is outside the field"));
    }

    [Theory]
    [InlineData("one two three", 7, "one two|three")]
    [InlineData("one two  three", 7, "one two|three")]
    [InlineData("abcdefghij kl", 4, "abcd|efgh|ij|kl")]
    [InlineData("ab abcdefgh", 4, "ab|abcd|efgh")]
    [InlineData("  ab cd", 4, "  ab|cd")]
    [InlineData("ab    ", 3, "ab")]
    [InlineData("", 3, "")]
    [InlineData("e\u0301e\u0301e\u0301", 2, "e\u0301e\u0301|e\u0301")]
    public void WordsStayWholeWhereTheyCan(string text, double width, string lines) =>
        Assert.Equal(lines.Split('|'), LineBreaker.Break(text, width, _ => 1));

    [Fact]
    public void EveryLineOfAMultilineFieldIsAligned()
    {
        PdfRectangle box = PdfRectangle.FromSize(60, 600, 200, 80);
        IReadOnlyList<PdfLetter> letters = Draw(form =>
        {
            PdfFormField field = form.AddTextField(form.Document.Pages[0], box, "notes", multiline: true, fontSize: 10);
            field.Dictionary.Set(PdfName.Get("Q"), PdfValue.Integer(2));
            field.SetValue("short\na longer line");
        });

        Assert.All(new[] { 't', 'e' }, last => Assert.Contains(letters, letter =>
            letter.Text == last.ToString() && Math.Abs(letter.Bounds.Right - (box.Right - 2)) < 0.5));
    }

    [Fact]
    public void AnAutomaticSizeShrinksForATextThatIsTooWide()
    {
        PdfRectangle box = PdfRectangle.FromSize(60, 600, 90, 24);
        IReadOnlyList<PdfLetter> letters = Draw(form =>
            form.AddTextField(form.Document.Pages[0], box, "name", "Wolfeschlegelsteinhausenberger"));

        Assert.Equal("Wolfeschlegelsteinhausenberger", string.Concat(letters.Select(letter => letter.Text)));
        Assert.True(letters.Max(letter => letter.Bounds.Right) <= box.Right);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 3)]
    [InlineData(2, 6)]
    public void EachLetterOfACombStandsInItsCell(int alignment, int firstCell)
    {
        PdfRectangle box = PdfRectangle.FromSize(60, 600, 200, 20);
        IReadOnlyList<PdfLetter> letters = Draw(form =>
        {
            PdfFormField field = CombField(form, box, Comb, maxLength: 10);
            field.Dictionary.Set(PdfName.Get("Q"), PdfValue.Integer(alignment));
            field.SetValue("7W1i");
        });

        Assert.Equal(["7", "W", "1", "i"], letters.Select(letter => letter.Text));
        for (int i = 0; i < letters.Count; i++)
        {
            double middle = (letters[i].Bounds.Left + letters[i].Bounds.Right) / 2;
            Assert.Equal(box.Left + ((firstCell + i + 0.5) * 20), middle, 0.5);
        }
    }

    [Theory]
    [InlineData(Comb, 0)]
    [InlineData(Comb, int.MaxValue)]
    [InlineData(Comb | (1 << 12), 10)]
    [InlineData(Comb | (1 << 20), 10)]
    public void TheCombFlagCountsOnlyWhereItMayStand(long flags, int maxLength)
    {
        IReadOnlyList<PdfLetter> letters = Draw(form =>
            CombField(form, PdfRectangle.FromSize(60, 600, 200, 40), flags, maxLength).SetValue("1234"));

        Assert.True(letters[^1].Bounds.Right < 120, "The letters were spread over cells.");
    }

    [Fact]
    public void ANewValueKeepsTheFrameOfTheWidget()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add();
        PdfFormField field = CombField(
            PdfForm.OpenOrCreate(document), PdfRectangle.FromSize(60, 600, 40, 20), Comb, maxLength: 4);

        var frame = new PdfDictionary();
        frame.Set(PdfName.Get("BG"), PdfValue.Array(PdfArray.OfNumbers(0.9)));
        frame.Set(PdfName.Get("BC"), PdfValue.Array(PdfArray.OfNumbers(0, 0, 1)));
        field.Dictionary.Set(PdfName.Get("MK"), PdfValue.Dictionary(frame));
        field.SetValue("12");

        string drawing = Drawing(field);
        Assert.Contains("0.9 g\n0 0 40 20 re\nf", drawing, StringComparison.Ordinal);
        Assert.Contains("0 0 1 RG\n1 w\n0.5 0.5 39 19 re\n10 0 m\n10 20 l\n20 0 m\n20 20 l\n30 0 m\n30 20 l\nS", drawing, StringComparison.Ordinal);

        // Nothing is drawn around a field that asks for nothing.
        field.Dictionary.Remove(PdfName.Get("MK"));
        field.SetValue("34");
        Assert.StartsWith("/Tx BMC", Drawing(field), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    [InlineData(-90)]
    public void ATurnedWidgetIsDrawnAlongItsOwnAxes(int angle)
    {
        PdfRectangle box = PdfRectangle.FromSize(60, 500, 30, 120);
        IReadOnlyList<PdfLetter> letters = Draw(form =>
        {
            PdfFormField field = form.AddTextField(form.Document.Pages[0], box, "side", fontSize: 10);
            var turned = new PdfDictionary();
            turned.Set(PdfName.Get("R"), PdfValue.Integer(angle));
            field.Dictionary.Set(PdfName.Get("MK"), PdfValue.Dictionary(turned));
            field.SetValue("ABC");
        });

        // The bounds of a letter do not follow the direction of its text, its origin does.
        Assert.Equal(["A", "B", "C"], letters.Select(letter => letter.Text));
        PdfPoint first = letters[0].Origin;
        PdfPoint last = letters[^1].Origin;
        double run = letters[0].Width + letters[1].Width;
        (double x, double y) = angle switch
        {
            90 => (0d, run),
            180 => (-run, 0d),
            _ => (0d, -run),
        };
        Assert.Equal(first.X + x, last.X, 0.01);
        Assert.Equal(first.Y + y, last.Y, 0.01);

        // The text starts two points from the side its lines start at.
        double start = angle switch
        {
            90 => first.Y - box.Bottom,
            180 => box.Right - first.X,
            _ => box.Top - first.Y,
        };
        Assert.Equal(2, start, 0.01);
        Assert.InRange(first.X, box.Left, box.Right);
        Assert.InRange(first.Y, box.Bottom, box.Top);
    }

    [Theory]
    [InlineData("AFNumber_Format(2, 2, 0, 0, \" \\u20ac\", false);", "1.234,50 \u20ac")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"\\x24\", true);", "$1,234.50")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"US\\\\$ \", true);", "US\\$ 1,234.50")]
    public void TheCurrencySignMayBeWrittenAsAnEscape(string script, string shown) =>
        Assert.Equal(shown, FieldFormat.Parse(script).Apply("1234.5"));

    private static PdfFormField CombField(PdfForm form, PdfRectangle box, long flags, int maxLength)
    {
        PdfFormField field = form.AddTextField(form.Document.Pages[0], box, "code", fontSize: 10);
        field.Dictionary.Set(PdfName.Get("Ff"), PdfValue.Integer(flags));
        if (maxLength > 0)
            field.Dictionary.Set(PdfName.Get("MaxLen"), PdfValue.Integer(maxLength));

        return field;
    }

    private static string Drawing(PdfFormField field) => Encoding.ASCII.GetString(
        field.Widgets[0].GetDictionary(PdfName.Get("AP"))!.GetStream(PdfName.Get("N"))!.DecodedSpan());

    private static IReadOnlyList<PdfLetter> Draw(Action<PdfForm> build)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add();
        build(PdfForm.OpenOrCreate(document));
        PdfForm.Open(document)!.Flatten();

        using PdfDocument flat = PdfDocument.Load(document.ToArray());
        return [.. flat.Pages[0].ExtractLetters().Where(letter => !string.IsNullOrWhiteSpace(letter.Text))];
    }

    private static string Squeeze(string text) => text.Replace(" ", string.Empty, StringComparison.Ordinal);

    [Fact]
    public void AWidgetWithAValueOfItsOwnShowsTheValueOfItsField()
    {
        // A value belongs to the field. Some producers leave another in one of its widgets, and a
        // program that believes it shows two answers to the same question.
        using var document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        PdfForm.OpenOrCreate(document).AddTextField(page, PdfRectangle.FromSize(30, 600, 200, 30), "name", "shared");
        PdfName kids = PdfName.Get("Kids");
        PdfDictionary field = PdfForm.Open(document)!["name"]!.Dictionary;
        PdfDictionary acroForm = document.Catalog.GetDictionary(PdfName.Get("AcroForm"))!;
        PdfObjectId fieldId = acroForm.GetArray(PdfName.Get("Fields"))![0].AsReference;

        var widgets = new PdfArray();
        foreach ((string own, int y) in new[] { ("shared", 600), ("stale", 500) })
        {
            var widget = new PdfDictionary();
            widget.Set(PdfNames.Type, PdfValue.Name("Annot"));
            widget.Set(PdfNames.Subtype, PdfValue.Name("Widget"));
            widget.Set(PdfName.Get("Rect"), PdfValue.Array(PdfRectangle.FromSize(30, y, 200, 30).ToArray()));
            widget.Set(PdfName.Get("Parent"), PdfValue.Reference(fieldId));
            widget.Set(PdfName.Get("V"), PdfValue.TextString(own));
            widgets.Add(PdfValue.Reference(document.AddObject(PdfValue.Dictionary(widget))));
        }

        foreach (string entry in new[] { "Rect", "AP", "Subtype", "MK", "P" })
            field.Remove(PdfName.Get(entry));
        field.Set(kids, PdfValue.Array(widgets));
        page.Dictionary.Set(PdfName.Get("Annots"), PdfValue.Array([.. widgets]));

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        PdfForm form = PdfForm.Open(reloaded)!;
        Assert.Equal("shared", Assert.Single(form).Value);
        Assert.Equal(2, form["name"]!.Widgets.Count);
        Assert.DoesNotContain("stale", reloaded.ExportXfdf(PdfExchangeContent.Fields), StringComparison.Ordinal);

        form["name"]!.SetValue("answer");
        form.Flatten();
        using PdfDocument flat = PdfDocument.Load(reloaded.ToArray());
        Assert.Equal(["answer", "answer"], flat.Pages[0].ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()));
    }
}
