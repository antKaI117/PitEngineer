using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public static class PttCorrectionResolver
{
    public static bool IsCorrection(string question) => Regex.IsMatch(question.Trim(),
        @"^(?:我說的是|我说的是|我的意思是|i meant\b|i mean\b)", RegexOptions.IgnoreCase);

    public static string? Resolve(string question, string previousQuestion)
    {
        var match = Regex.Match(RacingTranscriptNormalizer.Normalize(question).Trim(),
            @"^(?:我說的是|我说的是|我的意思是|i meant|i mean)\s*(?<target>P\s*\d{1,3}|前車|前车|後車|后车|頭車|头车|the car ahead|the car behind|class leader)[。.!！?？\s]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var target = match.Groups["target"].Value;
        // Retain the actual question dimensions; only the subject is corrected.
        const string subjects = @"(?<![a-z0-9])p\s*\d{1,3}(?!\d)|前車|前车|後車|后车|頭車|头车|(?:the )?car ahead|(?:the )?car behind|class leader";
        var references = Regex.Matches(previousQuestion, subjects, RegexOptions.IgnoreCase);
        if (references.Count == 1)
            return previousQuestion[..references[0].Index] + target + previousQuestion[(references[0].Index + references[0].Length)..];
        if (references.Count > 1) return null;
        if (Regex.IsMatch(previousQuestion, @"上一圈|圈速|last\s*lap|lap\s*time", RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(previousQuestion, @"比較|比较|快|慢|差|than|compare|faster|slower", RegexOptions.IgnoreCase))
            return target + " 上一圈圈速";
        return null;
    }
}
