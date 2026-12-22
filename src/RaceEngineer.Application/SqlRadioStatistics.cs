using System.Globalization;
using System.Text.RegularExpressions;
using RaceEngineer.Core;

namespace RaceEngineer.Application;

internal static partial class SqlRadioEvidence
{
    private static readonly Regex LapAggregate = new(
        @"^(?<op>avg|min|max)\s*\(\s*(?:\w+\.)?lap_ms\s*\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CornerAggregate = new(
        @"^avg\s*\(\s*(?<table>\w+\.)?player_ms\s*-\s*(?:\w+\.)?rival_ms\s*\)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string[] Expressions(string sql)
    {
        var body = ExtractTopLevelSelectList(MaskSql(sql));
        return body == null ? [] : SplitTopLevelCommas(body).Select(x =>
            Regex.Replace(x.Trim(), @"(?<=\))\s*(?:as\s+)?[\w]+$", "", RegexOptions.IgnoreCase).Trim()).ToArray();
    }

    private static string MaskSql(string sql) =>
        Regex.Replace(sql, @"--[^\r\n]*|/\*[\s\S]*?\*/|'(?:''|[^'])*'|""(?:""""|[^""])*""|\[[^\]]*\]|" +
            @"`[^`]*`", m => new string(' ', m.Length));

    // Add private witnesses to the same aggregate, so the WHERE, GROUP BY, ordering and
    // snapshot are identical. Never pass the extra columns to the model.
    internal sealed record QueryPlan(string Sql, string Original, int Witnesses, int Measure,
        int? WindowSize = null, bool AllowSubset = false)
    {
        public (RaceQueryResult Result, object?[][] Witness) Unpack(RaceQueryResult raw)
        {
            if (Witnesses == 0) return (raw, []);
            int end = raw.Columns.Length - Witnesses;
            if (end != Expressions(Original).Length || raw.Columns.Skip(end).Any(c => !c.StartsWith("__radio_", StringComparison.Ordinal)))
                throw new RadioEvidenceException("ambiguous_statistics");
            // SQLite reports no origin for AVG itself. Ask for the bare input in the same
            // statement and inspect its origin, never its arbitrary value within a group.
            if (Witnesses is 2 or 4 && raw.Origins[end + 1] != "lap_ms")
                throw new RadioEvidenceException("unverified_lap_source");
            foreach (var row in raw.Rows)
            {
                if (row[end] is not long n || n <= 0 || Number(row[Measure]) == null)
                    throw new RadioEvidenceException("empty_statistic");
                if (WindowSize is int size)
                {
                    if (row[end + 2] is not string expected || row[end + 3] is not string actual)
                        throw new RadioEvidenceException("window_mismatch");
                    var pool = expected.Split(',');
                    if (pool.Length != size || (!AllowSubset && n != size))
                        throw new RadioEvidenceException("window_mismatch");
                    // Preserve duplicate lap times, but don't let the same lap count twice.
                    var remaining = pool.GroupBy(x => x).ToDictionary(group => group.Key, group => group.Count());
                    foreach (var time in actual.Split(','))
                        if (!remaining.ContainsKey(time) || --remaining[time] < 0)
                            throw new RadioEvidenceException("window_mismatch");
                }
                for (int i = 0; i < end; ++i)
                    if (raw.Columns[i].Equals("samples", StringComparison.OrdinalIgnoreCase) && Number(row[i]) != n)
                        throw new RadioEvidenceException("sample_count_mismatch");
            }
            return (raw with { Sql = Original, Columns = raw.Columns[..end], Origins = raw.Origins[..end],
                Rows = raw.Rows.Select(row => row[..end]).ToArray() }, raw.Rows.Select(row => row[end..]).ToArray());
        }
    }

    private static bool HasFilter(string question) => Regex.IsMatch(question,
        @"除|去掉|剔|扣|篩|筛|只算|只看|只計|只计|過濾|过滤|trim|exclud|remov|discard|drop|filter|except|only|without",
        RegexOptions.IgnoreCase);

    public static QueryPlan Plan(string sql, int? samples, string? window, string question)
    {
        var plain = new QueryPlan(sql, sql, 0, -1);
        if (sql.Length > 8192) return plain; // SQLite guard rejects oversized input.
        var masked = MaskSql(sql);
        if (ExtractTopLevelSelectList(masked, out var end) == null || !MatchWord(masked, end, "FROM"))
            return plain;
        var expressions = Expressions(sql);
        if (expressions.Any(e => e == "*" || e.EndsWith(".*", StringComparison.Ordinal))) return plain;
        int corner = Array.FindIndex(expressions, e => CornerAggregate.IsMatch(e));
        int lap = Array.FindIndex(expressions, e => LapAggregate.IsMatch(e));
        if (lap < 0 && corner < 0) return plain;
        var measure = corner >= 0 ? corner : lap;
        var expr = expressions[measure];
        var arg = expr[(expr.IndexOf('(') + 1)..^1];
        var proof = new List<string> { $"count({arg})" };
        int? windowSize = null;
        bool subset = false;
        if (corner >= 0)
        {
            var p = CornerAggregate.Match(expr).Groups["table"].Value;
            proof.AddRange([$"min({p}rival_id)", $"max({p}rival_id)", $"count(distinct {p}lap_no)",
                $"min({p}reliable)", $"max({p}comparable_lap_rank)", $"count(distinct {p}turn_id)"]);
        }
        else
        {
            proof.Add(arg);
            // Only constrain an explicitly specified player window. Filters may return
            // a subset of that window; they must not make a short history look complete.
            if (samples is > 0 && window is "recent_valid" or "fastest_valid") windowSize = samples;
            else if (Regex.IsMatch(masked, @"\bv_player_laps\b", RegexOptions.IgnoreCase) &&
                     Regex.IsMatch(question, @"有效的?圈|\bvalid\s+laps?\b", RegexOptions.IgnoreCase))
            {
                windowSize = RecentCount(question);
                subset = HasFilter(question) || Regex.IsMatch(masked, @"\bgroup\s+by\b", RegexOptions.IgnoreCase);
            }
            if (windowSize != null)
            {
                var order = window == "fastest_valid" ? "lap_ms,lap_no DESC" : "lap_no DESC";
                proof.Add($"(SELECT group_concat(lap_ms) FROM (SELECT lap_ms FROM temp.v_player_laps WHERE valid=1 AND completed=1 AND lap_ms>0 ORDER BY {order} LIMIT {windowSize}))");
                proof.Add($"group_concat({arg})");
            }
        }
        var columns = string.Concat(proof.Select((item, i) => $", {item} AS __radio_{i} "));
        return new(sql.Insert(end, columns), sql, proof.Count, measure, windowSize, subset);
    }

    private static SqlEvidenceBundle? Statistics(RaceQueryResult result, RaceSnapshot snapshot, int? samples,
        string question, bool en, object?[][] witness)
    {
        if (witness.Length == 0) return null;
        var expr = Expressions(result.Sql!);
        var facts = new Dictionary<string, string>();
        var tokens = new List<string>();
        var counts = new List<AllowedNumber>();
        int turn = Array.IndexOf(result.Origins, "turn_id");
        int corner = Array.FindIndex(expr, e => CornerAggregate.IsMatch(e));
        if (corner >= 0 && turn >= 0)
            return CornerStatistics(result, snapshot, question, en, witness, turn, corner);

        // Only treat a plain lap measurement as lap time, never a sum or an arbitrary delta.
        var origins = (string[])result.Origins.Clone();
        var measures = Enumerable.Range(0, expr.Length).Where(i => LapAggregate.IsMatch(expr[i])).ToArray();
        if (measures.Length == 0) return null;
        foreach (int i in measures) origins[i] = "lap_ms";
        var typed = result with { Origins = origins };
        var driver = Array.IndexOf(origins, "driver_id");
        var stint = Array.IndexOf(origins, "stint");
        var entry = Array.IndexOf(origins, "entry_id");
        var requested = RecentCount(question);
        for (int j = 0; j < result.Rows.Count; ++j)
        {
            var row = result.Rows[j];
            var count = (long)witness[j][0]!;
            if (samples.HasValue && samples != count)
                throw new RadioEvidenceException("sample_count_mismatch");
            if (requested.HasValue && result.Rows.Count == 1 && count != requested && !HasFilter(question))
                throw new RadioEvidenceException("lap_count_mismatch");
            if (j >= 3) continue;
            counts.Add(MakeCountAllowed("sample_count", count));
            var labels = new List<string>();
            if (driver >= 0 && row[driver] is long d) labels.Add(en ? $"Driver {d}" : $"車手代號 {d}");
            if (entry >= 0 && row[entry] is long car) labels.Add(en ? $"Entry {car}" : $"車輛代號 {car}");
            if (stint >= 0 && row[stint] is long st) labels.Add($"Stint {st}");
            labels.Add(en ? $"{count} laps" : $"{count} 圈");
            var values = new List<string>();
            foreach (int i in measures)
            {
                if (Number(row[i]) is not double ms || ms is <= 0 or >= 3_600_000)
                    throw new RadioEvidenceException("invalid_lap_measure");
                var label = LapAggregate.Match(expr[i]).Groups["op"].Value.ToLowerInvariant() switch
                {
                    "min" => en ? "best" : "最快",
                    "max" => en ? "slowest" : "最慢",
                    _ => en ? "average" : "平均"
                };
                values.Add($"{label} {Lap(ms)}");
                tokens.Add(Lap(ms));
            }
            var key = driver >= 0 && row[driver] is long id ? $"driver{id}" :
                result.Rows.Count == 1 ? "sql_result" : $"group{j}";
            if (facts.ContainsKey(key)) key = $"group{j}";
            facts[key] = string.Join(en ? ", " : "，", labels.Concat(values)) + (en ? "." : "。");
        }
        return BuildBundle(typed, facts, counts, tokens, en);
    }

    private static int? RecentCount(string question)
    {
        var match = Regex.Match(question,
            @"(?:最近|過去|过去|最後|最后)\s*(?<n>\d+|[一二两兩三四五六七八九十]+)\s*[個个]?\s*(?:已完成|有效|可比(?:較|较)?)?的?圈|\b(?:last|most recent|past)\s+(?<n>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+(?:(?:completed|valid|comparable|clean)\s+)?laps?\b",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        string n = match.Groups["n"].Value;
        if (int.TryParse(n, out var count)) return count;
        for (int i = 1; i <= 99; i++)
            if (MakeCountAllowed("n", i).AcceptedForms.Contains(n, StringComparer.OrdinalIgnoreCase)) return i;
        return null;
    }

    private static bool MatchesCorner(string answer, string id, double loss, bool front)
    {
        bool Has(string pattern) => Regex.IsMatch(answer, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!Has(@"(?<![a-zA-Z0-9])" + Regex.Escape(id) + @"(?![a-zA-Z0-9])") ||
            Has(front ? @"後車|后车|\bbehind\b" : @"前車|前车|\bahead\b")) return false;
        if (loss == 0) return Has(@"持平|相同|\blevel\b|\bequal\b") && !Has(@"快|慢|faster|slower");
        if (!Has(@"(?<![\d.])" + Regex.Escape((Math.Abs(loss) / 1000).ToString("0.###", CultureInfo.InvariantCulture)) +
                @"0*\s*(?:秒|s(?:ec(?:ond)?s?)?\b)")) return false;
        bool rivalFirst = Has(front ? @"前車|前车|car ahead" : @"後車|后车|car behind");
        bool playerFirst = Has(@"\b(?:we|you)\s+(?:are|lose|gain)|(?:你|我們|我们)(?:在|比|快|慢|損失|损失)");
        if (rivalFirst == playerFirst) return false;
        bool faster = Has(@"更?快|faster|\bgain");
        bool slower = Has(@"慢|損失|损失|slower|\blose");
        return faster != slower && faster == (rivalFirst == (loss > 0));
    }

    private static SqlEvidenceBundle CornerStatistics(RaceQueryResult result, RaceSnapshot snapshot,
        string question, bool en, object?[][] witness, int turn, int corner)
    {
        var requested = RecentCount(question);
        var facts = new Dictionary<string, string>();
        var counts = new List<AllowedNumber>();
        var tokens = new List<string>();
        bool? ahead = null;
        for (int j = 0; j < result.Rows.Count; j++)
        {
            if (witness[j] is not [long n, long first, long last, long distinct, 1L, long maxRank, 1L] ||
                n < 3 || first != last || distinct != n || result.Rows[j][turn] is not string id ||
                Number(result.Rows[j][corner]) is not double loss)
                throw new RadioEvidenceException("unreliable_corner_samples");
            if (requested is int size && (maxRank != size || n != size))
                throw new RadioEvidenceException("corner_window_mismatch");
            bool front = RaceScope.Adjacent(snapshot, true)?.CarIndex == first;
            bool wantsFront = Regex.IsMatch(question, @"前車|前车|\bahead\b", RegexOptions.IgnoreCase);
            bool wantsRear = Regex.IsMatch(question, @"後車|后车|\bbehind\b", RegexOptions.IgnoreCase);
            if (wantsFront != wantsRear && front != wantsFront)
                throw new RadioEvidenceException("wrong_corner_rival");
            if (!front && RaceScope.Adjacent(snapshot, false)?.CarIndex != first)
                throw new RadioEvidenceException("wrong_corner_rival");
            if (ahead.HasValue && ahead != front) throw new RadioEvidenceException("mixed_corner_rivals");
            ahead = front;
            if (j >= 3) continue;
            string rival = front ? en ? "Car ahead" : "前車" : en ? "Car behind" : "後車";
            string delta = (Math.Abs(loss) / 1000).ToString("0.000", CultureInfo.InvariantCulture);
            string direction = loss > 0 ? en ? "faster" : "快" : en ? "slower" : "慢";
            facts[j == 0 ? "corner_loss" : $"corner{j}"] = loss == 0
                ? en ? $"{id}: level with the {rival.ToLowerInvariant()} over {n} laps." : $"{id}，{n} 圈平均與{rival}持平。"
                : en ? $"{rival} {delta} seconds {direction} at {id} on average over {n} laps."
                     : $"{id}，{n} 圈平均{rival}比你{direction} {delta} 秒。";
            counts.Add(MakeCountAllowed("sample_count", n));
            counts.Add(new("turn", 0, "turn", id, [id]));
            tokens.Add(id);
            tokens.Add(delta);
        }
        return BuildBundle(result, facts, counts, tokens, en, (string)result.Rows[0][turn]!) with
        {
            RivalAhead = ahead, CornerLossMs = Number(result.Rows[0][corner])
        };
    }
}
