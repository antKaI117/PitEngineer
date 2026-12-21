using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

// Permissions come only from selected local actions, never from a pace difference
// or the model's wording. The same check protects early audio and the full answer.
public static class SituationReportActionPolicy
{
    public static IReadOnlyList<string> AllowedActions(SituationReport report) => report.SelectedItems
        .Select(item => item.Facts.GetValueOrDefault("action")?.ToString())
        .Select(action => action switch
        {
            "box_this_lap" => "box_this_lap",
            "save_fuel_or_box" => "consider_pit",
            "prepare_to_box" => "prepare_to_box",
            _ => null
        })
        .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();

    public static bool IsConsistent(string answer, IReadOnlyDictionary<string, object?> fields)
    {
        // Fuel-derived timing never establishes pit-lane access or an official
        // service window. No current report supplies an authoritative closure.
        if (Matches(answer,
            @"\bpit\s*(?:lane|road|window)?\b[^.!?。！？]{0,35}\b(?:clos(?:e|es|ed|ing)|shut)\b|(?:進站|进站|入站|維修區|维修区)[^。！？.!?]{0,20}(?:關閉|关闭|封閉|封闭)")) return false;

        var allowed = fields.GetValueOrDefault("allowed_pit_actions") as IEnumerable<string> ?? [];
        var permissions = allowed.ToHashSet(StringComparer.Ordinal);
        var immediate = Matches(answer,
            @"\b(?:box|pit|come\s+in)\s+(?:now|immediately|this\s+lap)\b|\b(?:must|need\s+to)\s+(?:box|pit)\b|(?:^|[.!?]\s*)(?:box|pit)[.!?]|(?:現在|现在|立即|立刻|馬上|马上|今圈|這圈|这圈|本圈|必須|必须|需要)(?:就|要|應該|应该)?(?:進站|进站|入站)|(?:進站|进站|入站)(?:吧|！|!)");
        if (immediate && !permissions.Contains("box_this_lap")) return false;

        var prepare = Matches(answer,
            @"\b(?:prepare|ready|get\s+ready)\s+to\s+(?:box|pit)\b|準備(?:進站|入站)|准备(?:进站|入站)");
        if (prepare && permissions.Count == 0) return false;

        // None of the current report actions authorizes selecting a tyre compound
        // or deciding to stay out. Even an authorized fuel stop cannot add that advice.
        if (Matches(answer,
            @"\b(?:box|pit|stop)\s+for\s+(?:wet|dry|slick|rain|tyre|tire)|(?:^|[.!?;,]\s*)(?:(?:we|you)\s+(?:(?:should|must|need\s+to|can)\s+)?)?(?:switch|change|go|fit)\s+(?:(?:to|onto|for)\s+)?(?:wet|dry|slick|rain)|\b(?:stay\s+out|stay\s+on|remain\s+on)\b|(?:^|[，。！？；]\s*)(?:我們|我们|你)?(?:建議|建议|應該|应该|需要)?(?:(?:進站|进站|入站)(?:換|换)|(?:換上|换上|換|换|改用|繼續用|继续用)(?:雨胎|濕胎|湿胎|乾胎|干胎))|(?:繼續留|继续留|留在)(?:場上|场上|賽道|赛道)")) return false;

        var recommendation = Matches(answer,
            @"\b(?:should|recommend|consider)\b[^.!?。！？]{0,24}\b(?:box|pit|pitting)\b|(?:建議|建议|考慮|考虑|應該|应该)(?:你|我們|我们)?(?:進站|进站|入站)");
        return !recommendation || permissions.Contains("box_this_lap") || permissions.Contains("consider_pit");
    }

    private static bool Matches(string text, string pattern) => Regex.IsMatch(text, pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
