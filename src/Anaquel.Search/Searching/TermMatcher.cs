using System.Globalization;
using System.Text;

namespace Anaquel.Search.Searching;

/// <summary>
/// Finds the query terms inside a document's text. Index terms are lower-cased and accent-folded, so matching ignores
/// case and diacritics: "canción" in the document is found by the term "cancion".
/// </summary>
public static class TermMatcher
{
    /// <summary>
    /// Every match in document order, overlaps merged. Offsets are UTF-16 indexes into <paramref name="text"/>.
    /// The text is folded once into a parallel string with a map back to the original positions (a folded match can
    /// cover a different number of characters than the original, e.g. "e" + combining accent).
    /// </summary>
    public static List<(int Offset, int Length)> FindAll(string text, IEnumerable<string> terms, int maxPerTerm = 20_000)
    {
        var all = new List<(int Offset, int Length)>();
        string folded = null;
        int[] map = null;

        foreach (var rawTerm in terms)
        {
            var term = Fold(rawTerm, out _);
            if (term.Length == 0)
            {
                continue;
            }

            if (folded == null)
            {
                folded = Fold(text, out map);
            }

            var position = 0;
            var found = 0;
            while (position < folded.Length && found < maxPerTerm)
            {
                var index = folded.IndexOf(term, position, StringComparison.Ordinal);
                if (index < 0)
                {
                    break;
                }

                var start = map[index];
                var end = map[index + term.Length - 1] + 1;
                // A decomposed letter's combining marks belong to the match even though they fold away
                while (end < text.Length && CharUnicodeInfo.GetUnicodeCategory(text[end]) == UnicodeCategory.NonSpacingMark) end++;
                all.Add((start, end - start));
                position = index + term.Length;
                found++;
            }
        }

        all.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        var merged = new List<(int Offset, int Length)>(all.Count);
        var lastEnd = -1;
        foreach (var match in all)
        {
            if (match.Offset >= lastEnd)
            {
                merged.Add(match);
                lastEnd = match.Offset + match.Length;
            }
        }

        return merged;
    }

    /// <summary>Lower-cased, accent-free form used to compare what the user types with what is shown.</summary>
    public static string Normalize(string text) => Fold(text ?? "", out _);

    /// <summary>Lower-case and strip accents. <paramref name="map"/>[i] is the original index of folded char i.</summary>
    static string Fold(string text, out int[] map)
    {
        var builder = new StringBuilder(text.Length);
        var indexes = new List<int>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c < 0x80)
            {
                builder.Append(char.ToLowerInvariant(c));
                indexes.Add(i);
                continue;
            }

            foreach (var d in c.ToString().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(d) == UnicodeCategory.NonSpacingMark) continue;
                builder.Append(char.ToLowerInvariant(d));
                indexes.Add(i);
            }
        }

        map = indexes.ToArray();
        return builder.ToString();
    }
}
