namespace RaceEngineer.Core;

/// <summary>Summarizes observed history; never claims an official finish or an unobserved cause of time loss.</summary>
public static class SessionDebriefService
{
    public static ToolResult Build(RaceIntelligenceStore memory, RaceSnapshot snapshot)
    {
        var span = memory.ObservedSpan;
        var laps = memory.RecentLaps(snapshot.PlayerCarIndex);
        var clean = laps.Where(lap => lap.Valid && lap.TrafficExposure < .15 &&
            lap.LapTimeSeconds is > 30 and < 1200).OrderBy(lap => lap.LapTimeSeconds).ToArray();
        double? median = clean.Length == 0 ? null : clean.Length % 2 == 1 ? clean[clean.Length / 2].LapTimeSeconds
            : (clean[clean.Length / 2 - 1].LapTimeSeconds + clean[clean.Length / 2].LapTimeSeconds) / 2;
        var events = memory.Events.Where(item => item.CarIndex == snapshot.PlayerCarIndex).ToArray();
        var fields = new Dictionary<string, object?>
        {
            ["scope"] = "observed_session_with_recent_lap_window", ["historical"] = true,
            ["observed_first_lap"] = span?.FirstLap, ["observed_last_lap"] = span?.LastLap,
            ["observed_first_class_position"] = span?.FirstClassPosition, ["observed_last_class_position"] = span?.LastClassPosition,
            ["position_scope"] = "observed_positions_not_official_result",
            ["observed_from"] = span?.FirstSeen.ToString("O"), ["observed_to"] = span?.LastSeen.ToString("O"),
            ["retained_lap_count"] = laps.Count, ["clean_lap_count"] = clean.Length,
            ["excluded_lap_count"] = laps.Count - clean.Length,
            ["lap_window_first"] = laps.FirstOrDefault()?.Lap, ["lap_window_last"] = laps.LastOrDefault()?.Lap,
            ["best_clean_lap_seconds"] = clean.FirstOrDefault()?.LapTimeSeconds, ["median_clean_lap_seconds"] = median,
            ["largest_clean_lap_spread_seconds"] = clean.Length >= 2 ? clean[^1].LapTimeSeconds - clean[0].LapTimeSeconds : (double?)null,
            ["observed_pit_entries"] = events.Count(item => item.Kind == RaceEventKind.PitEntry),
            ["observed_tyre_changes"] = events.Count(item => item.Kind == RaceEventKind.TyreChange)
        };
        return new("get_session_debrief", fields, [], span?.LastSeen ?? snapshot.Timestamp, span is null ? 0 : .85,
            ["Summary covers observed data only. Pace uses at most the latest 50 completed laps; missing race time and causes of losses are not inferred."]);
    }
}
