using System.Buffers.Binary;
using System.Text;
using Inkwright.Fonts;

namespace Inkwright.Tests;

/// <summary>
/// Builds small TrueType fonts with exactly the characters a test names, so that tests about
/// choosing fonts give the same answer whatever is installed on the machine.
/// </summary>
internal sealed class TestFont : IDisposable
{
    private const int UnitsPerEm = 1000;

    private readonly string _directory =
        Directory.CreateTempSubdirectory("inkwright-test-font-").FullName;

    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    /// <summary>The families that were looked for, in order and with their style.</summary>
    internal List<string> Asked { get; } = [];

    /// <summary>Installs a font under a family name.</summary>
    /// <param name="family">The family it answers to.</param>
    /// <param name="characters">The characters it has; each gets a square glyph.</param>
    /// <param name="restricted">Whether its licence forbids embedding.</param>
    /// <param name="ascender">The height above the baseline in units of 1/1000 em.</param>
    /// <param name="hollow">Characters it has a code for and no outline, as a font of coloured pictures does.</param>
    /// <param name="flat">Characters it has that take no room, such as marks and joiners.</param>
    /// <param name="symbols">Whether it says that its codes are signs of its own, as Wingdings does.</param>
    internal TestFont Install(
        string family, string characters, bool restricted = false, int ascender = 900, string hollow = "", string flat = "",
        bool symbols = false)
    {
        string name = family.Replace(" ", string.Empty, StringComparison.Ordinal);
        byte[] names = Names((3, 1, 0x409, 1, name), (3, 1, 0x409, 6, name));
        byte[] font = Build(names, characters + hollow + flat, restricted, ascender, Codes(hollow), Codes(flat), symbols);
        return InstallFile(family, font);
    }

    /// <summary>Puts any bytes where a font file would be.</summary>
    /// <param name="family">The family the file answers to.</param>
    /// <param name="content">The content of the file.</param>
    internal TestFont InstallFile(string family, byte[] content)
    {
        string path = Path.Combine(_directory, family + ".ttf");
        File.WriteAllBytes(path, content);
        _files[family] = path;
        return this;
    }

    /// <summary>Where the file of an installed family is.</summary>
    /// <param name="family">The family it answers to.</param>
    internal string PathOf(string family) => _files[family];

    /// <summary>Where the file of a family is, or <see langword="null"/> when it is not installed.</summary>
    /// <param name="family">The family looked for.</param>
    internal string? Find(string family) => _files.GetValueOrDefault(family);

    /// <summary>The bytes of a font that is known by several names.</summary>
    /// <param name="characters">The characters it has.</param>
    /// <param name="names">
    /// Its names: the platform, the encoding and the language of each, 1 for a family or 6 for a
    /// PostScript name, and the text. They are written in the order given.
    /// </param>
    internal static byte[] Named(string characters, params (int Platform, int Encoding, int Language, int Kind, string Text)[] names) =>
        Build(Names(names), characters, restricted: false, 900, [], [], symbols: false);

    /// <summary>Puts several fonts in one file, as <c>.ttc</c> files do.</summary>
    /// <param name="fonts">The fonts, in order.</param>
    internal static byte[] Collection(params byte[][] fonts)
    {
        var file = new MemoryStream();
        int start = 12 + (fonts.Length * 4);
        file.Write("ttcf"u8);
        file.Write(LongBytes(0x00010000));
        file.Write(LongBytes((uint)fonts.Length));

        int offset = start;
        foreach (byte[] font in fonts)
        {
            file.Write(LongBytes((uint)offset));
            offset += font.Length;
        }

        foreach (byte[] font in fonts)
        {
            // The tables of a font in a collection are counted from the start of the file.
            byte[] moved = [.. font];
            for (int table = 0; table < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); table++)
            {
                Span<byte> place = moved.AsSpan(12 + (table * 16) + 8);
                BinaryPrimitives.WriteUInt32BigEndian(place, BinaryPrimitives.ReadUInt32BigEndian(place) + (uint)file.Length);
            }

            file.Write(moved);
        }

