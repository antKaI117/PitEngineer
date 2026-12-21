using System.Globalization;

namespace RaceEngineer.Core;

public sealed record SessionDriverInfo(
    int CarIndex,
    string DriverName,
    string TeamName,
    string CarNumber,
    int? ClassId,
    string ClassName,
    string CarName = "Unknown",
    int? UserId = null,
    int? TeamId = null);

public sealed record SessionDescriptor(
    int SessionNumber,
    string SessionType,
    string SessionName,
    int? SessionLaps,
    double? SessionTimeSeconds);

public sealed record TireCompoundInfo(int TireIndex, string CompoundType);

public sealed record ParsedSessionInfo(
    string TrackName,
    string TrackDisplayName,
    string TrackConfigName,
    int? SessionId,
    int? SubSessionId,
    int? PlayerCarIndex,
    IReadOnlyDictionary<int, SessionDriverInfo> Drivers,
    IReadOnlyDictionary<int, SessionDescriptor> Sessions,
    IReadOnlyDictionary<int, TireCompoundInfo> TireCompounds,
    IReadOnlyList<double> SectorStartPercentages,
    double? TrackLengthMeters,
    int? ActiveDriverUserId = null,
    int? IncidentLimit = null)
{
    public static ParsedSessionInfo Empty { get; } = new("Unknown", "Unknown", "", null, null, null,
        new Dictionary<int, SessionDriverInfo>(), new Dictionary<int, SessionDescriptor>(),
        new Dictionary<int, TireCompoundInfo>(), [], null);

    public SessionDriverInfo? Driver(int carIndex) => Drivers.TryGetValue(carIndex, out var value) ? value : null;
    public SessionDescriptor? Session(int sessionNumber) => Sessions.TryGetValue(sessionNumber, out var value) ? value : null;
    public TireCompoundInfo? TireCompound(int tireIndex) => TireCompounds.TryGetValue(tireIndex, out var value) ? value : null;
    public VehicleSettingsSnapshot VehicleSettings { get; init; } = new();
}

