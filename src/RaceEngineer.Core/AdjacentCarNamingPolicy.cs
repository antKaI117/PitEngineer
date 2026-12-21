using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public static class AdjacentCarNamingPolicy
{
    public static bool Allows(string question, string answer, IEnumerable<AiToolResult> selectedTools)
    {
        var adjacent = selectedTools.Where(tool => tool.ToolName is "get_car_ahead" or "get_car_behind" or
            "get_relative_pace_ahead" or "get_relative_pace_behind" or "compare_corners_ahead" or "compare_corners_behind").ToArray();
        if (adjacent.Length == 0 || IdentityRequested(question)) return true;
        if (adjacent.SelectMany(AiRequestFactory.CreateAllowedDriverNames)
            .Any(name => answer.Contains(name, StringComparison.OrdinalIgnoreCase))) return false;
        return !Regex.IsMatch(answer,
            @"\bcar\s+(?:number\s+)?(?:\d+|zero\b|one\b|two\b|three\b|four\b|five\b|six\b|seven\b|eight\b|nine\b|ten\b|eleven\b|twelve\b|twenty\b|thirty\b)|#\s*\d+|[\d零〇一二兩两三四五六七八九十百]+\s*[號号]車|[車车]號\s*\d+|车号\s*\d+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IdentityRequested(string question) => Regex.IsMatch(question,
        @"名字|姓名|車手名|车手名|叫什[麼么]|是誰|是谁|誰是|谁是|哪位|[車车][號号]|[號号]碼|\b(?:name|named|called|car\s+number|which\s+driver)\b|\bwho(?:'s|\s+is)\s+(?:driving|(?:the\s+)?driver|(?:the\s+)?car|ahead|behind)\b|#\s*\d+|\bp\s*\d+\b|第\s*[\d一二兩两三四五六七八九十百]+\s*名",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
