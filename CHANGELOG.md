# Changelog

Notable user-visible changes are recorded here. The project follows semantic versioning while its
public API is pre-1.0; breaking changes are called out explicitly.

## 0.3.3 — 2026-12-31

### Added

- Fonts are found by their names in Chinese, Japanese, Korean and other languages, such as 宋体,
  ＭＳ ゴシック or 맑은 고딕. Until now such a name found nothing, or another font: `MS 明朝` was taken for
  any font whose name starts with MS.
- Every font of a `.ttc` file is found, not only the first: MS PGothic, NSimSun, PMingLiU, Dotum, Cambria
  Math. `SystemFonts.Find` answers `msgothic.ttc,2` for them, and `Embed` and `TrueTypeFont.Load` read
  that. See [Embedding and Subsetting](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/text.md#embedding-and-subsetting).
- `TrueTypeFont.FamilyNames`, `TrueTypeFont.Face` and `TrueTypeFont.Parse(data, face)`.

### Changed

- `TrueTypeFont.FamilyName` and `PostScriptName` are the English names whenever the font has them. They
  were the last ones in the file, so SimSun called itself 宋体.
- A JBIG2 image that asks for far more pixels to be decoded than its size and its data can need is refused
  with `NotSupportedException`. Fewer than a hundred bytes could keep the decoder busy for over a minute.
  See [JBIG2](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/images.md#jbig2).
- A sampled function with more than four inputs is interpolated with lines even if it asks for splines. One
  color could take a second.

### Fixed

- Damaged files no longer end in exceptions the library does not document, such as
  `IndexOutOfRangeException`, `OverflowException` or `ArgumentOutOfRangeException`. Found by fuzzing:
  damaged CFF fonts, functions with half a domain, JBIG2 symbols of negative size, stream lengths near
  the largest integer, Flate data that asks for a preset dictionary, damaged Brotli data, an empty name of a
  character map, and encryption dictionaries that ask for a longer key than their revision has.
- Bold SimSun and MingLiU were drawn with SimSun-ExtB and MingLiU-ExtB, which lack the common characters.
- A font from a `.ttc` file embedded whole, with `subset: false`, brought the entire collection, which a
  viewer cannot use.
- An OpenType font with CFF outlines was embedded with the signature of a TrueType one when subset.
- A damaged font whose character map claims every character over and over could take seconds to read, and one with
  a cut map or glyph table stopped with `ArgumentOutOfRangeException`.
- A JPEG whose header claims more pixels than an array holds is refused with `NotSupportedException`; it
  failed with `OverflowException` or ran out of memory.

## 0.3.2 — 2026-12-31

### Added

- `PdfFontFallback` finds other fonts for the characters a font lacks, such as emoji in text set in
  Calibri. `Split` cuts text into pieces that one font each can draw, and `Measure` gives the width of
  the whole. See [Characters a Font Lacks](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/text.md#characters-a-font-lacks).
- `PdfFont.CountCodes` says how many codes a text is written as, which is what letter spacing counts.
- `StructureElement.ColumnSpan`, `RowSpan` and `HeaderScope` say how much of a table a cell covers and
  what a header cell is for.

### Changed

- **A table cell that has content and starts past the last column stops the report with a
  `LayoutException`.** It was left out without a word, so a total could be missing from an invoice.
  Add a column, or check the spans of the row. Empty cells there are still ignored.
- Chinese and Japanese punctuation stays with its text: a full stop or a closing bracket no longer starts
  a line, and an opening bracket no longer ends one. Lines of such text can break elsewhere than before. See
  [Text](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/layout.md#text).
- Tagged reports write `Scope` on header cells and `ColSpan` on wide ones. PDF/UA asks for the first, and
  without the second a screen reader names the wrong columns after a wide cell.
- Joiners, direction marks and variation selectors are written only if the font has an empty glyph
  without width for them. They printed as boxes, question marks, gaps or, in Segoe UI Emoji, as signs.
- A character outside the basic plane, such as an emoji, prints as one `?` in a built-in font and is
  measured as one. It was written as two and measured as a space.
- Reports, stamps and notes also look for missing characters in Segoe UI Emoji, Noto Emoji and fonts of
  signs, Thai and Devanagari, and pass over fonts that hold emoji only as colored pictures.
- `Inkwright` and `Inkwright.Signing` need `System.Security.Cryptography.Pkcs` 10.0.16 or later.

### Fixed

- Text in Wingdings, Webdings and Symbol prints the signs of the font. Every one of them came out as a
  box unless the text used the private codes U+F020 to U+F0FF.
- `FindText` and `RedactText` work on pages with an emoji or another character outside the basic plane.
  Any search on such a page failed with `ArgumentException`, whatever the phrase.
- Half of an emoji, left by cutting a string at a fixed length, no longer raises `ArgumentException`
  when it is drawn, measured or searched for.
- XMP metadata stays valid XML when a title or another property holds a control character, like the line
  break U+000B of Word. The packet was unreadable, and `PdfAProfile.Apply` refused the document.
- `ExportXfdf` writes comments that hold U+FFFE or U+FFFF; it failed with `ArgumentException`.
- `SaveIncremental` writes the new date and producer into the XMP metadata too. Only the document information
  got them, so a PDF/A-1 file stopped conforming with any update made a second or more after it was saved.
- `PdfUaProfile.Declare` for PDF/UA-2 followed by `SaveIncremental` keeps the namespace it adds to the
  structure tree root; it was missing from the file.
- `ExtractText` and `ToMarkdown` keep the parts of an emoji and the accents of a letter in order. On lines
  of more than 16 letters they could change places.

## 0.3.1 — 2026-12-29

### Fixed

- Pages copied from a document that was never saved keep their text. `PdfDocument.Merge`,
  `ExtractPages`, `Pages.Import`, `ImportAll` and `ImportMany` copied embedded fonts before they were
  complete, so the copy printed other characters in place of the text, without an exception. This
  included reports and documents that `Render` had just returned. See
  [Merging and Splitting](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/merging.md#join-and-split).
- `RedactText` finds a phrase in embedded fonts of a document that was never saved. It removed nothing
  there and reported no glyphs, so the phrase stayed in the file; if you redact before the first save,
  check the files made so. `Redact` with a rectangle could take other letters than those under it.
- `ExtractText`, `FindText`, `ToMarkdown` and `PdfAProfile.Validate` read such a document like a saved
  one. The first three returned no text and the last reported its fonts as not embedded.
- Saving a document again no longer adds an unused object for every embedded font.

## 0.3.0 — 2026-12-29

### Changed

- `AreSubsequentChangesPermitted` also judges signatures that certify nothing. Filling in, signing
  and commenting stay permitted after them; a replaced page, a new text field or a script is now a
  violation. Before, any change passed as long as no certification or field lock was involved. See
  [Verification](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/signing.md#verification).
- The name of a group in a `PdfFieldLock` stands for every field in it: `Include("customer")`
  freezes `customer.name`, where it froze nothing, and `Exclude("customer")` leaves it free.
- `PdfForm.Flatten` keeps the look a field came with and draws it again only when it is out of date
  or missing. Before, every text field was drawn again and lost the font, spacing and formatting the
  form had given it. Fields a viewer hides are removed without being drawn, where their values used
  to appear on the page. See
  [Flattening](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/forms.md#flattening).
- A list box is drawn with its options and marks the chosen ones, where it showed the chosen value
  only. Lists and combo boxes show the label of an option instead of its export value, and
  `PdfFormField.DisplayValue` returns that label.
- `ExtractText` reads turned text along its own baseline and puts the most common direction of the page
  first. `PdfLetter.Bounds` and `PdfLetter.End` follow the angle of the glyph; both described the glyph
  as if it stood upright. Nothing changes for upright text. See
  [Turned Text](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/text.md#turned-text).
- A report throws `LayoutException` when a page header or footer does not fit on the page or a section
  is not over after 20,000 pages. The header was left out before, and the report ended there.

### Fixed

- Verification notices changes after a certification or a field lock that it used to miss: another
  look or default value on a field, new fields, widgets that belong to no field, scripts, layers and
  other catalog entries, page actions, the title, changed tags, and removed validation data.
- The rules of a signature are read from the revision it covers. An update could write the signature
  dictionary again without its `DocMDP` entry and go unnoticed.
- Filling in a certified document that needs a password is no longer reported as a violation.
- A signature is recognised as covering the whole file when a comment precedes its value, and no
  longer when the gap holds more than that value.
- One signature that cannot be decoded no longer stops `Verify` with `AsnContentException`.
- A filled multi-line field breaks long lines to its width instead of cutting them off, a comb field
  puts each letter in its cell, and an automatic size shrinks until the text fits.
- Writing a value keeps the background, the border and the rotation of the field.
- A currency sign written as an escape in the format of a field, such as `"\u20ac"`, shows as `€`.
- Text printed on its side or at an angle no longer comes out one letter per line, and tables and
  Markdown are recognised on such pages.
- An incremental save of a file with a nested page tree no longer writes every page again when the
  pages have not changed.
- A page added to a file whose page tree sets `/Rotate` or `/CropBox` for all pages is no longer turned
  or cropped by it.
- A table cell after a column span gets the width of its own column instead of a column further left.
- Lines are no longer broken at no-break spaces, after a leading minus, or where the style changes
  inside a word.

## 0.2.2 — 2026-12-29

### Fixed

- A table row that crosses the bottom of a page no longer loses text. A row that a page can hold
  moves to the next page whole; a taller one is divided and continues under the repeated header.
  Reports with such rows can take more pages than before. A cell with a `Height` or `MaxHeight` of
  its own still cuts what does not fit. See
  [Tables](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/layout.md#tables).
- `PdfForm.Flatten` no longer ticks unticked check boxes and radio buttons in forms that describe
  only the ticked look.
- `RedactText` removes text the page does not show, such as the recognised text under a scan, text
  clipped away or outside the page, and text set at an angle, where it removed nothing. On a
  scanned page the scan goes too, as an image that overlaps the phrase always did; with
  `RemoveImages` off the words stay readable in the picture's data under the redaction box. See
  [Physical Redaction](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/reading.md#physical-redaction)
  for what it does not find.
- `FindText` and `MarkText` find text set at an angle.
- Saving a copy no longer changes how the open document is encrypted. An incremental save or a
  signature made after `Save` or `ToArray` on an encrypted document produced a file other programs
  could not read, and a plain document was marked as encrypted after an encrypted copy was saved.
- An aligned text that ends on one page is no longer printed again on the next, letter by letter,
  beside a longer neighbour in the same row. With a longer text the report ran to 20,000 pages.
- A page break at the top of a page is ignored inside nested columns and below a page header built
  from a column. The first case ran the report to 20,000 blank pages, the second stopped it with
  `LayoutException`.

## 0.2.1 — 2026-12-23

### Fixed

- Reports print Russian, Greek, Polish and other text outside Western European in the default fonts,
  where it came out as `?`. Such text is set in an installed font of the same design, which is
  embedded. Characters missing from an installed font that the style names come from other installed
  fonts. Text the built-in fonts cover is written as before. See
  [Text the font does not cover](https://github.com/WrightDocumentSuite/inkwright/blob/main/docs/layout.md#text-the-font-does-not-cover).
- Visible signatures, stamps, free-text notes and redaction labels show such text as well.
- On a machine without fonts, such as a minimal container, this text still prints as `?`. Install
  a font package there or pass a font to the style.
- Tabs, narrow spaces and invisible marks no longer print as `?` or as a box.
- A long word of emoji no longer stops a report with `ArgumentException`, and a word cut at the end
  of a line keeps every letter together with its accents.
- `PdfFont.Supports` says yes for `|`, `ð`, `µ`, the no-break space and the soft hyphen in the
  built-in fonts, which could always write them.
- Text extraction no longer loses `|` and `ð` or reads the `fi` and `fl` ligatures as `f` in fonts
  that identify their letters by glyph name only.

## 0.2.0 — 2026-12-15

### Changed

- **Breaking**. Password fields reject nonempty assignments. FDF and XFDF imports skip
  password values and warn. Passwords are omitted from field appearances and exports.
- **Breaking**. `ExtractPages` and `ImportMany` reject repeated, removed and foreign pages
  before copying. Use separate page imports for independent copies.
- Text appearances use the drawing font's character codes. Set `PdfForm.AppearanceFont` for
  reproducible output. Missing glyphs now raise an error before a value is replaced.

### Fixed

- Path-based saves replace the destination only after the new PDF has been written and closed.
- Redaction accounts for rotated and reflected text and retains pending marks on failure.
  Selected pages and redacted widgets no longer leave the corresponding excluded fields behind.
  Page selection also filters tagged content and preserves the selected page labels.
- Incremental saves track indirect resource dictionaries and separate widgets and reserve
  object numbers used by cross-reference streams missing from their own index.
- Profile helpers preserve other XMP declarations and extension schemas. The veraPDF sample
  gate now covers PDF/A-4e and PDF/A-4f.
- Reading and editing embedded files works across child nodes of a name tree.

## 0.1.5 — 2026-11-09

### Added

- CI validates one sample per PDF/A and PDF/UA claim with veraPDF, independently of the library's
  own validators.

### Changed

- Redaction now refuses with `PdfRedactionException` when content cannot be checked against the
  regions (unresolved font, Form XObjects nested past 12 levels, or a form that draws itself)
  instead of returning normally with that content left in place.

### Fixed

- Text extraction from Standard 14 Symbol fonts without explicit encoding now uses the built-in
  Greek and mathematical character mapping instead of Latin StandardEncoding.
- Embedded TrueType CID fonts now declare empty glyph slots retained by subsetting in `CIDSet`,
  fixing independent PDF/A-2/3 and PDF/UA-1 validation failures.
- PDF/UA-2 declarations select PDF 2.0 and supply a missing namespace on a single `Document` root;
  the validator now rejects the wrong version and root namespace.

- Redaction removes `ActualText`, `Alt` and `E` from marked-content sequences and structure
  elements whose content it touched; they used to keep the removed text extractable.
  `PdfRedactionResult.SemanticEntriesRemoved` reports how many went.
- Redacting a Form XObject affects only the selected placement. Other pages and other placements
  of the same form keep the original, and image entries are kept while another page draws them.
- DocMDP and FieldMDP verification compares each page's resource graph, so changing a Form
  XObject, image or font behind an unchanged content stream is reported as a modification.
- An image whose `/SMask` or `/Mask` refers back to itself raises `PdfFormatException` instead of
  overflowing the stack and ending the process; over-long mask chains raise
  `PdfResourceLimitException`.

## 0.1.4 — 2026-11-08

### Added

- Per-document `PdfResourceLimits` with typed `PdfResourceLimitException` failures for untrusted
  input, xref, object, parser, and stream-decoding budgets.
- Cancellation-aware asynchronous RFC 3161 signing and document-timestamp APIs, including a
  reusable `HttpTimestampAuthority` transport.
- Cross-platform CI, locked dependency graphs, package/API/Source Link validation, Native AOT
  package smoke tests, corpus automation, and fuzz regression replay.
- Source-generator diagnostics for unsupported form shapes and types that cannot be reconstructed.
- Physical PDF redaction (`Inkwright.Redaction`: `PdfPage.Redact`, `PdfPage.RedactText`,
  `PdfPage.ApplyRedactions`, `PdfDocument.RedactText`, `PdfDocument.ApplyRedactions`, and
  `PdfAnnotationCollection.AddRedaction`) that rewrites page and Form XObject content streams to
  remove intersecting glyphs (with `TJ` kerning compensation), inline/XObject images, and
  annotations before painting the redaction overlay artifact.
- `DocMDP` (`P = 1, 2, 3`) and `FieldMDP` (`All`, `Include`, `Exclude`) modification verification
  across incremental PDF revisions in `Inkwright.Signing` (`PdfSignatureInfo.FieldLock`,
  `AreSubsequentChangesPermitted`, `ModificationViolations`).

### Changed

- Pin SDK 10.0.403 exactly and refresh SDK-owned linker dependencies in the committed lock files;
  servicing SDK selection must not silently change a locked restore.

- The package version is `0.1.4` and package validation compares against the latest
  published `0.1.3` API baseline.
- Test, interoperability, cryptography, and benchmark dependencies are pinned centrally to their
  audited versions and restored from committed lock files.

### Fixed

- Form mappings now handle C# keyword identifiers, nested generics, readonly/required members,
  nullable and escaped attribute literals, and unsupported shapes without crashing compilation.
- Asynchronous signing and timestamping are transactional for caller-owned documents: cancellation
  or TSA failure no longer leaves an abandoned signature field behind; non-zero object generations,
  encryption, existing signatures, and PDF/A-4 information-dictionary suppression survive the
  private snapshot. Sources whose cross-reference table had to be rebuilt are rejected rather than
  silently rewritten.
- RFC 3161 responses must echo the request nonce, consume the complete DER payload, and carry a
  cryptographically valid CMS signature before a token is embedded.
- Reader resource accounting bounds cumulative decode work and structural parsing without caching
  a truncated stream as a successful decode.
- `SHAKE256` detached CMS signing and verification in `Inkwright.Signing` now route through the
  custom ASN.1 CMS builder and verifier on platforms where `Shake256.IsSupported` is true but
  `SignedCms` does not recognize the XOF OID (`2.16.840.1.101.3.4.2.18`).

Previous immutable package artifacts are available from NuGet. Source tags are available from
`v0.1.2` onward; every new release must add its matching tag as described in the release checklist.
