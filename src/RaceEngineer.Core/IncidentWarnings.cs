namespace RaceEngineer.Core;

public static class IncidentWarnings
{
    public static SituationReportItem? Build(RaceSnapshot s, bool english)
    {
        if (!s.IsConnected || s.DataAge > TimeSpan.FromMilliseconds(500) ||
            !s.SessionType.Equals("Race", StringComparison.OrdinalIgnoreCase) || s.IncidentLimit is not > 0) return null;
        // Session penalties apply to the car/team total, not only the current driver's points.
        if (s.TeamIncidentCount is not >= 0) return null;
        var remaining = Math.Max(0, s.IncidentLimit.Value - s.TeamIncidentCount.Value);
        if (remaining > 10) return null;
        var severity = remaining == 0 ? 4 : remaining <= 1 ? 3 : remaining <= 4 ? 2 : 1;
        return new("incident_limit_warning", "track_limits", 99 + severity, 1, severity,
            english
                ? remaining == 0 ? "You've reached the session incident limit. Check race control."
                    : $"Only {remaining} incident points to the disqualification limit. Keep it clean."
                : remaining == 0 ? "已達到本場 incident 上限，請留意賽會訊息。"
                    : $"距離取消資格上限只剩 {remaining} 個 incident 點數，注意保持乾淨。",
            new Dictionary<string, object?>
            {
                ["incident_limit"] = s.IncidentLimit, ["incident_count"] = s.TeamIncidentCount,
                ["incident_points_remaining"] = remaining, ["warning_level"] = severity
            });
    }
}
