using RaceEngineer.Core;
using static RaceEngineer.Persistence.Sqlite;

namespace RaceEngineer.Persistence;

internal static class RaceSchema
{
    public const string Disk = """
        PRAGMA journal_mode=WAL;
        PRAGMA synchronous=NORMAL;
        PRAGMA cache_size=-65536;
        BEGIN IMMEDIATE;
        CREATE TABLE IF NOT EXISTS _pe_sessions(version INTEGER PRIMARY KEY CHECK(version=1), source, session_id, sub_id, track, phase);
        CREATE TABLE IF NOT EXISTS _pe_runs(run_id TEXT PRIMARY KEY, started_ms, end_reason, player_id);
        CREATE TABLE IF NOT EXISTS _pe_entries(run_id,entry_id,class_id,car_no,is_player,PRIMARY KEY(run_id,entry_id));
        CREATE TABLE IF NOT EXISTS _pe_driver_stints(run_id,entry_id,driver_id,start_ms,end_ms,PRIMARY KEY(run_id,entry_id,start_ms));
        CREATE TABLE IF NOT EXISTS _pe_laps(run_id,entry_id,lap_no,lap_ms,stint,driver_id,fuel_l,tyre_raw,traffic,
          valid,issues,yellow,in_lap,out_lap,transition_lap,completed,at_ms,seq,PRIMARY KEY(run_id,entry_id,lap_no));
        CREATE TRIGGER IF NOT EXISTS _pe_lap_conflict BEFORE INSERT ON _pe_laps
          WHEN EXISTS(SELECT 1 FROM _pe_laps l WHERE l.run_id=NEW.run_id AND l.entry_id=NEW.entry_id
            AND l.lap_no=NEW.lap_no AND (l.lap_ms IS NOT NEW.lap_ms OR l.issues<>NEW.issues OR l.driver_id IS NOT NEW.driver_id))
          BEGIN SELECT RAISE(ABORT,'lap conflict'); END;
        CREATE TABLE IF NOT EXISTS _pe_passes(run_id,entry_id,lap_no,turn_id,sector,elapsed_ms,start_ms,end_ms,map_version,
          PRIMARY KEY(run_id,sector,entry_id,lap_no,turn_id,end_ms)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS _pe_gap_history(run_id,entry_id,at_ms,gap_ms,lap_difference,source,class_pos,seq,
          PRIMARY KEY(run_id,entry_id,at_ms)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS _pe_weather(run_id,at_ms,air_c,track_c,rain,wetness,wind_ms,wind_rad,PRIMARY KEY(run_id,at_ms));
        CREATE TABLE IF NOT EXISTS _pe_race_events(run_id,entry_id,lap_no,kind,previous,current,at_ms,seq,
          PRIMARY KEY(run_id,at_ms,kind,entry_id));
        CREATE TABLE IF NOT EXISTS _pe_coverage(run_id,first_seq,last_seq,reason);
        CREATE TABLE IF NOT EXISTS _pe_commits(run_id TEXT PRIMARY KEY,commit_seq,at_ms);
        PRAGMA user_version=1;
        COMMIT;
        """;

    private static readonly string[] History =
        ["entries","driver_stints","laps","gap_history","weather","race_events","coverage","commits"];
    private static readonly string[] Live = ["race_state","player_now","cars_now","weather_now","setup_now","predictions"];
    private static readonly Dictionary<string,string> Derived = new()
    {
        ["player_laps"] = "SELECT l.* FROM v_laps l JOIN v_entries e USING(entry_id) WHERE e.is_player=1",
        ["stints"] = "SELECT entry_id,stint,MIN(lap_no) first_lap,MAX(lap_no) last_lap,COUNT(*) laps FROM v_laps GROUP BY entry_id,stint",
        ["pit_stops"] = """
            WITH p AS (SELECT entry_id,kind,at_ms,LEAD(kind) OVER w next_kind,LEAD(at_ms) OVER w next_ms,
              LAG(kind) OVER w prev_kind FROM v_race_events WHERE kind IN ('PitEntry','PitExit')
              WINDOW w AS (PARTITION BY entry_id ORDER BY at_ms))
            SELECT entry_id,CASE WHEN kind='PitEntry' THEN at_ms END entry_ms,
              CASE WHEN kind='PitExit' THEN at_ms WHEN next_kind='PitExit' THEN next_ms END exit_ms
            FROM p WHERE kind='PitEntry' OR prev_kind IS NOT 'PitEntry'
            """,
        ["matched_corners"] = """
            WITH clean AS (
              SELECT c.entry_id,c.lap_no,c.turn_id,c.elapsed_ms,c.map_version,e.is_player,l.driver_id
              FROM v_corners c JOIN v_laps l USING(entry_id,lap_no) JOIN v_entries e USING(entry_id)
              WHERE l.valid=1 AND l.transition_lap=0
              GROUP BY c.entry_id,c.lap_no,c.turn_id,c.map_version HAVING COUNT(*)=1
            )
            SELECT r.entry_id rival_id,p.lap_no,p.turn_id,p.elapsed_ms player_ms,r.elapsed_ms rival_ms,1 reliable,
              ROW_NUMBER() OVER (PARTITION BY r.entry_id,p.turn_id ORDER BY p.lap_no DESC) comparable_lap_rank,
              n.is_class_ahead,n.is_class_behind
            FROM clean p JOIN clean r USING(lap_no,turn_id,map_version)
              JOIN v_cars_now n ON n.entry_id=r.entry_id AND n.driver_id IS r.driver_id
              JOIN v_player_now me ON me.driver_id IS p.driver_id
            WHERE p.is_player=1 AND r.is_player=0
            """
    };

