# Layout

`Inkwright.Layout` describes a document as content, not as pages. The engine lays it out twice: the
first pass counts pages, the second draws — so a footer can say "page 3 of 12" even though nobody
knew that number when the document was described.

## Measure and Draw

Every element answers two questions. `Measure` reports what it would do with the offered space and
changes nothing. `Draw` does it.

```csharp
public abstract SpacePlan Measure(LayoutSize available, LayoutContext context);
public abstract void Draw(LayoutSize available, LayoutContext context);
```

`SpacePlan` is not a size but a decision: `Empty`, `Wrap` (does not fit here at all), `Partial` (part
fits, the rest on the next page), or `Full`. It is `Partial` that lets content flow across pages
without a second layout model.

An element that drew part of itself remembers its position; `Reset` returns it to the start. The
counting pass runs without a canvas: state advances, but no drawing happens.

## Coordinate System

Layout thinks top-down; PDF thinks bottom-up. The flip happens once in the page matrix; afterward
`(0, 0)` is the top-left corner of the current element and `y` grows downward. Text and images are
flipped back inside `LayoutCanvas`; everything else — rectangles, lines, clips — works naturally in
y-down.

## Fluent Description

Every decoration returns a slot inside itself, so the chain reads like the nesting it creates:

```csharp
page.Content()
    .Padding(20)
    .Background("#F5F5F5", cornerRadius: 4)
    .Padding(12)
    .Text("Framed with padding");
```

Containers:

```csharp
container.Column(column => { column.Spacing(8); column.Item().Text("…"); });
container.Row(row => { row.ConstantItem(120).Text("left"); row.RelativeItem(2).Text("wider"); });
container.Table(table => { … });
container.Image(image, ImageFit.Contain);
container.Canvas(60, (canvas, size) => canvas.FillRectangle(0, 0, size.Width, size.Height, PdfColor.Red));
container.PageBreak();
container.Line(0.5, PdfColor.Gray(0.8f));
container.Spacer(12);
```

Placement and sizing: `AlignLeft`, `AlignCenter`, `AlignRight`, `AlignTop`, `AlignMiddle`,
`AlignBottom`, `Width`, `Height`, `MinHeight`, `MaxWidth`, `ShowIf`.

## Text

```csharp
container.Text(text =>
{
    text.Style(TextStyle.Default.FontSize(11).FontFamily("Segoe UI"));
    text.Justify();
    text.Span("Normal text, ");
    text.Span("emphasized", TextStyle.Default.Bold().FontColor("#B3261E"));
    text.Span(", and normal again.");
    text.Line(string.Empty);
    text.PageNumbers("Page {0} of {1}");
});
```

Lines break greedily at points where wrapping is allowed: spaces, hyphens, slashes, and CJK glyph
boundaries. A word that does not fit whole is split character by character. Justification stretches
gaps between words and never the words themselves; the last line of a paragraph stays ragged.

Some places look like a break and are none:

- **No-break spaces** (U+00A0, U+202F and the digit-wide U+2007) keep `10 000 €` or `Mr. Smith` on one
  line. When no line is wide enough for the whole, it breaks at these spaces after all.
- **A hyphen, dash or slash at the start of a word** belongs to what follows: `-5` and `--output` stay
  whole. Inside a word the line may end after it.
- **A change of style inside a word.** `text.Span("Ink").Span("wright", bold)` is one word.
- **Chinese and Japanese punctuation.** A full stop, a comma, a closing bracket or an iteration mark
  never starts a line; it takes the character before it along. An opening bracket or a currency sign
  never ends one. The signs are those of Word's default setting, so small kana may start a line.

There is no hyphenation, and punctuation does not hang into the margin.

Style is an immutable record, so inheritance is free and identical styles compare by value. One text
object is emitted per line, and consecutive fragments of the same style are merged into one show
operator: a page with a hundred-word paragraph contains a few operators, not six hundred.

The font resolves by family: the built-in fourteen fonts first, then system-installed (`SystemFonts`), then
Helvetica. Explicit `TextStyle.Font(font)` overrides everything.

### Text the font does not cover

The built-in fonts only have the letters of Western European languages. When a run of text has
others, such as Russian, Greek or Polish ones, the whole run is set in an installed font of the same
design. That font is embedded, reduced to the glyphs in use:

| The style asks for | Installed fonts to choose from, in this order |
|---|---|
| Helvetica, Arial | Arial, Liberation Sans, Arimo, DejaVu Sans, Noto Sans |
| Times, Times New Roman | Times New Roman, Liberation Serif, Tinos, DejaVu Serif, Noto Serif |
| Courier, Courier New | Courier New, Liberation Mono, Cousine, DejaVu Sans Mono, Noto Sans Mono |