        return file.ToArray();
    }

    /// <summary>Makes a document see these fonts instead of the ones on the machine.</summary>
    /// <param name="document">The document.</param>
    internal FontFallback AttachTo(PdfDocument document) =>
        document.Fonts.Fallback = new FontFallback(document.Fonts, Locate);

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string? Locate(string family, bool bold, bool italic)
    {
        Asked.Add(family + (bold ? " bold" : string.Empty) + (italic ? " italic" : string.Empty));
        return Find(family);
    }

    private static int[] Codes(string characters) =>
        [.. characters.EnumerateRunes().Select(rune => rune.Value).Distinct().Order()];

    private static byte[] Build(
        byte[] names, string characters, bool restricted, int ascender, int[] hollow, int[] flat, bool symbols)
    {
        int[] codes = Codes(characters);
        int glyphs = codes.Length + 1;
        byte[] square = Square();

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["OS/2"] = Table(96, (4, 400), (6, 5), (8, restricted ? 2 : 0), (68, ascender), (70, -200), (74, ascender), (76, 200), (88, 700)),
            ["cmap"] = CharacterMap(codes, symbols),
            ["glyf"] = [.. Enumerable.Range(0, glyphs).SelectMany(glyph => Drawn(glyph) ? square : [])],
            ["head"] = Head(),
            ["hhea"] = Table(36, (0, 1), (4, ascender), (6, -200), (10, 600), (34, glyphs)),
            ["hmtx"] = [.. Enumerable.Range(0, glyphs).SelectMany(glyph => Table(4, (0, Wide(glyph) ? 600 : 0), (2, 50)))],
            ["loca"] = [.. Enumerable.Range(0, glyphs + 1).SelectMany(
                glyph => LongBytes((uint)(Enumerable.Range(0, glyph).Count(Drawn) * square.Length)))],
            ["maxp"] = Table(32, (0, 1), (4, glyphs), (6, 4), (8, 1), (14, 2)),
            ["name"] = names,
            ["post"] = Table(32, (0, 3)),
        };

        return Assemble(tables);

        bool Drawn(int glyph) => glyph == 0 || !hollow.Contains(codes[glyph - 1]);
        bool Wide(int glyph) => glyph == 0 || !flat.Contains(codes[glyph - 1]);
    }

    /// <summary>A square 500 units wide, standing on the baseline.</summary>
    private static byte[] Square() => Table(
        36, (0, 1), (2, 50), (4, 0), (6, 550), (8, 700), (10, 3), (12, 0), (14, 0x0101), (16, 0x0101),
        (18, 50), (20, 500), (22, 0), (24, -500), (26, 0), (28, 0), (30, 700), (32, 0));

    private static byte[] Head()
    {
        byte[] head = Table(54, (0, 1), (4, 1), (18, UnitsPerEm), (36, 50), (38, 0), (40, 550), (42, 700), (46, 8), (50, 1));
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5);
        return head;
    }

    private static byte[] CharacterMap(int[] codes, bool symbols)
    {
        byte[] map = new byte[12 + 16 + (codes.Length * 12)];
        Span<byte> span = map;
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], 3);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)(symbols ? 0 : 10));
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], 12);
        BinaryPrimitives.WriteUInt16BigEndian(span[12..], 12);
        BinaryPrimitives.WriteUInt32BigEndian(span[16..], (uint)(map.Length - 12));
        BinaryPrimitives.WriteUInt32BigEndian(span[24..], (uint)codes.Length);

        for (int i = 0; i < codes.Length; i++)
        {
            Span<byte> group = span[(28 + (i * 12))..];
            BinaryPrimitives.WriteUInt32BigEndian(group, (uint)codes[i]);
            BinaryPrimitives.WriteUInt32BigEndian(group[4..], (uint)codes[i]);
            BinaryPrimitives.WriteUInt32BigEndian(group[8..], (uint)(i + 1));
        }

        return map;
    }

    private static byte[] Names(params (int Platform, int Encoding, int Language, int Kind, string Text)[] names)
    {
        int start = 6 + (names.Length * 12);
        var table = new MemoryStream();
        var texts = new MemoryStream();
        table.Write(Table(6, (2, names.Length), (4, start)));

        foreach ((int platform, int encoding, int language, int kind, string text) in names)
        {
            byte[] value = (platform == 1 ? Encoding.Latin1 : Encoding.BigEndianUnicode).GetBytes(text);
            table.Write(Table(12, (0, platform), (2, encoding), (4, language), (6, kind), (8, value.Length), (10, (int)texts.Length)));
            texts.Write(value);
        }

        return [.. table.ToArray(), .. texts.ToArray()];
    }

    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        var font = new MemoryStream();
        int offset = 12 + (tables.Count * 16);

        font.Write(LongBytes(0x00010000));
        font.Write(Table(8, (0, tables.Count), (2, 128), (4, 3), (6, (tables.Count * 16) - 128)));

        foreach ((string tag, byte[] data) in tables)
        {
            font.Write(Encoding.ASCII.GetBytes(tag));
            font.Write(LongBytes(0));
            font.Write(LongBytes((uint)offset));
            font.Write(LongBytes((uint)data.Length));
            offset += (data.Length + 3) & ~3;
        }

        foreach (byte[] data in tables.Values)
        {
            font.Write(data);
            font.Write(new byte[((data.Length + 3) & ~3) - data.Length]);
        }

        return font.ToArray();
    }

    /// <summary>A table of the given length with 16-bit values at the given offsets.</summary>
    private static byte[] Table(int length, params (int Offset, int Value)[] fields)
    {
        byte[] table = new byte[length];
        foreach ((int offset, int value) in fields)
            BinaryPrimitives.WriteInt16BigEndian(table.AsSpan(offset), unchecked((short)value));

        return table;
    }

    private static byte[] LongBytes(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}