    public static HashSet<string> Mount(Sqlite db, string path, string run, bool previous)
    {
        var views = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void View(string name, string query)
        {
            views.Add("v_" + name);
            db.Execute($"CREATE TEMP VIEW v_{name} AS {query};");
        }

        db.Execute($"""
            ATTACH DATABASE {Value(new Uri(path).AbsoluteUri + "?mode=ro")} AS hist;
            PRAGMA hist.cache_size=-8192;
            CREATE TABLE _pe_race_state(run_id,as_of_seq,session_type,phase,flags,remaining_s,remaining_laps);
            CREATE TABLE _pe_player_now(entry_id,driver_id,lap_no,class_pos,fuel_l,last_lap_ms,best_lap_ms,progress,on_pit,tyre_raw,incidents);
            CREATE TABLE _pe_cars_now(entry_id,driver_id,class_id,car_no,class_pos,lap_no,gap_ms,lap_difference,
              last_lap_ms,on_pit,tyre_raw,is_class_ahead,is_class_behind);
            CREATE TABLE _pe_weather_now(air_c,track_c,rain,wetness,wind_ms,wind_rad);
            CREATE TABLE _pe_setup_now(brake_bias_pct,bias_source,rear_wing,wing_unit,wing_source);
            CREATE TABLE _pe_predictions(domain,metric,value,confidence,as_of_seq,at_ms,algorithm);
            """);
        foreach (var name in History)
            View(name, $"SELECT * FROM hist._pe_{name} WHERE run_id={Value(run)}");
        if (previous)
            View("previous_laps", $"SELECT * FROM hist._pe_laps WHERE run_id<>{Value(run)}");
        foreach (var name in Live) View(name, $"SELECT * FROM main._pe_{name}");
        View("corners", $"SELECT * FROM hist._pe_passes WHERE run_id={Value(run)} AND sector=0");
        View("sectors", $"SELECT * FROM hist._pe_passes WHERE run_id={Value(run)} AND sector=1");
        foreach (var (name, query) in Derived) View(name, query);
        return views;
    }

    public static long? Ms(double? seconds) => seconds is > 0 and < 86400 ? (long)Math.Round(seconds.Value * 1000) : null;
    public static string Row(params object?[] fields) => "(" + string.Join(',',fields.Select(Value)) + ")";

    public static void Refresh(Sqlite db, RaceSnapshot s, RaceVersion version,
        IReadOnlyDictionary<string,ToolResult> predictions, Func<int?,int?> driver, bool observedPositiveFuel = false)
    {
        var text = new System.Text.StringBuilder("BEGIN;");
        foreach (var name in Live) text.Append($"DELETE FROM _pe_{name};");
        void Insert(string table, params object?[] values) => text.Append($"INSERT INTO _pe_{table} VALUES{Row(values)};");
        Insert("race_state",version.Run,version.Sequence,s.SessionType,s.SessionPhase,s.SessionFlags,s.SessionTimeRemainingSeconds,s.LapsRemaining);
        Insert("player_now",s.PlayerCarIndex,driver(s.ActiveDriverUserId),s.Lap,s.ClassPosition,
            FuelTelemetry.EffectiveFuelLiters(s, observedPositiveFuel),Ms(s.LastLapSeconds),
            Ms(s.BestLapSeconds),s.LapDistance,s.OnPitRoad,s.CurrentTireCompoundType,s.PlayerIncidentCount);
        var front = RaceScope.Adjacent(s,true);
        var rear = RaceScope.Adjacent(s,false);
        foreach (var c in s.Opponents)
            Insert("cars_now",c.CarIndex,driver(c.DriverUserId),c.ClassId,c.CarNumber,c.ClassPosition,c.Lap,
                c.GapSeconds is double g ? Math.Round(g*1000) : null,c.LapDifference,Ms(c.LastLapSeconds),c.OnPitRoad,
                c.TireCompoundType,c==front,c==rear);
        var w=s.Weather;
        Insert("weather_now",w.AirTemperatureC,w.TrackTemperatureC,w.Precipitation,w.TrackWetness?.ToString(),w.WindSpeedMs,w.WindDirectionRad);
        var v=s.VehicleSettings;
        Insert("setup_now",v.BrakeBiasPercent,v.BrakeBiasSource,v.RearWingValue,v.RearWingUnit,v.RearWingSource);
        foreach (var (domain,result) in predictions)
            foreach (var (key,value) in result.Fields)
                if (value is bool or int or long or double or float or decimal ||
                    value is string && key is "strategy" or "action" or "trend" or "recommendation")
                    Insert("predictions",domain,key,value,result.Confidence,version.Sequence,result.Timestamp.ToUnixTimeMilliseconds(),1);
        db.Execute(text.Append("COMMIT;").ToString());
    }
}
