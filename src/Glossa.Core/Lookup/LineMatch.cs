using System.Text.RegularExpressions;

namespace Glossa.Core.Lookup;

/// <summary>
/// Where the word's translation stands in the translated line, for the card to underline it. The line and the word are
/// translated by two requests at once, so neither knows the other's wording: the place is found by comparing Russian word
/// stems. Asking the translator to carry a mark over instead can cost quality (EasyProject, arXiv 2211.15613), so it is
/// not asked. On 124 saved answers of two local models the word was found in about half; the rest word it differently
/// (передумать - "пересмотрела свое решение") and get no underline, which is better than a wrong one.
/// </summary>
public static partial class LineMatch
{
    [GeneratedRegex(@"[A-Za-zА-Яа-яЁё]+(?:-[A-Za-zА-Яа-яЁё]+)*")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex Bracketed();

    /// <summary>Words of a translation that say nothing about where it is.</summary>
    private static readonly HashSet<string> Weak =
        ["быть", "как", "что", "это", "для", "при", "над", "под", "кого", "кому", "чего", "чему", "либо", "нибудь", "себя", "свой", "мой", "твой"];

    /// <returns>Start and length in <paramref name="line"/>, or null when no place is certain.</returns>
    public static (int Start, int Length)? Find(string? translation, string? line)
    {
        if (string.IsNullOrWhiteSpace(translation) || string.IsNullOrWhiteSpace(line)) return null;
        var words = WordPattern().Matches(line).Select(m => (m.Index, m.Length, Text: Fold(m.Value))).ToList();
        var variants = Bracketed().Replace(translation, " ").Split([';', ',', '/', '|'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var variant in variants)
        {
            var all = WordPattern().Matches(variant).Select(m => Fold(m.Value)).ToList();
            var mine = all.Where(w => w.Length >= 3 && !Weak.Contains(w)).ToList();
            if (mine.Count == 0)
            {
                // "я" is found when it is the whole translation and stands in the line once; "да" beside other variants proves nothing.
                if (all.Count != 1 || variants.Length != 1) continue;
                var same = words.Where(w => w.Text == all[0]).ToList();
                if (same.Count == 1) return (same[0].Index, same[0].Length);
                continue;
            }
            for (var from = 0; from < words.Count; from++)
                if (RunFrom(from, mine, words) is { } last)
                    return (words[from].Index, words[last].Index + words[last].Length - words[from].Index);
        }
        return null;
    }

    /// <summary>All the words in order from here, at most one other between two of them ("пошёл [ты] на хуй"); the last one's place.</summary>
    private static int? RunFrom(int from, List<string> mine, List<(int Index, int Length, string Text)> line)
    {
        if (!SameStem(mine[0], line[from].Text)) return null;
        var last = from;
        foreach (var word in mine.Skip(1))
        {
            var next = Enumerable.Range(last + 1, 2).FirstOrDefault(i => i < line.Count && SameStem(word, line[i].Text), -1);
            if (next < 0) return null;
            last = next;
        }
        return last;
    }

    private static string Fold(string word) => word.ToLowerInvariant().Replace('ё', 'е');

    /// <summary>
    /// The same word in another form: a common beginning and short endings, the shorter the beginning the shorter the
    /// endings. A vowel that comes and goes is allowed for (козёл - козлом).
    /// </summary>
    internal static bool SameStem(string a, string b)
    {
        if (a == b) return true;
        // Of a reflexive pair both lose the ending that hides the stem's end (сливаться - сливаются).
        if (a.Length > 5 && b.Length > 5 && Reflexive(a) && Reflexive(b)) (a, b) = (a[..^2], b[..^2]);
        return Close(a, b) || (Fleeting(a) is { } x && Close(x, b)) || (Fleeting(b) is { } y && Close(a, y));

        static bool Close(string a, string b)
        {
            var n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
            var (ra, rb) = (a.Length - n, b.Length - n);
            return n switch
            {
                >= 7 => ra <= 4 && rb <= 4,
                5 or 6 => ra <= 3 && rb <= 3,
                4 => ra + rb <= 4 && Math.Max(ra, rb) <= 3 && Math.Min(a.Length, b.Length) <= 6,
                3 => ra > 0 && rb > 0 && ra + rb <= 3 && Math.Max(a.Length, b.Length) <= 6,
                _ => false,
            };
        }

        static bool Reflexive(string w) => w.EndsWith("ся", StringComparison.Ordinal) || w.EndsWith("сь", StringComparison.Ordinal);

        static string? Fleeting(string w) => w.Length >= 4 && w[^2] is 'е' or 'о' && w[^1] is not ('й' or 'ь') && !IsVowel(w[^1]) && !IsVowel(w[^3])
            ? w[..^2] + w[^1] : null;

        static bool IsVowel(char c) => "аеиоуыэюя".Contains(c);
    }
}
