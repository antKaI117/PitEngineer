using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

// Explicit self/team incident queries only. A bare letter X or a corner's name is not an intent.
public static class IncidentQuery
{
    public static bool IsQuestion(string text) =>
        !Regex.IsMatch(text, @"前车|前車|后车|後車|对手|對手|car ahead|car behind|opponent", RegexOptions.IgnoreCase) &&
        Regex.IsMatch(text,
            @"(?:多少|几|幾|剩|还|還|累计|累計|吃|上限|积分|積分).{0,12}(?:叉|(?<![a-z])[xｘ](?![a-z]))|(?:叉|(?<![a-z])[xｘ](?![a-z])).{0,12}(?:多少|几|幾|剩|上限|罚|罰)|事故[积積]分|incident\s+(?:points?|count|limit)|how many\s+(?:more\s+)?incidents?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ToolResult Build(RaceSnapshot snapshot, string question)
    {
        var fresh = snapshot.IsConnected && snapshot.DataAge <= TimeSpan.FromMilliseconds(500);
        // Team points are authoritative for the car's DQ limit; never substitute missing data with zero.
        int? count = fresh && snapshot.TeamIncidentCount is >= 0 ? snapshot.TeamIncidentCount
            : fresh && (snapshot.PlayerTeamId is null or <= 0) && snapshot.PlayerIncidentCount is >= 0 ? snapshot.PlayerIncidentCount : null;
        int? limit = fresh && snapshot.IncidentLimit is > 0 ? snapshot.IncidentLimit : null;
        var scope = Regex.IsMatch(question, @"罚|罰|penalt", RegexOptions.IgnoreCase) ? "penalty"
            : Regex.IsMatch(question, @"剩|还|還|还能|還能|more|left|remain|until|before", RegexOptions.IgnoreCase)
            ? "remaining" : Regex.IsMatch(question, @"上限|多少.*(?:罚|罰)|limit", RegexOptions.IgnoreCase) ? "limit" : "current";
        return new("get_incident_status", new Dictionary<string, object?>
        {
            ["scope"] = scope,
            ["incident_points"] = count,
            ["dq_incident_limit"] = limit,
            ["points_to_dq_limit"] = count is int used && limit is int cap ? Math.Max(0, cap - used) : null,
            ["telemetry_stale"] = !fresh
        }, [], snapshot.Timestamp, fresh ? .95 : 0,
            ["Only the known disqualification limit is provided, not an earlier penalty threshold. Reaching the limit is not a safe allowance."]);
    }

    public static string Format(AiToolResult result, string language)
    {
        var en = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        int? N(string key) => result.Fields.GetValueOrDefault(key) is { } value ? Convert.ToInt32(value) : null;
        var count = N("incident_points");
        var limit = N("dq_incident_limit");
        var remaining = N("points_to_dq_limit");
        var scope = result.Fields.GetValueOrDefault("scope")?.ToString();
        if (scope == "penalty")
            return en ? "The incident penalty threshold is not available yet; I can't confirm how many points remain before a penalty."
                : "目前没有接入事故积分处罚阈值，无法确认距离处罚还差多少点。";
        if (scope == "remaining")
            return remaining is > 0 ? en ? $"Another {remaining} incident points would reach the disqualification limit."
                : $"再增加 {remaining} 点事故积分将达到取消资格上限。"
                : remaining == 0 ? en ? "The incident limit has been reached. Check race control."
                : "事故积分已达到上限，请查看赛事控制提示。"
                : en ? "I can't confirm how close we are to the incident limit."
                : "目前无法确认距离事故积分上限还差多少点。";
        if (scope == "limit")
            return limit is int cap ? en ? $"The disqualification limit is {cap} incident points; an earlier penalty threshold is not available."
                : $"取消资格上限为 {cap} 点事故积分；目前没有更早的处罚阈值资料。"
                : en ? "The incident limit is unavailable." : "目前没有事故积分上限资料。";
        return count is int used ? en ? $"We have {used} incident points." : $"目前累计 {used} 点事故积分。"
            : en ? "The current incident count is unavailable." : "目前没有可靠的事故积分资料。";
    }
}
