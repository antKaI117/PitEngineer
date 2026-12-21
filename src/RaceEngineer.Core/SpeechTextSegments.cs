using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>Text boundaries shared by provider prefixes and local segmented speech.</summary>
public static class SpeechTextSegments
{
    private static bool IsHan(char value) => value is >= '\u3400' and <= '\u9fff';

    private static bool IsSentenceEnd(string text, int index, bool final)
    {
        var value = text[index];
        // Chinese punctuation does not require a following space.
        if (value is '。' or '！' or '？') return true;
        if (value is not ('.' or '!' or '?')) return false;
        if (value == '.')
        {
            if (index > 0 && char.IsDigit(text[index - 1]) &&
                (index + 1 == text.Length && !final ||
                 index + 1 < text.Length && char.IsDigit(text[index + 1]))) return false;
            // Avoid treating titles, initials and dotted abbreviations as sentences.
            var tokenStart = index;
            while (tokenStart > 0 && (char.IsAsciiLetter(text[tokenStart - 1]) || text[tokenStart - 1] == '.')) tokenStart--;
            var token = text[tokenStart..(index + 1)];
            if (Regex.IsMatch(token, @"^(?:[A-Za-z]\.)+$|^(?:Mr|Mrs|Ms|Dr|Prof|etc)\.$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
        }
        return index + 1 == text.Length || char.IsWhiteSpace(text[index + 1]);
    }

    public static string? FirstCompleteSentence(string text, bool final)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (!IsSentenceEnd(text, index, final)) continue;
            var sentence = text[..(index + 1)].Trim();
            var minimum = sentence.Any(IsHan) ? 6 : 8;
            if (sentence.Length >= minimum) return sentence;
        }
        return null;
    }

    /// <summary>At most two chunks: play the first while synthesizing the rest.</summary>
    public static IReadOnlyList<string> SplitForPlayback(string text)
    {
        var chinese = text.Count(IsHan) >= 6;
        if (text.Length < (chinese ? 18 : 40)) return [text];
        var minimum = chinese ? 6 : 16;
        var candidates = Enumerable.Range(0, text.Length)
            .Where(index => index + 1 >= minimum && text.Length - index - 1 >= minimum)
            .ToArray();
        int? splitIndex = null;
        if (chinese)
        {
            // Prefer a complete thought, not a comma in a short Chinese answer.
            splitIndex = candidates.Where(index => IsSentenceEnd(text, index, final: true) || text[index] == '；')
                .Select(index => (int?)index).FirstOrDefault();
            if (splitIndex is null && text.Length >= 32)
                splitIndex = candidates.Where(index => index >= 9 && text.Length - index - 1 >= 8 && text[index] is '，' or ',' or ';')
                    .OrderBy(index => Math.Abs(index - text.Length / 2))
                    .Select(index => (int?)index).FirstOrDefault();
        }
        else
        {
            splitIndex = candidates.Where(index => text[index] is ',' or ';' || IsSentenceEnd(text, index, final: true))
                .OrderBy(index => Math.Abs(index - text.Length / 2))
                .Select(index => (int?)index).FirstOrDefault();
        }
        if (splitIndex is not { } boundary) return [text];
        return [text[..(boundary + 1)].Trim(), text[(boundary + 1)..].Trim()];
    }
}
