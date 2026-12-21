namespace RaceEngineer.Core;

public sealed record TimedPass(int CarIndex, int Lap, string Segment, double Seconds, DateTimeOffset End, bool Sector);
public sealed record RaceVersion(string Run, long Sequence, string Scope);
public sealed record RaceArchive(string Source, string Id, DateTime Modified, long Bytes, bool Busy);

public interface IRaceArchives
{
    Task<RaceArchive[]> ListAsync();
    Task ExportAsync(RaceArchive archive,string destination);
    Task RemoveAsync(RaceArchive archive);
}
public sealed record RaceQueryResult(RaceVersion Version, long Committed, string[] Columns,
    string[] Origins, IReadOnlyList<object?[]> Rows, TimeSpan Elapsed, bool CoverageGap,
    bool HasAuthorizedSource = true, string? Sql = null);

public interface IRaceDatabase : IAsyncDisposable
{
    RaceVersion? Version { get; }
    string? Warning { get; }
    void Observe(RaceSnapshot snapshot);
    void Disconnect();
    void RecordLap(CarLapSummary lap);
    void RecordEvent(RaceIntelligenceEvent change);
    void RecordPass(TimedPass pass);
    Task<RaceQueryResult> ReadAsync(RaceVersion version, RaceSnapshot snapshot,
        IReadOnlyDictionary<string, ToolResult> predictions, string sql, CancellationToken token);
}

public interface IRaceQueryProvider
{
    Task<string> QueryRaceAsync(string instructions, string request, CancellationToken cancellationToken);
}

public static class RaceScope
{
    public static string Source(RaceSnapshot s) => s.IsReplay ? "replay" : s.IsSimulated ? "demo" : "live";

    public static string Key(RaceSnapshot s) => string.Join('\n', Source(s), s.SessionId, s.SubSessionId,
        s.TrackCode, s.TrackName, s.TrackConfigName, s.SessionName, s.SessionType, s.PlayerCarIndex, s.PlayerClassId);

    public static bool Fresh(RaceSnapshot? s) => s is { IsConnected: true, Lap: >= 0 } &&
        s.DataAge.TotalMilliseconds <= 500 && (DateTimeOffset.UtcNow - s.Timestamp).TotalMilliseconds <= 500;

    public static OpponentSnapshot? Adjacent(RaceSnapshot s, bool ahead) =>
        s.Opponents.Where(o => !o.OnPitRoad && o.GapSeconds is not null &&
            (s.PlayerClassId is int id && o.ClassId is int other ? id == other :
             s.PlayerClassName != "Unknown" && s.PlayerClassName.Equals(o.ClassName, StringComparison.OrdinalIgnoreCase)) &&
            AdjacentOpponentDirection.Matches(o, ahead)).MinBy(AdjacentOpponentDirection.Distance);
}
