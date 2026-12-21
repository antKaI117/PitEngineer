using System.Globalization;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public sealed record LapTopSpeed(int Lap, double SpeedKph, double LapDistance,
    DateTimeOffset ObservedAt, bool Complete);

/// <summary>Constant work per SDK sample; retains maxima, never the raw speed stream.</summary>
public sealed class TopSpeedTracker
{
    private readonly object _gate = new();
    private readonly Queue<LapTopSpeed> _laps = new();
    private string? _session;
    private int? _lap;
    private DateTimeOffset? _lastSeen;
    private RaceSnapshot? _lastValid;
    private LapTopSpeed? _current;
    private LapTopSpeed? _sessionBest;
    private bool _complete;

    public IReadOnlyList<LapTopSpeed> RecentLaps { get { lock (_gate) return _laps.ToArray(); } }

    public void Reset() { lock (_gate) Clear(); }
    private void Clear()
    {
        _session = null; _lap = null; _lastSeen = null; _lastValid = null;
        _current = null; _sessionBest = null; _complete = false; _laps.Clear();
    }

    public void Observe(RaceSnapshot s)
    {
        if (s.Lap < 0) return;
        lock (_gate)
        {
            var key = Key(s);
            if (_session != key || _lap is int lap && s.Lap < lap) { Clear(); _session = key; }
            if (_lastSeen is { } last && s.Timestamp <= last) return;
            var gap = _lastSeen is { } seen && s.Timestamp - seen > TimeSpan.FromMilliseconds(500);
            if (_lap != s.Lap)
            {
                if (_current is not null)
                {
                    _laps.Enqueue(_current with { Complete = _complete && !gap && s.Lap == _lap + 1 });
                    while (_laps.Count > 50) _laps.Dequeue();
                }
                _complete = !gap && s.Lap > 0 && s.LapDistance is >= 0 and <= .01 &&
                    (_lap is null || s.Lap == _lap + 1);
                _lap = s.Lap; _current = null;
            }
            _lastSeen = s.Timestamp;
            if (gap) _complete = false;
            if (!s.IsConnected || s.DataAge > TimeSpan.FromMilliseconds(500) || s.OnPitRoad ||
                s.TrackSurface != 3 || s.LapDistance is < 0 or >= 1 || !double.IsFinite(s.LapDistance) ||
                s.SpeedMs is not double speed || !double.IsFinite(speed) || speed is < 0 or > 150)
            { _complete = false; _lastValid = null; return; }
            if (_lastValid is { SpeedMs: double priorSpeed } prior &&
                (s.Timestamp - prior.Timestamp).TotalSeconds is > 0 and <= .5 &&
                Math.Abs(speed - priorSpeed) > 30 * (s.Timestamp - prior.Timestamp).TotalSeconds + 1)
            { _complete = false; return; }
            _lastValid = s;
            var kph = Math.Round(speed * 3.6, 1, MidpointRounding.AwayFromZero);
            if (_current is not null && kph <= _current.SpeedKph &&
                _sessionBest is not null && kph <= _sessionBest.SpeedKph) return;
            var peak = new LapTopSpeed(s.Lap, kph, s.LapDistance, s.Timestamp, false);
            if (_current is null || kph > _current.SpeedKph) _current = peak;
            if (_sessionBest is null || kph > _sessionBest.SpeedKph) _sessionBest = peak;
        }
    }

    public ToolResult Build(RaceSnapshot s)
    {
        lock (_gate)
        {
            var fresh = s.IsConnected && s.DataAge <= TimeSpan.FromMilliseconds(500) && Key(s) == _session;
            var current = fresh && s.Lap == _lap ? _current : null;
            var previous = fresh ? _laps.LastOrDefault(l => l.Lap == s.Lap - 1) : null;
            var best = fresh ? _sessionBest : null;
            return new("get_top_speed", new Dictionary<string, object?>
            {
                ["scope"] = "session", ["historical"] = true, ["observation_scope"] = "since_recording_started",
                ["current_top_speed_kph"] = current?.SpeedKph,
                ["previous_top_speed_kph"] = previous?.SpeedKph,
                ["previous_lap_complete"] = previous?.Complete ?? false,
                ["session_top_speed_kph"] = best?.SpeedKph,
                ["comparison_difference_kph"] = current is not null && previous is not null
                    ? Math.Round(Math.Abs(current.SpeedKph - previous.SpeedKph), 1) : null,
                ["comparison_direction"] = current is null || previous is null ? "unknown"
                    : current.SpeedKph > previous.SpeedKph ? "higher" : current.SpeedKph < previous.SpeedKph ? "lower" : "equal",
                ["telemetry_stale"] = !fresh,
                ["current_lap_in_progress"] = true
            }, [], s.Timestamp, best is null ? 0 : .9,
                ["Player-only observed maxima; current lap is unfinished. Partial laps are observed peaks, not complete-lap maxima. No opponent speed or performance cause is inferred."]);
        }
    }

    private static string Key(RaceSnapshot s) =>
        $"{s.IsSimulated}|{s.SessionId}|{s.SubSessionId}|{s.TrackCode}|{s.TrackName}|{s.TrackConfigName}|{s.SessionName}|{s.SessionType}|{s.PlayerCarIndex}";
}

