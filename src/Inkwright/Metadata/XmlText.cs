using System.Security;
using System.Text;
using System.Xml;

namespace Inkwright.Metadata;

/// <summary>Prepares strings of a document for the XML written into it.</summary>
internal static class XmlText
{
    /// <summary>Escapes text for an element or an attribute, after <see cref="Clean"/>.</summary>
    /// <param name="text">The text.</param>
    internal static string Escape(string text) => SecurityElement.Escape(Clean(text)) ?? string.Empty;

    /// <summary>
    /// The text without the characters no XML document may hold, escaped or not. One of them makes
    /// the whole packet unreadable, and they do come: the line break inside a title of Word is
    /// U+000B. A control character becomes a space, anything else U+FFFD.
    /// </summary>
    /// <param name="text">The text.</param>
    internal static string Clean(string text)
    {
        if (text.All(XmlConvert.IsXmlChar))
            return text;

        var clean = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.IsBmp && !XmlConvert.IsXmlChar((char)rune.Value))
                clean.Append(Rune.IsControl(rune) ? ' ' : '\uFFFD');
            else
                clean.Append(rune.ToString());
        }

        return clean.ToString();
    }
}
