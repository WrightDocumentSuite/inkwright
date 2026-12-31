using System.Globalization;
using System.Runtime.InteropServices;

namespace Inkwright.Fonts;

/// <summary>
/// Finds font files installed on the machine. The lookup indexes the family and PostScript names
/// stored inside each font in addition to its file name, then answers <see langword="null"/> when
/// no exact family or known legacy alias is available.
/// </summary>
/// <remarks>
/// A font answers to its name in every language it has one in: SimSun is also found as 宋体. A
/// collection such as <c>msgothic.ttc</c> holds several fonts, and all of them are indexed. The path of
/// one that is not the first ends with its number, <c>msgothic.ttc,2</c>;
/// <see cref="TrueTypeFont.Load"/> and <see cref="PdfFontCollection.Embed(string, bool)"/> read it.
/// </remarks>
public static class SystemFonts
{
    /// <summary>Stands before the names of files in the index. No name of a font has it.</summary>
    private const string FileMark = "/";

    private static readonly Dictionary<string, string> FamilyAliases = new(StringComparer.Ordinal)
    {
        ["timesroman"] = "timesnewroman",
        ["timesnewromancyr"] = "timesnewroman",
        ["timesnewromance"] = "timesnewroman",
        ["timesnewromantur"] = "timesnewroman",
        ["arialcyr"] = "arial",
        ["arialce"] = "arial",
        ["arialtur"] = "arial",
        ["courier"] = "couriernew",
    };

    private static readonly Lazy<Dictionary<string, string>> Index =
        new(BuildIndex, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// The font files found on this machine, keyed by normalised family, PostScript, style and file
    /// names. A single file therefore normally appears under several keys.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Available => Index.Value;

    /// <summary>Locates a font file for a family and style.</summary>
    /// <param name="family">The family name, such as <c>Segoe UI</c>.</param>
    /// <param name="bold">Whether to prefer a bold face.</param>
    /// <param name="italic">Whether to prefer an italic face.</param>
    /// <returns>
    /// The path of the best match, with the number of the font after a comma when it is not the first
    /// in its file, or <see langword="null"/> when nothing matches.
    /// </returns>
    public static string? Find(string family, bool bold = false, bool italic = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);

        return Find(Index.Value, family, bold, italic);
    }