The first font with every letter of the run is taken, or else the one with the most of them. What
the run's font still lacks comes from other installed fonts one character at a time: Chinese
letters, emoji, or a lone sign such as `₽` or `✓`. The same goes for characters missing from an
installed font that the style names, like Segoe UI above. Fonts whose licence forbids embedding are
passed over, and so are fonts that keep emoji only as colored pictures, such as Noto Color Emoji.
Text the built-in fonts cover still embeds nothing.

For single characters these families are searched in this order: Arial, DejaVu Sans, Liberation Sans,
Noto Sans, Segoe UI, Segoe UI Symbol, Segoe UI Emoji, Noto Emoji, Noto Sans Symbols, Noto Sans
Symbols 2, Symbola, Leelawadee UI, Noto Sans Thai, Nirmala UI, Noto Sans Devanagari, SimSun, Microsoft
YaHei, Noto Sans CJK SC and JP, Yu Gothic, Malgun Gothic, Arial Unicode MS. For bold text SimSun comes
last, because it has no bold face. Emoji come from Segoe UI Emoji or Noto Emoji whenever one of them is
installed, in one color. An emoji made of several, like a family or a hand with a skin tone, prints as
its parts side by side.

- **On a machine without fonts**, such as a minimal container, all these characters print as `?`,
  and no exception is raised. Install fonts there: on Debian and Ubuntu `fonts-liberation`, drawn
  like the built-in fonts, together with `fonts-dejavu-core`, which adds `₽` and other signs. Or
  ship a font file with the application: `TextStyle.Default.Font(document.Fonts.Embed("MyFont.ttf"))`.
- **A character that no installed font has** prints as `?`, or as an empty box if its run has moved
  to an installed font. Half of an emoji, left by cutting a string at a fixed length, is one of them.
- **Line breaks can differ between machines** with different fonts. Pass a font when the output has
  to be the same everywhere. A font passed with `TextStyle.Font(font)` is never replaced, not even
  for a single character; `font.Supports(codePoint)` tells beforehand what it covers. To give such text
  emoji, cut it with [`PdfFontFallback`](text.md#characters-a-font-lacks) and add a span for each piece.
- **Hebrew and Arabic** letters are printed from left to right and are not joined.

A custom element that calls `LayoutContext.ResolveFont(style)` gets the font of the style; the call
does not see the text.

## Tables

```csharp
container.Table(table =>
{
    table.Columns(ColumnWidth.Fraction(4), ColumnWidth.Fixed(60), ColumnWidth.Fraction(1));
    table.Grid(0.4, PdfColor.Gray(0.8f));
    table.CellPadding(6);

    table.Header()
        .Background(PdfColor.Parse("#EFF3F8"))
        .Text("Description", TextStyle.Default.Bold())
        .Text("Qty")
        .Text("Amount");

    foreach (var line in lines)
        table.Row().Text(line.Name).Text(line.Quantity).Text(line.Total);
});
```

A cell with a column span takes the width of all the columns it covers, and the next cell starts after
them. A cell with content that starts beyond the last column has no place to stand, so the report stops
with a `LayoutException` that names the row and the cell. Empty cells there are ignored.

Header rows repeat at the top of every page the table occupies. Their state is reset before each
page — otherwise the repeat would come out empty because text in a cell remembers how much it already
drew.

A row that does not fit in the space left on the page moves to the next page whole. A row taller than
a page is divided: it starts where it stands, each cell continues on the next page under the repeated
header, and a cell that has shown everything stays empty there. A page break inside a cell divides the
row in the same way.

A cell with a `Height` or `MaxHeight` of its own is the exception. It shows what fits into that height
and drops the rest, so that a form with fixed boxes keeps its page count. Use `MinHeight` when the box
may grow.

## Page Breaks

`container.PageBreak()` ends the page. A break that lands at the top of a page has already done its
job and yields space instead of leaving a blank sheet behind. The page header and footer do not count
as content above the break.

## When Nothing Fits

An element that will not fit on any page throws `LayoutException` with an element tree in
`ElementTrace`:

```
Nothing fitted on page 2, so the layout would never finish.

Element tree:
Container
  ColumnElement
    Container
      TextElement
    Container
      ConstrainedElement
```

The name in the trace comes from `DebugName` when set; otherwise from the element type.

Two more cases throw `LayoutException` instead of handing over a report with something missing:

- A page header or footer that does not fit on the page.
- A section that is not over after 20,000 pages. Nearly always an element never finishes; for a report
  that really is that long, use several sections, because each is counted on its own.

## Custom Drawing

Where the model is not enough, you can take the canvas:

```csharp
container.Canvas(80, (canvas, size) =>
{
    canvas.FillRectangle(0, 0, size.Width, size.Height, PdfColor.Parse("#EEF2FF"));
    canvas.DrawLine(0, size.Height / 2, size.Width, size.Height / 2, 1, PdfColor.Blue);
});
```

`LayoutCanvas` provides rectangles, rounded rectangles, lines, strokes, text, images, and clips in
layout coordinates; `canvas.Content` is the full low-level `ContentCanvas`.
