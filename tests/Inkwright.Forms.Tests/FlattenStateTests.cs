using System.Text;
using Inkwright.Cos;
using Inkwright.Forms;
using Xunit;

namespace Inkwright.Forms.Tests;

/// <summary>
/// Flattening draws the state a box is in. Real forms often describe only the ticked look, and an
/// unticked box must not come out ticked because of it.
/// </summary>
public class FlattenStateTests
{
    [Theory]
    [InlineData("Off", "Off", false)]
    [InlineData("Off", null, false)]
    [InlineData("Yes", "Yes", true)]
    [InlineData(null, null, false)]
    [InlineData(null, "Off", false)]
    [InlineData(null, "Yes", true)]
    public void DrawsABoxOnlyWhenItIsTicked(string? state, string? value, bool ticked)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        PdfForm form = PdfForm.OpenOrCreate(document);
        PdfFormField box = form.AddCheckBox(page, new PdfRectangle(50, 700, 70, 720), "agree", isChecked: true);

        PdfDictionary widget = box.Widgets[0];
        States(widget).Remove(PdfName.Get("Off"));
        SetName(widget, "AS", state);
        SetName(widget, "V", value);

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        PdfForm.Open(reloaded)!.Flatten();

        Assert.Equal(ticked, DrawsAnything(reloaded.Pages[0]));
        Assert.False(reloaded.Pages[0].Dictionary.ContainsKey(PdfName.Get("Annots")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DrawsOnlyTheChosenButtonOfAGroup(bool statesAreNamed)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        PdfForm form = PdfForm.OpenOrCreate(document);

        var kids = new PdfArray();
        var group = new PdfDictionary();
        group.Set(PdfName.Get("FT"), PdfValue.Name("Btn"));
        group.Set(PdfName.Get("Ff"), PdfValue.Integer(1 << 15));
        group.Set(PdfName.Get("T"), PdfValue.TextString("choice"));
        group.Set(PdfName.Get("V"), PdfValue.Name("second"));
        group.Set(PdfName.Get("Kids"), PdfValue.Array(kids));
        PdfObjectId parent = document.AddObject(PdfValue.Dictionary(group));

        foreach (string name in (string[])["first", "second", "third"])
        {
            PdfDictionary widget = Button(document, name, $"/{name} MP");
            widget.Set(PdfName.Get("Parent"), PdfValue.Reference(parent));
            if (statesAreNamed)
                widget.Set(PdfName.Get("AS"), PdfValue.Name(name == "second" ? name : "Off"));

            PdfObjectId id = document.AddObject(PdfValue.Dictionary(widget));
            kids.Add(PdfValue.Reference(id));
            page.Annotations.RawArray.Add(PdfValue.Reference(id));
        }

        var fields = new PdfArray(PdfValue.Reference(parent));
        form.Root.Set(PdfName.Get("Fields"), PdfValue.Array(fields));

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());
        PdfForm.Open(reloaded)!.Flatten();

        PdfDictionary drawn = reloaded.Pages[0].Resources.GetDictionary(PdfName.Get("XObject"))!;
        PdfStream only = drawn.GetStream(Assert.Single(drawn.Keys.ToArray()))!;
        Assert.Contains("/second MP", Encoding.ASCII.GetString(only.DecodedSpan()), StringComparison.Ordinal);
    }

    [Fact]
    public void FlatteningAnnotationsDoesNotTickABoxEither()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        PdfForm form = PdfForm.OpenOrCreate(document);
        PdfDictionary widget = form.AddCheckBox(page, new PdfRectangle(50, 700, 70, 720), "agree").Widgets[0];
        States(widget).Remove(PdfName.Get("Off"));
        widget.Remove(PdfName.Get("AS"));

        using PdfDocument reloaded = PdfDocument.Load(document.ToArray());

        Assert.Equal(0, reloaded.Pages[0].Annotations.Flatten(_ => true));
        Assert.False(DrawsAnything(reloaded.Pages[0]));
    }

    private static PdfDictionary Button(PdfDocument document, string state, string content)
    {
        var drawing = PdfStream.FromData(Encoding.ASCII.GetBytes(content), compress: false);
        drawing.Dictionary.Set(PdfName.Get("Type"), PdfValue.Name("XObject"));
        drawing.Dictionary.Set(PdfName.Get("Subtype"), PdfValue.Name("Form"));
        drawing.Dictionary.Set(PdfName.Get("BBox"), PdfValue.Array(PdfArray.OfNumbers(0, 0, 20, 20)));

        var states = new PdfDictionary();
        states.Set(PdfName.Get(state), PdfValue.Reference(document.AddObject(PdfValue.Stream(drawing))));
        var appearance = new PdfDictionary();
        appearance.Set(PdfName.Get("N"), PdfValue.Dictionary(states));

        var widget = new PdfDictionary();
        widget.Set(PdfName.Get("Type"), PdfValue.Name("Annot"));
        widget.Set(PdfName.Get("Subtype"), PdfValue.Name("Widget"));
        widget.Set(PdfName.Get("Rect"), PdfValue.Array(PdfArray.OfNumbers(50, 700, 70, 720)));
        widget.Set(PdfName.Get("AP"), PdfValue.Dictionary(appearance));
        return widget;
    }

    private static PdfDictionary States(PdfDictionary widget) =>
        widget.GetDictionary(PdfName.Get("AP"))!.GetDictionary(PdfName.Get("N"))!;

    private static void SetName(PdfDictionary dictionary, string key, string? value)
    {
        if (value is null)
            dictionary.Remove(PdfName.Get(key));
        else
            dictionary.Set(PdfName.Get(key), PdfValue.Name(value));
    }

    private static bool DrawsAnything(PdfPage page) =>
        Encoding.ASCII.GetString(page.GetContent()).Contains(" Do", StringComparison.Ordinal);
}
