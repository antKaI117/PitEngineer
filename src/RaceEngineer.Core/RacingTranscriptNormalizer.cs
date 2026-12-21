using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public static partial class RacingTranscriptNormalizer
{
    private static readonly (string Mistaken, string RacingTerm)[] Replacements =
    [
        ("近战时机", "雨势情况"),
        ("近戰時機", "雨勢情況"),
        ("女士", "雨势"),
        ("浴室", "雨势"),
        ("流量检测", "油量检测"),
        ("流量檢測", "油量檢測"),
        ("trap temperature", "track temperature"),
        ("steam 跑了多少圈", "stint 跑了多少圈"),
        ("哪个玩", "哪个弯"),
        ("哪個玩", "哪個彎"),
        ("那个玩", "那个弯"),
        ("那個玩", "那個彎"),
        ("玩道", "弯道")
    ];

    public static string Normalize(string text)
    {
        var normalized = text.Trim();
        foreach (var (mistaken, racingTerm) in Replacements)
            normalized = normalized.Replace(mistaken, racingTerm, StringComparison.OrdinalIgnoreCase);
        normalized = ChinesePPosition().Replace(normalized, match =>
        {
            var position = ParseChinesePosition(match.Groups["number"].Value);
            return position is > 0 and <= 999 ? $"P{position}" : match.Value;
        });
        normalized = NumberedCornerHomophone().Replace(normalized, "${number}弯");
        return LapTimeHomophone().Replace(normalized, "${prefix}圈速是");
    }

    private static int? ParseChinesePosition(string value)
    {
        static int Digit(char value) => value switch
        {
            '零' or '〇' => 0,
            '一' => 1,
            '二' or '兩' or '两' => 2,
            '三' => 3,
            '四' => 4,
            '五' => 5,
            '六' => 6,
            '七' => 7,
            '八' => 8,
            '九' => 9,
            _ => -1
        };

        var total = 0;
        var hundred = value.IndexOf('百');
        if (hundred >= 0)
        {
            var multiplier = hundred == 0 ? 1 : Digit(value[hundred - 1]);
            if (multiplier < 1) return null;
            total = multiplier * 100;
            value = value[(hundred + 1)..];
        }
        var ten = value.IndexOf('十');
        if (ten >= 0)
        {
            var multiplier = ten == 0 ? 1 : Digit(value[ten - 1]);
            if (multiplier < 1) return null;
            total += multiplier * 10;
            value = value[(ten + 1)..];
        }
        if (value.Length > 0)
        {
            var digit = Digit(value[^1]);
            if (digit < 0) return null;
            total += digit;
        }
        return total > 0 ? total : null;
    }

    [GeneratedRegex(
        @"(?<![a-z0-9])p\s*(?<number>[零〇一二兩两三四五六七八九十百]{1,4})(?=\s*(?:名|位|圈|車|车|的|呢|和|與|与|跟|目前|現在|现在|上一|跑|做|是|$|[，。！？?]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChinesePPosition();

    [GeneratedRegex(
        @"(?<prefix>(?:P\s*\d+|第[一二三四五六七八九十\d]+名|組別(?:第一|領先)|组别(?:第一|领先)|頭車|头车|前車|前车|後車|后车|class\s+leader|car\s+ahead|car\s+behind)[^，。！？?]{0,8}?)(?:勸蘇軾|劝苏轼|券速是|券數是|券数是|勸速是|劝速是|圈蘇軾|圈苏轼)(?=\s*(?:多少|幾多|几多|多久|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LapTimeHomophone();

    [GeneratedRegex(
        @"(?<number>第?\s*(?:\d{1,3}|[零〇一二兩两三四五六七八九十百]{1,4})\s*(?:号|號))\s*[玩完灣](?=\s*(?:前車|前车|後車|后车|車|车|比|快|慢|的|嗎|吗|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedCornerHomophone();
}
