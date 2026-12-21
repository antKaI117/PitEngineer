using System.Globalization;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>Private deterministic spoken formatting, never authorizes or computes race facts.</summary>
public static class SpeechTextPreparation
{
    private static readonly string[] Digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
    private const string ChineseDigits = "零一二三四五六七八九";

    public static string Prepare(string text, string language, bool meloChinese)
    {
        var english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        if (!english && !meloChinese) return text;
        string Integer(string value)
        {
            if (!english)
            {
                var number = int.Parse(value, CultureInfo.InvariantCulture);
                if (number < 10) return ChineseDigits[number].ToString();
                if (number < 100) return (number / 10 == 1 ? "" : ChineseDigits[number / 10].ToString()) + "十" + (number % 10 == 0 ? "" : ChineseDigits[number % 10].ToString());
                return string.Concat(value.Select(character => ChineseDigits[character - '0']));
            }
            return EnglishInteger(long.Parse(value, CultureInfo.InvariantCulture));
        }
        string Fraction(string value) => english ? string.Join(" ", value.Select(character => Digits[character - '0'])) : string.Concat(value.Select(character => ChineseDigits[character - '0']));
        text = Regex.Replace(text, english ? @"(?<![\w.])(\d+):([0-5]\d)(?:\.(\d+))?(?![\d.])" : @"(?<![\d:])(\d+):([0-5]\d)(?:\.(\d+))?(?![\d.])", match =>
            english ? Integer(match.Groups[1].Value) + (match.Groups[1].Value == "1" ? " minute " : " minutes ") + Integer(match.Groups[2].Value) +
                (match.Groups[3].Success ? " point " + Fraction(match.Groups[3].Value) : "") :
                Integer(match.Groups[1].Value) + "分" + Integer(match.Groups[2].Value) + (match.Groups[3].Success ? "点" + Fraction(match.Groups[3].Value) : "") + "秒");
        if (!english)
        {
            text = Regex.Replace(text, @"(?<![A-Za-z0-9_])P(\d+)(?![A-Za-z0-9_])", match => "第" + Integer(match.Groups[1].Value) + "名", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"(?<![A-Za-z0-9_])GT(\d+)(?![A-Za-z0-9_])", match => "G T " + Integer(match.Groups[1].Value), RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"(?<![A-Za-z0-9_])ABS(?![A-Za-z0-9_])", "A B S", RegexOptions.IgnoreCase);
        }
        return Regex.Replace(text, english ? @"(?<![\w.])(-?)(\d+)\.(\d+)(?![\w.]|\.\d)" : @"(?<![\d.])(-?)(\d+)\.(\d+)(?![\d.])", match =>
            (english && match.Groups[1].Value == "-" ? "minus " : match.Groups[1].Value) + Integer(match.Groups[2].Value) + (english ? " point " : "点") + Fraction(match.Groups[3].Value));
    }

    private static string EnglishInteger(long value)
    {
        string[] small = [.. Digits, "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        string[] tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
        if (value < 20) return small[value];
        if (value < 100) return tens[value / 10] + (value % 10 == 0 ? "" : " " + small[value % 10]);
        if (value < 1000) return small[value / 100] + " hundred" + (value % 100 == 0 ? "" : " " + EnglishInteger(value % 100));
        if (value < 1_000_000) return EnglishInteger(value / 1000) + " thousand" + (value % 1000 == 0 ? "" : " " + EnglishInteger(value % 1000));
        return string.Join(" ", value.ToString(CultureInfo.InvariantCulture).Select(character => Digits[character - '0']));
    }
}