public static class TopSpeedQuery
{
    public static bool IsQuestion(string text) => Regex.IsMatch(text,
        @"\b(?:top|max(?:imum)?|peak)\s*(?:straight.line\s*)?speed\b|最高(?:尾速|時速|时速|速度|車速|车速|跑|開|开)|極速|极速|尾速",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsLapFollowUp(string text) => Regex.IsMatch(text,
        @"^(?:那|那麼|那么|and\s+|what\s+about\s+)?(?:這圈|这圈|本圈|上一圈|上圈|this\s+lap|last\s+lap|previous\s+lap).{0,35}(?:多少|幾多|几多|快|慢|高|低|\?|？|higher|lower|faster|slower|difference)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ToolResult Select(ToolResult result, string question)
    {
        if (result.ToolName != "get_top_speed") return result;
        bool Has(string pattern) => Regex.IsMatch(question, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var scope = Has(@"比|對比|对比|比較|比较|差|compare|versus|\bvs\b|difference|higher|lower|faster|slower") ? "compare"
            : Has(@"上一圈|上圈|前一圈|last\s+lap|previous\s+lap") ? "previous"
            : Has(@"本圈|這圈|这圈|這一圈|这一圈|this\s+lap|current\s+lap") ? "current" : "session";
        if (Has(@"前車|前车|後車|后车|對手|对手|car ahead|car behind|opponent|leader|\bp\s*\d|第一名|第[二三四五六七八九十\d]+名|car\s*#|車號|车号")) scope = "opponent_unavailable";
        else if (Has(@"直道|直線|直线|\bstraight\b")) scope = "location_unavailable";
        var fields = result.Fields.ToDictionary(p => p.Key, p => p.Value);
        fields["scope"] = scope;
        foreach (var key in new[] { "current_top_speed_kph", "previous_top_speed_kph", "session_top_speed_kph", "comparison_difference_kph" })
            if (!(scope == "compare" && key != "session_top_speed_kph" ||
                scope == "current" && key == "current_top_speed_kph" ||
                scope == "previous" && key == "previous_top_speed_kph" ||
                scope == "session" && key == "session_top_speed_kph"))
                fields[key] = null;
        return result with { Fields = fields };
    }

    public static string Format(AiToolResult result, string language)
    {
        var en = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        double? Number(string key) => result.Fields.GetValueOrDefault(key) is double value ? value : null;
        string N(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
        var scope = result.Fields.GetValueOrDefault("scope")?.ToString();
        if (scope == "opponent_unavailable") return en ? "Opponent top-speed data isn't available." : "目前沒有對手的最高尾速資料。";
        if (scope == "location_unavailable") return en ? "Top speeds aren't recorded by straight yet." : "目前還沒有按直道區分的最高尾速紀錄。";
        var value = Number(scope == "current" ? "current_top_speed_kph" : scope == "previous" ? "previous_top_speed_kph" : "session_top_speed_kph");
        if (scope == "compare")
        {
            if (Number("comparison_difference_kph") is not double difference)
                return en ? "I don't have both laps' top speeds to compare yet." : "目前還沒有這兩圈的最高尾速可供比較。";
            var direction = result.Fields.GetValueOrDefault("comparison_direction")?.ToString();
            var partial = result.Fields.GetValueOrDefault("previous_lap_complete") is not true;
            if (direction == "equal") return en ? $"Both observed peaks are equal at {N(Number("current_top_speed_kph")!.Value)} km/h. This lap is unfinished."
                : $"這兩圈已記錄的最高尾速同為 {N(Number("current_top_speed_kph")!.Value)} 公里／小時，這圈尚未完成。";
            return en ? $"This lap's observed top speed is {N(difference)} km/h {(direction == "lower" ? "lower" : direction == "higher" ? "higher" : "different")} than last lap's{(partial ? " observed peak" : "")}. This lap is unfinished."
                : $"這圈目前最高尾速比上一圈{(partial ? "已記錄峰值" : "")} {(direction == "lower" ? "低" : direction == "higher" ? "高" : "相差")} {N(difference)} 公里／小時，這圈尚未完成。";
        }
        if (value is null) return en ? "No reliable top-speed record is available for that period yet." : "目前還沒有這段時間的可靠最高尾速紀錄。";
        return scope switch
        {
            "current" => en ? $"This lap so far: {N(value.Value)} km/h." : $"這圈目前最高尾速 {N(value.Value)} 公里／小時。",
            "previous" => en ? $"Last lap's {(result.Fields.GetValueOrDefault("previous_lap_complete") is true ? "top speed" : "observed peak")}: {N(value.Value)} km/h."
                : $"上一圈{(result.Fields.GetValueOrDefault("previous_lap_complete") is true ? "最高尾速" : "已記錄的最高尾速")} {N(value.Value)} 公里／小時。",
            _ => en ? $"Since recording started, our top speed is {N(value.Value)} km/h." : $"從開始記錄到現在，最高尾速 {N(value.Value)} 公里／小時。"
        };
    }

    public static bool IsConsistent(string answer, ToolResult result)
    {
        if (result.ToolName != "get_top_speed") return true;
        // Numbers from another requested tool must not manufacture a missing speed.
        if (!result.Fields.Any(p => p.Key.EndsWith("_kph", StringComparison.Ordinal) && p.Value is double))
            return !Regex.IsMatch(answer, @"\d.*(?:km/h|kph|mph|公里|千米)", RegexOptions.IgnoreCase);
        if (Regex.IsMatch(answer, @"\bmph\b|英里|[-−]\s*\d", RegexOptions.IgnoreCase)) return false;
        if (result.Fields.GetValueOrDefault("scope")?.ToString() != "compare") return true;
        var direction = result.Fields.GetValueOrDefault("comparison_direction")?.ToString();
        return direction switch
        {
            "higher" => !Regex.IsMatch(answer, @"\blower\b|\bslower\b|更低|低了|較低|较低|更慢|慢了", RegexOptions.IgnoreCase),
            "lower" => !Regex.IsMatch(answer, @"\bhigher\b|\bfaster\b|更高|高了|較高|较高|更快|快了", RegexOptions.IgnoreCase),
            _ => true
        };
    }
}
