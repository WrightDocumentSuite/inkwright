using System.Globalization;

namespace Inkwright.Forms;

/// <summary>Breaks the text of a multi-line field into lines, which a form field leaves to whoever draws it.</summary>
internal static class LineBreaker
{
    /// <summary>The letters of a text, each with the accents that belong to it.</summary>
    internal static IEnumerable<string> Letters(string text)
    {
        TextElementEnumerator letters = StringInfo.GetTextElementEnumerator(text);
        while (letters.MoveNext())
            yield return letters.GetTextElement();
    }

    /// <summary>
    /// Breaks one paragraph at its spaces, and a word that is wider than the line inside. The
    /// spaces at a break belong to neither line.
    /// </summary>
    /// <param name="paragraph">The text, without line breaks.</param>
    /// <param name="width">How wide a line may be.</param>
    /// <param name="measure">How wide one letter is.</param>
    internal static List<string> Break(string paragraph, double width, Func<string, double> measure)
    {
        List<string> lines = [];
        int start = 0;          // where the line begins
        int end = 0;            // where its last word that fits ends
        int next = 0;           // where the line after it would begin
        int at = 0;
        double used = 0;

        foreach (string letter in Letters(paragraph))
        {
            if (letter == " ")
            {
                if (at > start && paragraph[at - 1] != ' ')
                    end = at;

                next = at + 1;
                used += measure(letter);
                at++;
                continue;
            }

            double wide = measure(letter);
            if (used + wide > width && at > start)
            {
                // Without a space to break at, the word itself is broken before this letter.
                if (end <= start)
                    end = next = at;

                lines.Add(paragraph[start..end]);
                start = next;
                used = Letters(paragraph[start..at]).Sum(measure);
                end = start;
            }

            used += wide;
            at += letter.Length;
        }

        lines.Add(paragraph[start..].TrimEnd(' '));
        return lines;
    }
}
