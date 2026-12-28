using System.Text;
using Inkwright.Cos;
using Xunit;

namespace Inkwright.Forms.Tests;

/// <summary>What the lists of a form look like after one of their options was chosen.</summary>
public sealed class ChoiceDrawingTests
{
    private static readonly string[] Countries = ["Austria", "Belgium", "Chile", "Denmark", "Estonia", "France", "Ghana"];

    // The colour behind a selected option, and then its row.
    private const string Selection = "0.6 0.757 0.855 rg\n";

    [Fact]
    public void AListShowsItsOptionsAndMarksTheChosenOne()
    {
        using PdfDocument document = List(Countries, height: 74);
        PdfForm form = PdfForm.Open(document)!;
        form.Set("list", "Chile");

        // Five rows of 14.4 points fit into the 72 points inside the edge, and Chile is the third.
        Assert.Equal("Austria\nBelgium\nChile\nDenmark\nEstonia", Shown(document));
        Assert.Contains(Selection + "1 29.8 118 14.4 re\nf", Drawing(form["list"]!), StringComparison.Ordinal);
        Assert.Equal(1, Count(Drawing(form["list"]!), Selection));

        form["list"]!.SetValue(null);
        Assert.Equal("Austria\nBelgium\nChile\nDenmark\nEstonia", Shown(document));
        Assert.Equal(0, Count(Drawing(form["list"]!), Selection));
    }

    [Theory]
    [InlineData("Austria", 0, "Austria\nBelgium\nChile")]
    [InlineData("France", 0, "Estonia\nFrance\nGhana")]
    [InlineData("Ghana", 0, "Estonia\nFrance\nGhana")]
    [InlineData("Chile", 1, "Belgium\nChile\nDenmark")]
    [InlineData("Austria", 3, "Austria\nBelgium\nChile")]
    [InlineData("Austria", 99, "Austria\nBelgium\nChile")]
    public void TheChosenOptionIsAlwaysInSight(string chosen, int scrolledTo, string shown)
    {
        using PdfDocument document = List(Countries, height: 46);
        PdfFormField field = PdfForm.Open(document)!["list"]!;
        field.Dictionary.Set(PdfName.Get("TI"), PdfValue.Integer(scrolledTo));
        field.SetValue(chosen);

        Assert.Equal(shown, Shown(document));
        Assert.Equal(1, Count(Drawing(field), Selection));
    }

    [Fact]
    public void EverySelectedOptionIsMarked()
    {
        using PdfDocument document = List(Countries, height: 74);
        PdfForm form = PdfForm.Open(document)!;
        var several = new PdfArray { PdfValue.TextString("Belgium"), PdfValue.TextString("Estonia") };
        form["list"]!.Dictionary.Set(PdfName.Get("V"), PdfValue.Array(several));
        form["list"]!.Dictionary.Set(PdfName.Get("I"), PdfValue.Array(PdfArray.OfNumbers(1, 4)));
        form.RegenerateAppearances();
        Assert.Equal(2, Count(Drawing(form["list"]!), Selection));

        // One new value takes the place of both, and of the note of where they stood.
        form.Set("list", "Chile");
        Assert.Equal(1, Count(Drawing(form["list"]!), Selection));
        Assert.False(form["list"]!.Dictionary.ContainsKey(PdfName.Get("I")));
    }

    [Fact]
    public void AValueThatIsNoOptionIsShownAlone()
    {
        using PdfDocument document = List([], height: 74);
        PdfForm.Open(document)!.Set("list", "Elsewhere");
        Assert.Equal("Elsewhere", Shown(document));
    }

    [Theory]
    [InlineData(1 << 17, "United Kingdom")]
    [InlineData(0, "France\nUnited Kingdom")]
    public void AnOptionWithALabelIsShownByIt(int flags, string shown)
    {
        using PdfDocument document = List([], height: 74);
        PdfForm form = PdfForm.Open(document)!;
        PdfFormField field = form["list"]!;
        field.Dictionary.Set(PdfName.Get("Ff"), PdfValue.Integer(flags));
        field.Dictionary.Set(PdfName.Get("Opt"), PdfValue.Array(new PdfArray
        {
            PdfValue.Array(new PdfArray { PdfValue.TextString("FR"), PdfValue.TextString("France") }),
            PdfValue.Array(new PdfArray { PdfValue.TextString("GB"), PdfValue.TextString("United Kingdom") }),
        }));
        field.SetValue("GB");

        Assert.Equal("GB", field.Value);
        Assert.Equal("United Kingdom", field.DisplayValue);
        Assert.Equal(shown, Shown(document));
        Assert.Equal(["France", "United Kingdom"], field.Options);

        // Text typed into the field has no label.
        field.SetValue("Wales");
        Assert.Equal("Wales", field.DisplayValue);
    }

    [Fact]
    public void AnOptionNoFontHasDoesNotStandInTheWayOfAnother()
    {
        using PdfDocument document = List(["Austria", "\uE000\uE001"], height: 74);
        PdfForm form = PdfForm.Open(document)!;
        form.AppearanceFont = document.Fonts.Helvetica;
        form.Set("list", "Austria");

        Assert.Equal("Austria", form["list"]!.Value);
        Assert.Equal("Austria", Shown(document));
        Assert.Throws<InvalidOperationException>(() => form.Set("list", "\uE000\uE001"));
        Assert.Equal("Austria", form["list"]!.Value);
    }

    private static PdfDocument List(string[] options, double height)
    {
        var document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        PdfFormField field = PdfForm.OpenOrCreate(document)
            .AddComboBox(page, PdfRectangle.FromSize(60, 600, 120, height), "list", options);
        field.Dictionary.Set(PdfName.Get("Ff"), PdfValue.Integer(0));
        field.Dictionary.Set(PdfName.Get("DA"), PdfValue.TextString("/Helv 0 Tf 0 g"));
        return document;
    }

    private static string Shown(PdfDocument document)
    {
        using PdfDocument copy = PdfDocument.Load(document.ToArray());
        PdfForm.Open(copy)!.Flatten();
        return copy.Pages[0].ExtractText().Trim();
    }

    private static int Count(string drawing, string part) => drawing.Split(part).Length - 1;

    private static string Drawing(PdfFormField field) => Encoding.ASCII.GetString(
        field.Widgets[0].GetDictionary(PdfName.Get("AP"))!.GetStream(PdfName.Get("N"))!.DecodedSpan());
}
