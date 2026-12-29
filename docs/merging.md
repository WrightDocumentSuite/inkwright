# Merging and Splitting

## Join and Split

```csharp
using PdfDocument merged = PdfDocument.Merge(first, second, third);
merged.Save("book.pdf");

using PdfDocument chapter = book.ExtractPages(0, 1, 2, 7);
```

The source stays unchanged. Each page must occur once at most in a call to `ExtractPages`
or `ImportMany`. Repeated, removed or foreign pages raise `ArgumentException` before copying.
Use separate calls to `Import` for independent copies of a single page without catalog data.

A source does not have to be saved first: a report that was just rendered can be joined as it is. The
copy holds the letters drawn up to that moment, and the source can be drawn on further.

## What Moves Besides Pages

Copying pages is the easy half of merging. Bookmarks that point to them, names other files use to reference them, form fields whose widgets sit on them, and the structure tree that makes them accessible — all of that lives in the catalog, and a merge that forgets them yields a file that looks right but behaves like a stack of pictures.

| What | How it is transferred |
| --- | --- |
| Bookmarks | kept if they still lead somewhere; a node without its own destination remains if at least one child remains |
| Named destinations | conflicting names are renamed; references to them are redirected |
| AcroForm fields | conflicting full names are renamed (§12.7.3.2); `/DR`, `/DA`, `/Q`, and `/CO` are merged |
| Structure tree | `/StructParents` and `/StructParent` keys are shifted; `/ParentTree` is rebuilt (§14.7.4.4) |
| Page labels | source numbering, style and prefix follow each page, including reordered selections |
| Attachments | conflicting names are renamed |
| Layers | groups and the off list are transferred; otherwise hidden content would become visible |

What the target document already had stays as it was: a resource name the target already owned keeps its previous meaning; otherwise its own fields would redraw with someone else's fonts.

## Selecting a subset

Extracting or removing pages prunes their widgets, empty field branches, calculation references
and page-specific structure entries. A group that loses children also loses its combined text
alternative. Reopen any existing form handle after changing the page set. Shared fields keep the
value displayed by surviving widgets. Document attachments are still copied. Use a full save with
`RemoveUnusedObjects = true` to discard unreachable earlier objects. Page selection alone does
not sanitize metadata, embedded files or other document-wide references.

## Why a Bookmark Loses Its Name

After merging, a bookmark that pointed to a named destination instead points directly at the page. That is more reliable: the name may have been renamed due to a conflict, but a page is a page.

## Page Labels During Merge

A document without its own labels still gets one range. Without that, the previous document's Roman numerals would spill onto pages that did not ask for them.

## Copying One Page at a Time

```csharp
PdfPage copy = target.Pages.Import(page);
IReadOnlyList<PdfPage> copies = target.Pages.ImportMany(source, [source.Pages[0], source.Pages[4]]);
```

`Import` copies one page's graph and nothing else. `ImportMany` and `ImportAll` additionally transfer all catalog scaffolding, as `Merge` does.

Shared objects are copied once: pages that shared a font or image still share them after the move. Links between transferred pages are preserved — each gets a number in the new document before the first one is copied. A link to a page that was not requested is broken: otherwise that page and everything it draws would have come along into the new document.
