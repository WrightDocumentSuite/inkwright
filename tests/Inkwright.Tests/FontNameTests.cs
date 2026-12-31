using System.Buffers.Binary;
using Inkwright.Content;
using Inkwright.Cos;
using Inkwright.Fonts;
using Xunit;

namespace Inkwright.Tests;

/// <summary>Fonts known by names in several languages, and files that hold several fonts.</summary>
public sealed class FontNameTests : IDisposable
{
    private const int Windows = 3;
    private const int Macintosh = 1;
    private const int English = 0x409;
    private const int Chinese = 0x804;
    private const int Japanese = 0x411;
    private const int Family = 1;
    private const int PostScript = 6;

    private readonly string _directory = Directory.CreateTempSubdirectory("inkwright-font-names-").FullName;

    [Fact]
    public void AFontIsKnownByItsNameInEveryLanguage()
    {
        var font = TrueTypeFont.Parse(Song());

        Assert.Equal("SimSun", font.FamilyName);
        Assert.Equal("SimSun", font.PostScriptName);
        Assert.Equal(["SimSun", "宋体"], font.FamilyNames);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnglishIsPreferredWhereverItStands(bool last)
    {
        (int, int, int, int, string)[] names =
        [
            (Windows, 1, English, Family, "MS PGothic"),
            (Windows, 1, English, PostScript, "MS-PGothic"),
            (Windows, 1, Japanese, Family, "ＭＳ Ｐゴシック"),
            (Windows, 1, Japanese, PostScript, "ＭＳ-Ｐゴシック"),
        ];

        var font = TrueTypeFont.Parse(TestFont.Named("A", last ? [names[2], names[3], names[0], names[1]] : names));

        Assert.Equal("MS PGothic", font.FamilyName);
        Assert.Equal("MS-PGothic", font.PostScriptName);
    }

    [Fact]
    public void AFontWithoutAnEnglishNameKeepsTheOneItHas()
    {
        var font = TrueTypeFont.Parse(TestFont.Named("A", (Windows, 1, Chinese, Family, "站酷 快乐体")));

        Assert.Equal("站酷 快乐体", font.FamilyName);
        Assert.Equal("站酷快乐体", font.PostScriptName);
    }

    [Fact]
    public void AMacintoshNameInAnotherScriptIsNotReadAsLatin()
    {
        var font = TrueTypeFont.Parse(TestFont.Named(
            "A",
            (Macintosh, 1, 11, Family, "\u0082l\u0082r"),
            (Macintosh, 0, 0, Family, "Hiragino"),
            (Windows, 1, Japanese, Family, "ヒラギノ")));

        Assert.Equal("Hiragino", font.FamilyName);
        Assert.Equal(["Hiragino", "ヒラギノ"], font.FamilyNames);
    }

    [Fact]
    public void MacintoshNamesDoNotPutEveryWeightInOneFamily()
    {
        string book = Write("a.ttf", TestFont.Named(
            "A", (Macintosh, 0, 0, Family, "Artifakt Element"), (Windows, 1, English, Family, "Artifakt Element Book")));
        string regular = Write("b.ttf", TestFont.Named(
            "A", (Macintosh, 0, 0, Family, "Artifakt Element"), (Windows, 1, English, Family, "Artifakt Element")));
        Dictionary<string, string> index = SystemFonts.BuildIndex([book, regular]);

        Assert.Equal(["Artifakt Element Book"], TrueTypeFont.Load(book).FamilyNames);
        Assert.Equal(regular, SystemFonts.Find(index, "Artifakt Element", bold: false, italic: false));
        Assert.Equal(book, SystemFonts.Find(index, "Artifakt Element Book", bold: false, italic: false));
    }

    [Theory]
    [InlineData("SimSun")]
    [InlineData("宋体")]
    [InlineData("ABCDEF+宋体")]
    [InlineData("NSimSun", 1)]
    [InlineData("新宋体", 1)]
    [InlineData("MS PGothic", 2)]
    [InlineData("ＭＳ Ｐゴシック", 2)]
    [InlineData("MS Pゴシック", 2)]
    public void EveryFontOfACollectionIsFoundByAnyOfItsNames(string family, int face = 0)
    {
        string file = Write("a.ttc", Three());
        Dictionary<string, string> index = SystemFonts.BuildIndex([file]);

        string? path = SystemFonts.Find(index, family, bold: false, italic: false);

        Assert.NotNull(path);
        Assert.Equal(face == 0 ? file : $"{file},{face}", path);
        Assert.Equal(face, TrueTypeFont.Load(path).Face);
    }

    [Theory]
    [InlineData("MS 明朝")]
    [InlineData("ＭＳ 明朝")]
    [InlineData("新細明體")]
    public void AFamilyNobodyHasIsNotTakenForAnotherWithTheSameLatinLetters(string family)
    {
        Dictionary<string, string> index = SystemFonts.BuildIndex([Write("a.ttc", Three())]);

        Assert.Null(SystemFonts.Find(index, family, bold: false, italic: false));
    }

    [Fact]
    public void TheNameOfAFileDoesNotStandForTheStyleOfAnotherFont()
    {
        string plain = Write("simsun.ttf", Song());
        string another = Write("simsunb.ttf", TestFont.Named("𠀀", (Windows, 1, English, Family, "SimSun-ExtB")));
        string unnamed = Write("oldface.ttf", TestFont.Named("A"));
        string bold = Write("oldfacebd.ttf", TestFont.Named("A"));
        Dictionary<string, string> index = SystemFonts.BuildIndex([another, bold, unnamed, plain]);

        Assert.Equal(plain, SystemFonts.Find(index, "SimSun", bold: true, italic: false));
        Assert.Equal(another, SystemFonts.Find(index, "SimSun-ExtB", bold: false, italic: false));
        Assert.Equal(another, SystemFonts.Find(index, "simsunb", bold: false, italic: false));
        Assert.Equal(bold, SystemFonts.Find(index, "Old Face", bold: true, italic: false));
        Assert.Equal(unnamed, SystemFonts.Find(index, "Old Face", bold: false, italic: false));
    }

    [Fact]
    public void ADamagedFontOfACollectionDoesNotHideTheOthers()
    {
        byte[] three = Three();
        three.AsSpan(16, 4).Fill(0xFF);
        string file = Write("a.ttc", three);

        Dictionary<string, string> index = SystemFonts.BuildIndex([file]);

        Assert.Equal(file, index["宋体"]);
        Assert.Equal(file + ",2", index["mspgothic"]);
        Assert.DoesNotContain("nsimsun", index.Keys);
        Assert.Throws<InvalidDataException>(() => TrueTypeFont.Load(file + ",1"));
    }

    /// <summary>A font either is refused as damaged or draws what it still can.</summary>
    [Fact]
    public void ATableThatIsCutShortRaisesNothingUnexpected()
    {
        byte[] whole = Song();
        for (int table = 0; table < BinaryPrimitives.ReadUInt16BigEndian(whole.AsSpan(4)); table++)
        {
            foreach (byte length in (byte[])[0, 1, 4, 6, 8, 9, 13, 17])
            {
                byte[] cut = [.. whole];
                cut.AsSpan(12 + (table * 16) + 12, 4).Clear();
                cut[12 + (table * 16) + 15] = length;

                Assert.Null(Record.Exception(() => Draw(cut)));
            }
        }

        static void Draw(byte[] data)
        {
            try
            {
                using var document = PdfDocument.Create();
                using ContentCanvas canvas = ContentCanvas.ForPage(document.Pages.Add());
                canvas.DrawText("中A", 72, 700, document.Fonts.Embed(TrueTypeFont.Parse(data)), 12);
                canvas.Commit();
                _ = document.ToArray();
            }
            catch (InvalidDataException)
            {
                // Said to be damaged, which is as good an answer.
            }
        }
    }

    /// <summary>
    /// Groups that each claim every character there is took seconds to read. Reading stops where they add up
    /// to more characters than exist, so the one that only the second group has here is not found.
    /// </summary>
    [Fact]
    public void ACharacterMapThatRepeatsItselfIsReadOnce()
    {
        byte[] font = TestFont.Named("一丁", (Windows, 1, English, Family, "Many"));
        int groups = font.AsSpan().IndexOf((byte[])[0, 0, 0x4E, 0, 0, 0, 0x4E, 0]);
        Claim(font.AsSpan(groups), 0x10FFFE, glyph: 1);
        Claim(font.AsSpan(groups + 12), 0x10FFFF, glyph: 2);

        TrueTypeFont parsed = TrueTypeFont.Parse(font);

        Assert.Equal(1 + 'A', parsed.GetGlyph('A'));
        Assert.Equal(0, parsed.GetGlyph(0x10FFFF));

        static void Claim(Span<byte> group, uint last, uint glyph)
        {
            BinaryPrimitives.WriteUInt32BigEndian(group, 0);
            BinaryPrimitives.WriteUInt32BigEndian(group[4..], last);
            BinaryPrimitives.WriteUInt32BigEndian(group[8..], glyph);
        }
    }

    [Fact]
    public void ANumberPastTheEndOfACollectionIsRefused()
    {
        string file = Write("a.ttc", Three());

        Assert.Throws<ArgumentOutOfRangeException>(() => TrueTypeFont.Load(file + ",3"));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrueTypeFont.Parse(Song(), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrueTypeFont.Parse(Song(), -1));
    }

    [Fact]
    public void ACommaInTheNameOfAFileIsPartOfIt()
    {
        string single = Write("Song, 2.ttf", Song());
        string directory = Directory.CreateDirectory(Path.Combine(_directory, "old.ttc,1")).FullName;
        string inside = Path.Combine(directory, "song.ttf");
        File.WriteAllBytes(inside, Song());

        Assert.Equal("SimSun", TrueTypeFont.Load(single).FamilyName);
        Assert.Equal("SimSun", TrueTypeFont.Load(inside).FamilyName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FontsOfOneFileAreEmbeddedEachOnItsOwn(bool subset)
    {
        string file = Write("a.ttc", Three());
        using var document = PdfDocument.Create();
        PdfPage page = document.Pages.Add();
        PdfFont first = document.Fonts.Embed(file, subset);
        PdfFont third = document.Fonts.Embed(file + ",2", subset);

        Assert.NotSame(first, third);
        Assert.Same(third, document.Fonts.Embed(file + ",2", subset));
        using (ContentCanvas canvas = ContentCanvas.ForPage(page))
        {
            canvas.DrawText("中", 72, 700, first, 12);
            canvas.DrawText("ア", 72, 680, third, 12);
            canvas.Commit();
        }

        using PdfDocument saved = PdfDocument.Load(document.ToArray());

        Assert.Contains("中", saved.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("ア", saved.Pages[0].ExtractText(), StringComparison.Ordinal);
        TrueTypeFont[] programs = [.. Programs(saved.Pages[0]).Select(program => TrueTypeFont.Parse(program)).OrderBy(font => font.GlyphCount)];
        Assert.All(programs, program => Assert.False(program.IsInCollection));
        Assert.Equal([TrueTypeFont.Load(file).GlyphCount, TrueTypeFont.Load(file + ",2").GlyphCount], programs.Select(font => font.GlyphCount));
        Assert.All(programs, program => Assert.True(program.HasOutline((ushort)(program.GlyphCount - 1))));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static byte[] Song() => TestFont.Named(
        "中A",
        (Windows, 1, English, Family, "SimSun"),
        (Windows, 1, English, PostScript, "SimSun"),
        (Windows, 1, Chinese, Family, "宋体"));

    private static byte[] Three() => TestFont.Collection(
        Song(),
        TestFont.Named("中A", (Windows, 1, English, Family, "NSimSun"), (Windows, 1, Chinese, Family, "新宋体")),
        TestFont.Named("アAB", (Windows, 1, English, Family, "MS PGothic"), (Windows, 1, Japanese, Family, "ＭＳ Ｐゴシック")));

    private static IEnumerable<byte[]> Programs(PdfPage page)
    {
        PdfDictionary fonts = page.Resources.GetDictionary(PdfNames.Font)!;
        for (int i = 0; i < fonts.Keys.Length; i++)
        {
            PdfDictionary descendant = fonts.GetDictionary(fonts.Keys[i])!.GetArray(PdfNames.DescendantFonts)!.GetDictionary(0)!;
            yield return descendant.GetDictionary(PdfNames.FontDescriptor)!.GetStream(PdfNames.FontFile2)!.Decode().ToArray();
        }
    }

    private string Write(string name, byte[] content)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, content);
        return path;
    }
}