    /// <summary>Looks a family up in an index; separated for deterministic tests.</summary>
    internal static string? Find(Dictionary<string, string> index, string family, bool bold, bool italic)
    {
        foreach (string key in FamilyKeys(family))
        {
            // What a font says about itself goes before the name of its file: simsunb.ttf is not the
            // bold SimSun but another font, without the common characters.
            foreach (string candidate in Candidates(key, bold, italic).Concat(FileCandidates(key, bold, italic)))
            {
                if (index.TryGetValue(candidate, out string? path))
                    return path;
            }

            // Fall back to any face of the family, since a regular weight beats no font at all.
            foreach (string start in (ReadOnlySpan<string>)[key, FileMark + key])
            {
                foreach ((string name, string path) in index)
                {
                    if (name.StartsWith(start, StringComparison.Ordinal))
                        return path;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Lookup keys for a document-facing family. The name as written wins; a subset prefix,
    /// comma-style suffix and legacy Office/PDF alias are progressively weaker alternatives.
    /// </summary>
    internal static IEnumerable<string> FamilyKeys(string family)
    {
        string value = StripSubsetPrefix(family.Trim());
        string exact = Normalize(value);
        if (exact.Length == 0)
            yield break;

        yield return exact;

        int comma = value.IndexOf(',', StringComparison.Ordinal);
        string familyOnly = comma > 0 ? Normalize(value[..comma]) : exact;
        if (familyOnly != exact)
            yield return familyOnly;

        if (FamilyAliases.TryGetValue(familyOnly, out string? alias) && alias != familyOnly)
            yield return alias;
    }

    /// <summary>The names a style goes by in the index, the closest first.</summary>
    private static IEnumerable<string> Candidates(string family, bool bold, bool italic)
    {
        if (bold && italic)
            yield return family + "bolditalic";
        if (bold)
            yield return family + "bold";
        if (italic)
            yield return family + "italic";

        yield return family;
        yield return family + "regular";
    }

    /// <summary>
    /// The names files of a style have. Windows cuts them short, as in <c>arialbd.ttf</c>, and only
    /// files are looked for that way: a family may end in these letters too.
    /// </summary>
    private static IEnumerable<string> FileCandidates(string family, bool bold, bool italic)
    {
        string file = FileMark + family;
        if (bold && italic)
        {
            yield return file + "bolditalic";
            yield return file + "boldital";
            yield return file + "bi";
            yield return file + "z";
        }

        if (bold)
        {
            yield return file + "bold";
            yield return file + "bd";
            yield return file + "b";
        }

        if (italic)
        {
            yield return file + "italic";
            yield return file + "ital";
            yield return file + "i";
        }

        yield return file;
        yield return file + "regular";
    }

    private static Dictionary<string, string> BuildIndex()
    {
        return BuildIndex(FontFiles());
    }

    /// <summary>Builds an index over an explicit set of files; separated for deterministic tests.</summary>
    internal static Dictionary<string, string> BuildIndex(IEnumerable<string> files)
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (string file in files)
            IndexFont(index, file);

        return index;
    }

    private static IEnumerable<string> FontFiles()
    {
        foreach (string directory in Directories())
        {
            if (!Directory.Exists(directory))
                continue;

            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            // The first file with a name keeps it, and the system lists files in no particular order.
            foreach (string file in files.Order(StringComparer.Ordinal))
            {
                string extension = Path.GetExtension(file);
                if (extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".otf", StringComparison.OrdinalIgnoreCase) ||
                    TrueTypeFont.IsCollection(extension))
                {
                    yield return file;
                }
            }
        }
    }

    private static void IndexFont(Dictionary<string, string> index, string file)
    {
        string fileName = Normalize(Path.GetFileNameWithoutExtension(file));

        try
        {
            byte[] data = File.ReadAllBytes(file);
            for (int face = 0; face < Math.Max(1, TrueTypeFont.CountFaces(data)); face++)
                IndexFace(index, face == 0 ? file : string.Create(CultureInfo.InvariantCulture, $"{file},{face}"), data, face);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Its file name remains useful for callers that deliberately know it.
        }

        if (fileName.Length > 0)
            index.TryAdd(FileMark + fileName, file);
    }

    private static void IndexFace(Dictionary<string, string> index, string path, byte[] data, int face)
    {
        try
        {
            TrueTypeFont font = TrueTypeFont.Parse(data, face);
            string postScript = Normalize(font.PostScriptName);
            bool bold = font.Weight >= 600 || HasStyleWord(postScript, "bold", "black", "heavy", "semibold");
            bool italic = Math.Abs(font.ItalicAngle) > 0.01 || HasStyleWord(postScript, "italic", "oblique");

            foreach (string family in font.FamilyNames.Select(Normalize))
            {
                if (family.Length == 0 || family == "untitled")
                    continue;

                index.TryAdd(Candidates(family, bold, italic).First(), path);
                if (!bold && !italic)
                    index.TryAdd(family + "regular", path);
            }

            if (postScript.Length > 0 && postScript != "untitled")
                index.TryAdd(postScript, path);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or
                                           OverflowException or IndexOutOfRangeException)
        {
            // A broken or unsupported face must not hide the rest of the machine's fonts.
        }
    }

    private static IEnumerable<string> Directories()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Fonts");
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Fonts");
        }
        else
        {
            yield return "/usr/share/fonts";
            yield return "/usr/local/share/fonts";
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fonts");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/fonts");
        }
    }

    /// <summary>
    /// The letters and digits of a name, of any script, in lower case. The wide forms of the Latin
    /// letters in Japanese names, as in ＭＳ Ｐゴシック, count as plain ones.
    /// </summary>
    private static string Normalize(string name)
    {
        Span<char> buffer = name.Length <= 128 ? stackalloc char[name.Length] : new char[name.Length];
        int length = 0;

        foreach (char c in name)
        {
            char plain = c is >= '\uFF01' and <= '\uFF5E' ? (char)(c - 0xFEE0) : c;
            if (char.IsLetterOrDigit(plain) || char.IsSurrogate(plain))
                buffer[length++] = char.ToLowerInvariant(plain);
        }

        return new string(buffer[..length]);
    }

    private static string StripSubsetPrefix(string name)
    {
        if (name.Length <= 7 || name[6] != '+')
            return name;

        for (int i = 0; i < 6; i++)
        {
            if (name[i] is < 'A' or > 'Z')
                return name;
        }

        return name[7..];
    }

    private static bool HasStyleWord(string value, params string[] words) =>
        words.Any(word => value.Contains(word, StringComparison.Ordinal));
}
