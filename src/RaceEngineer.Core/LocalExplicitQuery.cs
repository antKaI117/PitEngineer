using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

// Deliberately narrow fallback: ambiguous transcripts still need clarification.
public static class LocalExplicitQuery
{
    public static ToolResult? TryExecute(string question, RaceSnapshot snapshot, DateTimeOffset now)
    {
        var q = question.Trim().ToLowerInvariant();
        if (ClassFieldQueryService.TryGetPlayerGapClassPosition(question, out var requestedPosition))
            return ClassFieldQueryService.ExecutePlayerGap(requestedPosition, snapshot, now);
        if (VehicleSettingsReader.IsBrakeBiasQuestion(q) && VehicleSettingsReader.IsRearWingQuestion(q))
            return VehicleSettingsReader.AnalyzeBoth(snapshot);
        var leaderLap = Regex.IsMatch(q, @"^(現在|现在)?(頭車|头车|第一名?|第1名|p\s*(?:\d{1,3}|一)|class leader)(現在|现在|'s|的|\s)*(上一圈(?:圈速)?|last lap(?: time)?|圈速|lap time|圈數|圈数)(?:是多少|多少|是幾多|是几多)?[?？。.!！\s]*$");
        if (!leaderLap) return null;
        var positionMatch = Regex.Match(q, @"p\s*(\d{1,3})");
        var position = positionMatch.Success ? int.Parse(positionMatch.Groups[1].Value) : 1;
        var leader = ClassFieldQueryService.BuildCompactField(snapshot).FirstOrDefault(car => car.ClassPosition == position);
        return ClassFieldQueryService.Execute(new AiQueryPlan(EngineerIntent.ClassFieldQuery, null,
            leader is null ? [] : [new(leader.CarIndex, ["class_position", q.Contains("圈數") || q.Contains("圈数") ? "current_lap" : "last_lap"])],
            null, .9, "local-explicit"), snapshot, now);
    }
}