public static class SessionInfoParser
{
    public static ParsedSessionInfo Parse(string? yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml)) return ParsedSessionInfo.Empty;
        var weekend = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var weekendOptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int? weekendOptionsIndent = null;
        var driverInfo = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var driverRows = new List<Dictionary<string, string>>();
        var sessionRows = new List<Dictionary<string, string>>();
        var tireRows = new List<Dictionary<string, string>>();
        var sectorRows = new List<Dictionary<string, string>>();
        Dictionary<string, string>? currentRow = null;
        string section = "";
        string list = "";
        var listItemIndent = -1;

        foreach (var raw in yaml.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var indent = raw.TakeWhile(char.IsWhiteSpace).Count();
            var line = raw.Trim();
            if (line.StartsWith('#')) continue;
            if (weekendOptionsIndent is int optionsIndent && indent <= optionsIndent) weekendOptionsIndent = null;
            if (indent == 0 && line.EndsWith(':'))
            {
                section = line[..^1]; list = ""; currentRow = null; listItemIndent = -1; continue;
            }
            if (section.Equals("WeekendInfo", StringComparison.OrdinalIgnoreCase) && line.Equals("WeekendOptions:", StringComparison.OrdinalIgnoreCase))
                weekendOptionsIndent = indent;
            else if (weekendOptionsIndent is not null) ParsePair(line, weekendOptions);
            if (line.Equals("Drivers:", StringComparison.OrdinalIgnoreCase)) { list = "Drivers"; currentRow = null; listItemIndent = -1; continue; }
            if (line.Equals("DriverTires:", StringComparison.OrdinalIgnoreCase)) { list = "DriverTires"; currentRow = null; listItemIndent = -1; continue; }
            if (line.Equals("Sessions:", StringComparison.OrdinalIgnoreCase)) { list = "Sessions"; currentRow = null; listItemIndent = -1; continue; }
            if (line.Equals("Sectors:", StringComparison.OrdinalIgnoreCase) && section.Equals("SplitTimeInfo", StringComparison.OrdinalIgnoreCase))
            {
                list = "Sectors"; currentRow = null; listItemIndent = -1; continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                if (listItemIndent >= 0 && indent != listItemIndent) continue;
                listItemIndent = indent;
                currentRow = new(StringComparer.OrdinalIgnoreCase);
                if (list == "Drivers") driverRows.Add(currentRow);
                else if (list == "Sessions") sessionRows.Add(currentRow);
                else if (list == "DriverTires") tireRows.Add(currentRow);
                else if (list == "Sectors") sectorRows.Add(currentRow);
                ParsePair(line[2..], currentRow);
                continue;
            }
            if (currentRow is not null && (list == "Drivers" || list == "Sessions" || list == "DriverTires" || list == "Sectors"))
            {
                ParsePair(line, currentRow);
                continue;
            }
            if (section.Equals("WeekendInfo", StringComparison.OrdinalIgnoreCase)) ParsePair(line, weekend);
            else if (section.Equals("DriverInfo", StringComparison.OrdinalIgnoreCase)) ParsePair(line, driverInfo);
        }

        var drivers = driverRows.Select(ToDriver).Where(x => x is not null).Cast<SessionDriverInfo>()
            .GroupBy(x => x.CarIndex).ToDictionary(x => x.Key, x => x.Last());
        var sessions = sessionRows.Select(ToSession).Where(x => x is not null).Cast<SessionDescriptor>()
            .GroupBy(x => x.SessionNumber).ToDictionary(x => x.Key, x => x.Last());
        var tireCompounds = tireRows.Select(ToTireCompound).Where(x => x is not null).Cast<TireCompoundInfo>()
            .GroupBy(x => x.TireIndex).ToDictionary(x => x.Key, x => x.Last());
        var sectorStarts = sectorRows.Select(row => Number(row, "SectorStartPct"))
            .Where(value => value is >= 0 and < 1).Select(value => value!.Value)
            .Distinct().OrderBy(value => value).ToArray();
        return new(
            Value(weekend, "TrackName", "Unknown"),
            Value(weekend, "TrackDisplayName", Value(weekend, "TrackName", "Unknown")),
            Value(weekend, "TrackConfigName", ""),
            Int(weekend, "SessionID"),
            Int(weekend, "SubSessionID"),
            Int(driverInfo, "DriverCarIdx"),
            drivers,
            sessions,
            tireCompounds,
            sectorStarts,
            DistanceMeters(weekend, "TrackLength"),
            Int(driverInfo, "DriverUserID"),
            Int(weekendOptions, "IncidentLimit") is > 0 and var limit ? limit : null)
        {
            VehicleSettings = VehicleSettingsReader.ParseSetup(yaml)
        };
    }

    private static SessionDriverInfo? ToDriver(Dictionary<string, string> row)
    {
        var index = Int(row, "CarIdx");
        if (index is null) return null;
        return new(index.Value, Value(row, "UserName", "Unknown"), Value(row, "TeamName", ""), Value(row, "CarNumber", ""),
            Int(row, "CarClassID"), Value(row, "CarClassShortName", "Unknown"),
            Value(row, "CarScreenNameShort", Value(row, "CarScreenName", "Unknown")),
            Int(row, "UserID"), Int(row, "TeamID"));
    }

    private static SessionDescriptor? ToSession(Dictionary<string, string> row)
    {
        var number = Int(row, "SessionNum");
        if (number is null) return null;
        return new(number.Value, Value(row, "SessionType", "Unknown"), Value(row, "SessionName", Value(row, "SessionType", "Unknown")),
            Int(row, "SessionLaps"), Seconds(row, "SessionTime"));
    }

    private static TireCompoundInfo? ToTireCompound(Dictionary<string, string> row)
    {
        var index = Int(row, "TireIndex");
        if (index is null) return null;
        return new(index.Value, Value(row, "TireCompoundType", "Unknown"));
    }

    private static void ParsePair(string line, IDictionary<string, string> target)
    {
        var separator = line.IndexOf(':');
        if (separator <= 0) return;
        target[line[..separator].Trim()] = Scalar(line[(separator + 1)..]);
    }

    private static string Scalar(string value)
    {
        var result = value.Trim();
        if (result.Length >= 2 && ((result[0] == '"' && result[^1] == '"') || (result[0] == '\'' && result[^1] == '\'')))
            result = result[1..^1];
        return result.Replace("\\\"", "\"", StringComparison.Ordinal);
    }

    private static string Value(IReadOnlyDictionary<string, string> values, string key, string fallback) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    private static double? DistanceMeters(IReadOnlyDictionary<string, string> values, string key)
    {
        if (!values.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        var unit = parts.Length > 1 ? parts[1].ToLowerInvariant() : "m";
        return unit switch { "km" => value * 1000, "mi" or "mile" or "miles" => value * 1609.344, "m" => value, _ => null };
    }

    private static int? Int(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && int.TryParse(value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static double? Seconds(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && double.TryParse(value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static double? Number(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && double.TryParse(value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
}

public sealed record OpponentRelation(
    double? GapSeconds,
    int LapDifference,
    double RelativeProgress,
    string GapSource = "estimated_track_time");

public static class OpponentGapCalculator
{
    public static OpponentRelation Calculate(
        int playerLap, double playerLapDistance, double? playerEstimatedTime,
        int opponentLap, double opponentLapDistance, double? opponentEstimatedTime,
        double? referenceLapSeconds,
        double? playerRaceTimeBehindLeader = null,
        double? opponentRaceTimeBehindLeader = null)
    {
        var lapDifference = opponentLap - playerLap;
        var relativeProgress = lapDifference + ClampLapDistance(opponentLapDistance) - ClampLapDistance(playerLapDistance);

        // In a race CarIdxF2Time is the authoritative cumulative time behind the
        // leader. Subtracting the two cars' values gives the same live interval
        // shown by iRacing's Relative/F3 black box. CarIdxEstTime is only a track-
        // position estimate and can be several seconds wrong on a long circuit.
        if (ValidRaceTime(playerRaceTimeBehindLeader) && ValidRaceTime(opponentRaceTimeBehindLeader))
        {
            var officialGap = playerRaceTimeBehindLeader!.Value - opponentRaceTimeBehindLeader!.Value;
            return new(double.IsFinite(officialGap) ? officialGap : null, lapDifference, relativeProgress,
                "race_time_behind_leader");
        }

        if (playerEstimatedTime is not double playerTime || opponentEstimatedTime is not double opponentTime)
            return new(null, lapDifference, relativeProgress, "unavailable");
        var gap = opponentTime - playerTime;
        if (referenceLapSeconds is > 30)
        {
            gap += lapDifference * referenceLapSeconds.Value;
            if (relativeProgress > 0 && gap < 0) gap += referenceLapSeconds.Value;
            else if (relativeProgress < 0 && gap > 0) gap -= referenceLapSeconds.Value;
            if (lapDifference == 0 && Math.Abs(gap) > referenceLapSeconds.Value * .5)
                return new(null, lapDifference, relativeProgress);
        }
        if (Math.Abs(relativeProgress) < .000001 ||
            relativeProgress > 0 && gap <= 0 || relativeProgress < 0 && gap >= 0)
            return new(null, lapDifference, relativeProgress);
        return new(gap, lapDifference, relativeProgress);
    }

    private static bool ValidRaceTime(double? value) => value is >= 0 && double.IsFinite(value.Value);
    private static double ClampLapDistance(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, .999999) : 0;
}

public static class AdjacentOpponentDirection
{
    private const double ProgressTolerance = .000001;

    public static bool Matches(OpponentSnapshot opponent, bool ahead)
    {
        if (Math.Abs(opponent.RelativeProgress) > ProgressTolerance)
            return ahead ? opponent.RelativeProgress > 0 : opponent.RelativeProgress < 0;
        return opponent.GapSeconds is double gap && (ahead ? gap > 0 : gap < 0);
    }

    public static double Distance(OpponentSnapshot opponent) =>
        Math.Abs(opponent.RelativeProgress) > ProgressTolerance
            ? Math.Abs(opponent.RelativeProgress)
            : Math.Abs(opponent.GapSeconds ?? double.MaxValue);
}
