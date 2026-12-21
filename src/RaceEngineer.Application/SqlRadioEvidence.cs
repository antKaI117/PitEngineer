using System.Globalization;
using System.Text.RegularExpressions;
using RaceEngineer.Core;

namespace RaceEngineer.Application;

internal sealed record SqlEvidenceBundle(
    Dictionary<string, string> DerivedFacts,
    IReadOnlyList<Dictionary<string, object?>> StructuredRows,
    IReadOnlyList<AllowedNumber> AllowedNumbers,
    IReadOnlyList<string> GroundingTokens,
    bool HasRequiredCornerLoss = false,
    string? RequiredCornerId = null)
{
    public static readonly SqlEvidenceBundle Empty = new([], [], [], []);
}

internal static class SqlRadioEvidence
{
    private static readonly AiNumberValidator NumberValidator = new();

    private static string Lap(double ms) =>
        TimeSpan.FromMilliseconds(Math.Round(ms)).ToString(@"m\:ss\.fff", CultureInfo.InvariantCulture);

    private static double? Number(object? o) => o switch
    {
        long l => l,
        int i => i,
        double d when double.IsFinite(d) => d,
        float f when float.IsFinite(f) => f,
        decimal m => (double)m,
        _ => null
    };

    public static (string Spoken, bool AcceptedModelWording) ValidateAndSelectAnswer(
        string verifiedFallback,
        string? modelAnswer,
        string language,
        string question,
        IReadOnlyList<AllowedNumber> allowedNumbers,
        IReadOnlyList<AiToolResult> selectedTools,
        IReadOnlyList<string> groundingTokens,
        bool hasConcreteFallbackNumbers,
        string? requiredCornerId = null)
    {
        if (string.IsNullOrWhiteSpace(modelAnswer))
            return (verifiedFallback, false);

        var trimmed = modelAnswer.Trim();
        if (trimmed.Length > 400 || trimmed.Contains('{') || trimmed.Contains('}') || trimmed.Contains("```", StringComparison.Ordinal))
            return (verifiedFallback, false);

        if (RadioReplyStyle.ContainsTyrePermissionStatement(trimmed))
            return (verifiedFallback, false);

        if (!IsActionConsistent(trimmed, selectedTools))
            return (verifiedFallback, false);

        if (!AdjacentCarNamingPolicy.Allows(question, trimmed, selectedTools))
            return (verifiedFallback, false);

        var numberCheck = NumberValidator.Validate(trimmed, allowedNumbers);
        if (!numberCheck.IsValid)
            return (verifiedFallback, false);

        if (!string.IsNullOrWhiteSpace(requiredCornerId) &&
            !trimmed.Contains(requiredCornerId, StringComparison.OrdinalIgnoreCase))
            return (verifiedFallback, false);

        if (groundingTokens.Count > 0 || hasConcreteFallbackNumbers)
        {
            var mentionsAllowedNumber = allowedNumbers.Any(n => AiNumberValidator.ContainsAllowedNumber(trimmed, n));
            var mentionsGroundingToken = groundingTokens.Any(t =>
                !string.IsNullOrWhiteSpace(t) && trimmed.Contains(t, StringComparison.OrdinalIgnoreCase));
            if (!mentionsAllowedNumber && !mentionsGroundingToken)
                return (verifiedFallback, false);
        }

        return (trimmed, true);
    }

    private static bool IsActionConsistent(string answer, IReadOnlyList<AiToolResult> selectedTools)
    {
        var allowedPitActions = new HashSet<string>(StringComparer.Ordinal);
        bool stayOutAuthorized = false;
        bool tyreChoiceAuthorized = false;
        foreach (var tool in selectedTools)
        {
            if (tool.ToolName == "decide_should_pit" &&
                tool.Fields.TryGetValue("decision", out var pitDecision) &&
                Equals(pitDecision?.ToString(), "pit_now"))
            {
                allowedPitActions.Add("box_this_lap");
                allowedPitActions.Add("consider_pit");
            }
            if (tool.ToolName == "get_pit_window")
            {
                if (tool.Fields.TryGetValue("box_now", out var boxNow) && boxNow is true)
                    allowedPitActions.Add("box_this_lap");
                if (tool.Fields.TryGetValue("latest_lap", out var latest) && latest is not null)
                    allowedPitActions.Add("consider_pit");
            }
            if (tool.ToolName == "decide_can_stay_out" &&
                tool.Fields.TryGetValue("decision", out var stayDecision) &&
                Equals(stayDecision?.ToString(), "stay_out"))
            {
                stayOutAuthorized = true;
            }
            if (tool.ToolName == "get_tyre_recommendation" &&
                tool.Fields.TryGetValue("recommended_tyre_type", out var rec) &&
                rec is string tyre && !string.IsNullOrWhiteSpace(tyre))
            {
                tyreChoiceAuthorized = true;
            }
        }

        var fields = new Dictionary<string, object?> { ["allowed_pit_actions"] = allowedPitActions.ToArray() };
        if (SituationReportActionPolicy.IsConsistent(answer, fields))
            return true;

        // Permit explicit stay-out or tyre-choice wording only when the corresponding local tool
        // authorized it, while still rejecting unauthorized pit-now or pit-closure claims.
        if (!stayOutAuthorized && !tyreChoiceAuthorized)
            return false;

        if (Regex.IsMatch(answer,
            @"\bpit\s*(?:lane|road|window)?\b[^.!?。！？]{0,35}\b(?:clos(?:e|es|ed|ing)|shut)\b|(?:進站|进站|入站|維修區|维修区)[^。！？.!?]{0,20}(?:關閉|关闭|封閉|封闭)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;

        if (!allowedPitActions.Contains("box_this_lap") && Regex.IsMatch(answer,
            @"\b(?:box|pit|come\s+in)\s+(?:now|immediately|this\s+lap)\b|\b(?:must|need\s+to)\s+(?:box|pit)\b|(?:^|[.!?]\s*)(?:box|pit)[.!?]|(?:現在|现在|立即|立刻|馬上|马上|今圈|這圈|这圈|本圈|必須|必须|需要)(?:就|要|應該|应该)?(?:進站|进站|入站)|(?:進站|进站|入站)(?:吧|！|!)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;

        if (!stayOutAuthorized && Regex.IsMatch(answer,
            @"\b(?:stay\s+out|stay\s+on|remain\s+on)\b|(?:繼續留|继续留|留在)(?:場上|场上|賽道|赛道)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;

        if (!tyreChoiceAuthorized && Regex.IsMatch(answer,
            @"\b(?:box|pit|stop)\s+for\s+(?:wet|dry|slick|rain|tyre|tire)|(?:switch|change|go|fit)\s+(?:(?:to|onto|for)\s+)?(?:wet|dry|slick|rain)|(?:換上|换上|換|换|改用)(?:雨胎|濕胎|湿胎|乾胎|干胎)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;

        return true;
    }

    public static async Task<SqlEvidenceBundle> VerifyAsync(
        IRaceDatabase database,
        RaceSnapshot snapshot,
        IReadOnlyDictionary<string, ToolResult> projections,
        RaceQueryResult result,
        int? samples,
        string? window,
        bool en,
        CancellationToken token,
        string question)
    {
        if (result.Rows.Count == 0 || result.CoverageGap)
            return SqlEvidenceBundle.Empty;

        if (!result.HasAuthorizedSource)
            throw new RadioEvidenceException("no_authorized_source");

        if (HasForgedConstantProjection(result))
            throw new RadioEvidenceException("forged_constant");

        Dictionary<string, string> facts = new();
        var extraAllowed = new List<AllowedNumber>();
        var groundingTokens = new List<string>();
        string? requiredCornerId = null;

        int Origin(string field) => Array.IndexOf(result.Origins, field);
        int Index(string field) => Array.FindIndex(result.Columns, x => x.Equals(field, StringComparison.OrdinalIgnoreCase));

        async Task<RaceQueryResult> Proof(string sql)
        {
            var proof = await database.ReadAsync(result.Version, snapshot, projections, sql, token);
            if (proof.CoverageGap || proof.Committed != result.Committed)
                throw new RadioEvidenceException("history_changed");
            return proof;
        }

        // 1. Requested aggregate over valid player laps (preserves strict window/count semantics).
        if (samples is >= 1 and <= 100 && window is "recent_valid" or "fastest_valid" &&
            Index("samples") is int countCol && countCol >= 0 && result.Rows.Count == 1)
        {
            if (Number(result.Rows[0][countCol]) != samples)
                return SqlEvidenceBundle.Empty;
            string order = window == "recent_valid" ? "lap_no DESC" : "lap_ms,lap_no DESC";
            var proof = await Proof($"SELECT lap_no,lap_ms FROM v_player_laps WHERE valid=1 AND completed=1 AND lap_ms>0 ORDER BY {order} LIMIT {samples}");
            if (proof.Rows.Count != samples)
                return SqlEvidenceBundle.Empty;
            var laps = proof.Rows.Select(r => Convert.ToDouble(r[1])).ToArray();
            var period = window == "recent_valid" ? (en ? "last" : "最近") : (en ? "fastest" : "最快");
            foreach (var (field, value, label) in new[]
            {
                ("avg_ms", laps.Average(), en ? "Average" : "平均"),
                ("best_ms", laps.Min(), en ? "Best" : "最快"),
                ("worst_ms", laps.Max(), en ? "Slowest" : "最慢")
            })
            {
                int col = Index(field);
                if (col < 0 || Number(result.Rows[0][col]) is not double ms || Math.Abs(ms - value) > .0001) continue;
                facts[field] = en ? $"{label} over your {period} {samples} valid laps: {Lap(ms)}."
                    : $"你{period} {samples} 個有效圈，{label}圈速 {Lap(ms)}。";
                groundingTokens.Add(Lap(ms));
            }
            if (facts.Count == 0) return SqlEvidenceBundle.Empty;
            return BuildBundle(result, facts, extraAllowed, groundingTokens, en);
        }

        // 2. Driver fastest-three ranking.
        if (Origin("driver_id") is int driver && driver >= 0 && Index("avg_ms") >= 0 && Index("samples") >= 0)
        {
            var proof = await Proof("""
                WITH ranked AS (
                  SELECT driver_id,lap_ms,ROW_NUMBER() OVER(PARTITION BY driver_id ORDER BY lap_ms) rn
                  FROM v_laps WHERE valid=1 AND driver_id IS NOT NULL AND lap_ms>0)
                SELECT driver_id,AVG(lap_ms) FROM ranked WHERE rn<=3 GROUP BY driver_id HAVING COUNT(*)=3
                """);
            foreach (var r in result.Rows.Take(3))
            {
                if (r[driver] is long id && Number(r[Index("samples")]) == 3 && Number(r[Index("avg_ms")]) is double ms &&
                    proof.Rows.Any(p => Equals(p[0], id) && Number(p[1]) is double pm && Math.Abs(pm - ms) <= .0001))
                {
                    facts["driver" + id] = en ? $"Driver {id}, best three valid laps average {Lap(ms)}."
                        : $"車手代號 {id}，最快三個有效圈平均 {Lap(ms)}。";
                    groundingTokens.Add(Lap(ms));
                }
            }
            if (facts.Count > 0)
                return BuildBundle(result, facts, extraAllowed, groundingTokens, en);
        }

        int lapNo = Origin("lap_no"), lapTime = Origin("lap_ms"), entry = Origin("entry_id");
        int turn = Origin("turn_id"), elapsed = Origin("elapsed_ms"), stamp = Origin("at_ms"), gap = Origin("gap_ms");

        // 3. Front-car corner loss (when not explicitly querying the car behind).
        bool asksBehindCorner = result.Sql?.Contains("is_class_behind", StringComparison.OrdinalIgnoreCase) == true;
        if (!asksBehindCorner && turn >= 0 && Index("loss_ms") >= 0 && Index("samples") >= 0)
        {
            var proof = await Proof("""
                SELECT m.turn_id,AVG(m.player_ms-m.rival_ms),COUNT(*) FROM v_matched_corners m
                JOIN v_cars_now c ON m.rival_id=c.entry_id WHERE c.is_class_ahead=1
                  AND m.comparable_lap_rank<=5 AND m.reliable=1
                GROUP BY m.turn_id HAVING COUNT(*)>=3 ORDER BY 2 DESC,1 LIMIT 1
                """);
            if (proof.Rows.Count == 1 && proof.Rows[0] is [string id, double loss, long n] &&
                result.Rows.Any(row => Equals(row[turn], id) && Number(row[Index("samples")]) == n &&
                    Number(row[Index("loss_ms")]) is double actualLoss && Math.Abs(actualLoss - loss) <= .001))
            {
                facts["corner_loss"] = loss <= 0
                    ? en ? "No confirmed corner advantage for the car ahead." : "未發現前車有明顯優勢的彎道。"
                    : en ? $"Biggest loss to the car ahead: {id}, {loss / 1000:0.000} seconds over {n} samples on average."
                        : $"前車在 {id} 優勢最大，{n} 次平均快 {loss / 1000:0.000} 秒。";
                if (loss > 0)
                {
                    requiredCornerId = id;
                    groundingTokens.Add(id);
                    groundingTokens.Add((loss / 1000).ToString("0.000", CultureInfo.InvariantCulture));
                }
                return BuildBundle(result, facts, extraAllowed, groundingTokens, en, requiredCornerId);
            }
            return SqlEvidenceBundle.Empty;
        }

        // 4. Individual corner/sector passes.
        if (turn >= 0 && elapsed >= 0 && lapNo >= 0 && entry >= 0)
        {
            foreach (var r in result.Rows.Take(3))
            {
                if (r[turn] is not string id || r[elapsed] is not long ms || r[entry] is not long car ||
                    r[lapNo] is not long lap || car != snapshot.PlayerCarIndex) continue;
                var proof = await Proof($"""
                    SELECT p.turn_id,p.elapsed_ms,'corner' FROM v_corners p JOIN v_laps l USING(entry_id,lap_no)
                    WHERE p.entry_id={car} AND p.lap_no={lap} AND l.valid=1
                    UNION ALL SELECT p.turn_id,p.elapsed_ms,'sector' FROM v_sectors p JOIN v_laps l USING(entry_id,lap_no)
                    WHERE p.entry_id={car} AND p.lap_no={lap} AND l.valid=1
                    """);
                var matches = proof.Rows.Where(p => Equals(p[0], id) && Equals(p[1], ms)).ToArray();
                if (matches.Length != 1) continue;
                string label = Equals(matches[0][2], "sector") ? (en ? "sector " : "賽段 ") : "";
                facts["pass" + facts.Count] = en ? $"Your lap {lap}, {label}{id}: {ms / 1000d:0.000} seconds."
                    : $"你第 {lap} 圈的{label}{id} 用時 {ms / 1000d:0.000} 秒。";
                groundingTokens.Add(id);
            }
        }

        // 5. Historical gap or weather points.
        if (stamp >= 0)
        {
            foreach (var r in result.Rows.Take(2))
            {
                if (r[stamp] is not long at || at > snapshot.Timestamp.ToUnixTimeMilliseconds()) continue;
                var ago = (snapshot.Timestamp.ToUnixTimeMilliseconds() - at) / 1000;
                if (entry >= 0 && gap >= 0 && r[entry] is long car && Number(r[gap]) is double ms)
                {
                    var proof = await Proof($"SELECT gap_ms,lap_difference,class_pos FROM v_gap_history WHERE entry_id={car} AND at_ms={at}");
                    if (proof.Rows.Count != 1 || Number(proof.Rows[0][0]) != ms ||
                        proof.Rows[0][1] is not 0L || proof.Rows[0][2] is not long pos || pos < 1 || ms == 0) continue;
                    facts["gap" + facts.Count] = en ? $"{ago} seconds ago, P{pos} was {Math.Abs(ms) / 1000:0.0} seconds {(ms > 0 ? "ahead" : "behind")}."
                        : $"{ago} 秒前，當時的 P{pos} {(ms > 0 ? "領先" : "落後")}你 {Math.Abs(ms) / 1000:0.0} 秒。";
                    extraAllowed.Add(MakeCountAllowed("seconds_ago", ago));
                    extraAllowed.Add(MakePositionAllowed("historical_pos", (int)pos));
                    groundingTokens.Add((Math.Abs(ms) / 1000).ToString("0.0", CultureInfo.InvariantCulture));
                }
                else if (Origin("track_c") >= 0 || Origin("air_c") >= 0)
                {
                    var field = Origin("track_c") >= 0 ? "track_c" : "air_c";
                    var proof = await Proof($"SELECT {field} FROM v_weather WHERE at_ms={at}");
                    var label = field == "track_c" ? (en ? "Track" : "賽道") : (en ? "Air" : "氣溫");
                    if (proof.Rows.Count == 1 && Number(r[Origin(field)]) is double c && Number(proof.Rows[0][0]) == c)
                    {
                        facts["temperature" + facts.Count] = en ? $"{label} {ago} seconds ago: {c:0.0} Celsius."
                            : $"{ago} 秒前，{label} {c:0.0} 度。";
                        extraAllowed.Add(MakeCountAllowed("seconds_ago", ago));
                        groundingTokens.Add(c.ToString("0.0", CultureInfo.InvariantCulture));
                    }
                }
            }
        }

        // 6. Player lap lists and lap selections (preserves strict window/time/owner integrity).
        int secondsCol = Array.FindIndex(result.Columns, name => name.ToLowerInvariant() is
            "lap_seconds" or "lap_s" or "lap_time_seconds" or "lap_time_s" or "lap_sec");
        if (lapNo >= 0 && (lapTime >= 0 || secondsCol >= 0) && turn < 0 && elapsed < 0)
        {
            if (result.Origins.Count(x => x == "entry_id") > 1 || result.Origins.Count(x => x == "lap_no") > 1 ||
                result.Origins.Count(x => x == "lap_ms") > 1 || entry < 0 && Index("entry_id") >= 0)
                throw new RadioEvidenceException("ambiguous_lap_columns");
            if (entry < 0 || result.Rows.All(row => Equals(row[entry], (long)snapshot.PlayerCarIndex)))
            {
                var (text, requestedWindowCount, lapTokens) = await PlayerLapsAsync(result, lapNo, lapTime, secondsCol, question, en, Proof);
                facts[result.Rows.Count == 1 ? "lap0" : "selected_laps"] = text;
                if (requestedWindowCount is int n)
                    extraAllowed.Add(MakeCountAllowed("requested_window_count", n));
                groundingTokens.AddRange(lapTokens);
                return BuildBundle(result, facts, extraAllowed, groundingTokens, en);
            }
            if (result.Rows.Any(row => row[entry] is not long id || id == snapshot.PlayerCarIndex))
                throw new RadioEvidenceException("mixed_lap_owners");
        }

        // 7. Opponent laps.
        if (facts.Count == 0 && lapNo >= 0 && lapTime >= 0)
        {
            foreach (var r in result.Rows.Take(3))
            {
                if (r[lapNo] is not long lap || r[lapTime] is not long ms) continue;
                long car = entry < 0 ? snapshot.PlayerCarIndex : r[entry] as long? ?? -1;
                var proof = await Proof($"SELECT lap_ms FROM v_laps WHERE entry_id={car} AND lap_no={lap} AND valid=1");
                if (proof.Rows.Count != 1 || !Equals(proof.Rows[0][0], ms)) continue;
                var rank = ClassFieldQueryService.BuildCompactField(snapshot).FirstOrDefault(o => o.CarIndex == car)?.ClassPosition;
                if (car != snapshot.PlayerCarIndex && rank is not > 0) continue;
                string who = car == snapshot.PlayerCarIndex ? (en ? "Your" : "你") : ($"P{rank}");
                facts["lap" + facts.Count] = en ? $"{who} lap {lap}: {Lap(ms)}." : $"{who}第 {lap} 圈，{Lap(ms)}。";
                if (rank is int pos) extraAllowed.Add(MakePositionAllowed("opponent_pos", pos));
                groundingTokens.Add(Lap(ms));
            }
        }

        // 8. Generic authorized SQLite query fallback (unlocks v_race_state, v_pit_stops, v_stints,
        // v_weather_now, v_cars_now, v_race_events, custom aggregates, etc. without hardcoded templates).
        if (facts.Count == 0)
        {
            // An empty/all-null aggregate (for example AVG over 0 matching valid laps) is absent evidence.
            if (IsNullOrZeroAggregate(result, samples))
                return SqlEvidenceBundle.Empty;

            var summary = BuildGenericSummary(result, en, groundingTokens);
            if (!string.IsNullOrWhiteSpace(summary))
                facts["sql_result"] = summary;
        }

        if (facts.Count == 0)
            return SqlEvidenceBundle.Empty;

        return BuildBundle(result, facts, extraAllowed, groundingTokens, en, requiredCornerId);
    }

    private static bool IsNullOrZeroAggregate(RaceQueryResult result, int? requestedSamples)
    {
        if (result.Rows.Count != 1) return false;
        var row = result.Rows[0];
        bool anyNonNull = false;
        bool hasNonCountColumn = false;
        bool allNonCountNull = true;
        for (int i = 0; i < result.Columns.Length; i++)
        {
            var col = result.Columns[i];
            var isCount = col.Equals("samples", StringComparison.OrdinalIgnoreCase) ||
                          col.Equals("count", StringComparison.OrdinalIgnoreCase) ||
                          col.StartsWith("count(", StringComparison.OrdinalIgnoreCase);
            if (row[i] is not null) anyNonNull = true;
            if (!isCount)
            {
                hasNonCountColumn = true;
                if (row[i] is not null) allNonCountNull = false;
            }
            else if (requestedSamples is int want && Number(row[i]) is double got && got != want)
            {
                return true;
            }
        }
        return !anyNonNull || (hasNonCountColumn && allNonCountNull);
    }

    private static string BuildGenericSummary(RaceQueryResult result, bool en, List<string> groundingTokens)
    {
        var rowSummaries = new List<string>();
        foreach (var row in result.Rows.Take(5))
        {
            var parts = new List<string>();
            for (int i = 0; i < result.Columns.Length; i++)
            {
                var value = row[i];
                if (value is null) continue;
                var name = result.Columns[i];
                var origin = i < result.Origins.Length ? result.Origins[i] : "";
                var formatted = FormatCellForSummary(name, origin, value, en);
                if (string.IsNullOrWhiteSpace(formatted)) continue;
                parts.Add($"{name}: {formatted}");
                if (value is string s && !string.IsNullOrWhiteSpace(s))
                    groundingTokens.Add(s);
                else if (Number(value) is not null)
                    groundingTokens.Add(formatted);
            }
            if (parts.Count > 0)
                rowSummaries.Add(string.Join(", ", parts));
        }
        if (rowSummaries.Count == 0) return "";
        return string.Join("; ", rowSummaries) + (en ? "." : "。");
    }

    private static string FormatCellForSummary(string colName, string origin, object value, bool en)
    {
        if (Number(value) is double num)
        {
            var key = string.IsNullOrEmpty(origin) ? colName : origin;
            if (IsLapTimeMsColumn(colName, origin) && num is > 10000 and < 3_600_000)
                return Lap(num);
            if (IsDurationSecondsColumn(colName, origin) && num is > 0 and < 604800)
                return DurationText.Format(num, en);
            if (IsMillisDeltaColumn(colName, origin))
                return $"{num / 1000.0:0.000}" + (en ? "s" : "秒");
            if (key.Equals("class_pos", StringComparison.OrdinalIgnoreCase))
                return $"P{(int)Math.Round(num)}";
            return num == Math.Truncate(num)
                ? ((long)num).ToString(CultureInfo.InvariantCulture)
                : num.ToString("0.###", CultureInfo.InvariantCulture);
        }
        return value.ToString() ?? "";
    }

    private static SqlEvidenceBundle BuildBundle(
        RaceQueryResult result,
        Dictionary<string, string> facts,
        List<AllowedNumber> extraAllowed,
        List<string> groundingTokens,
        bool en,
        string? requiredCornerId = null)
    {
        var allowed = new List<AllowedNumber>(extraAllowed);
        allowed.Add(MakeCountAllowed("sql_row_count", result.Rows.Count));

        var structured = new List<Dictionary<string, object?>>();
        foreach (var row in result.Rows.Take(15))
        {
            var item = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < result.Columns.Length; i++)
            {
                var col = result.Columns[i];
                var origin = i < result.Origins.Length ? result.Origins[i] : "";
                var val = row[i];
                // Never echo arbitrary synthetic string aliases into model context unless from a real column.
                if (val is string && string.IsNullOrEmpty(origin)) continue;
                item[col] = val;

                if (Number(val) is double num)
                {
                    AddAllowedNumbersForCell(allowed, col, origin, num);
                    if (IsLapTimeMsColumn(col, origin) && num is > 10000 and < 3_600_000)
                        item[col + "_formatted"] = Lap(num);
                    else if (IsDurationSecondsColumn(col, origin) && num is > 0 and < 604800)
                        item[col + "_formatted"] = DurationText.Format(num, en);
                    else if (IsMillisDeltaColumn(col, origin))
                        item[col + "_seconds"] = Math.Round(num / 1000.0, 3);
                }
            }
            if (item.Count > 0)
                structured.Add(item);
        }

        // Also extract allowed numbers from any remaining rows beyond the first 15.
        foreach (var row in result.Rows.Skip(15))
        {
            for (int i = 0; i < result.Columns.Length; i++)
            {
                if (Number(row[i]) is double num)
                    AddAllowedNumbersForCell(allowed, result.Columns[i], i < result.Origins.Length ? result.Origins[i] : "", num);
            }
        }

        return new(facts, structured, allowed, groundingTokens.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            !string.IsNullOrWhiteSpace(requiredCornerId), requiredCornerId);
    }

    private static void AddAllowedNumbersForCell(List<AllowedNumber> allowed, string colName, string origin, double num)
    {
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var abs = Math.Abs(num);

        if (num == Math.Truncate(num))
        {
            var intVal = (long)num;
            forms.Add(intVal.ToString(CultureInfo.InvariantCulture));
            if (intVal < 0) forms.Add(Math.Abs(intVal).ToString(CultureInfo.InvariantCulture));
            if (Math.Abs(intVal) <= 99) AddSmallWordForms(forms, (int)Math.Abs(intVal));
        }
        else
        {
            forms.Add(num.ToString("0.###", CultureInfo.InvariantCulture));
            forms.Add(num.ToString("0.00", CultureInfo.InvariantCulture));
            forms.Add(num.ToString("0.0", CultureInfo.InvariantCulture));
            if (num < 0)
            {
                forms.Add(abs.ToString("0.###", CultureInfo.InvariantCulture));
                forms.Add(abs.ToString("0.00", CultureInfo.InvariantCulture));
                forms.Add(abs.ToString("0.0", CultureInfo.InvariantCulture));
            }
        }

        if (IsLapTimeMsColumn(colName, origin) && num is > 10000 and < 3_600_000)
        {
            var lap = Lap(num);
            forms.Add(lap);
            var secs = num / 1000.0;
            var mins = (int)(secs / 60);
            var rem = secs % 60;
            forms.Add($"{mins} 分 {rem:00.000} 秒");
            forms.Add($"{mins} 分 {rem:00.0} 秒");
            forms.Add($"{mins}:{rem:00.0}");
            forms.Add(secs.ToString("0.000", CultureInfo.InvariantCulture));
            forms.Add(secs.ToString("0.00", CultureInfo.InvariantCulture));
            forms.Add(secs.ToString("0.0", CultureInfo.InvariantCulture));
        }
        else if (IsMillisDeltaColumn(colName, origin))
        {
            var secs = num / 1000.0;
            var absSecs = Math.Abs(secs);
            foreach (var v in new[] { secs, absSecs })
            {
                forms.Add(v.ToString("0.000", CultureInfo.InvariantCulture));
                forms.Add(v.ToString("0.00", CultureInfo.InvariantCulture));
                forms.Add(v.ToString("0.0", CultureInfo.InvariantCulture));
                if (Math.Abs(v - Math.Round(v)) < 0.0005)
                    forms.Add(((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture));
            }
            if (abs is > 10000 and < 3_600_000)
                forms.Add(Lap(abs));
        }
        else if (IsDurationSecondsColumn(colName, origin) && num is > 0 and < 604800)
        {
            foreach (var df in DurationText.AllowedForms(num))
                forms.Add(df);
        }
        else if (IsLapSecondsColumn(colName) && num is > 10 and < 3600)
        {
            forms.Add(Lap(num * 1000.0));
        }

        if (colName.Equals("class_pos", StringComparison.OrdinalIgnoreCase) ||
            origin.Equals("class_pos", StringComparison.OrdinalIgnoreCase))
        {
            var pos = (int)Math.Round(num);
            if (pos is >= 1 and <= 99)
            {
                forms.Add("P" + pos.ToString(CultureInfo.InvariantCulture));
                AddSmallWordForms(forms, pos);
            }
        }

        if (colName.Contains("pct", StringComparison.OrdinalIgnoreCase) ||
            origin.Contains("pct", StringComparison.OrdinalIgnoreCase))
        {
            forms.Add(num.ToString("0.0", CultureInfo.InvariantCulture) + "%");
            forms.Add(num.ToString("0.00", CultureInfo.InvariantCulture) + "%");
        }

        allowed.Add(new(colName, num, "sql", forms.FirstOrDefault() ?? num.ToString(CultureInfo.InvariantCulture),
            forms.OrderByDescending(x => x.Length).ToArray()));
    }

    private static bool IsLapTimeMsColumn(string colName, string origin)
    {
        var c = colName.ToLowerInvariant();
        var o = origin.ToLowerInvariant();
        return o is "lap_ms" or "last_lap_ms" or "best_lap_ms" ||
               c is "lap_ms" or "avg_ms" or "best_ms" or "worst_ms" or "last_lap_ms" or "best_lap_ms" or "min_lap_ms" or "max_lap_ms" or "avg_lap_ms";
    }

    private static bool IsLapSecondsColumn(string colName) =>
        colName.ToLowerInvariant() is "lap_seconds" or "lap_s" or "lap_time_seconds" or "lap_time_s" or "lap_sec";

    private static bool IsMillisDeltaColumn(string colName, string origin)
    {
        var c = colName.ToLowerInvariant();
        var o = origin.ToLowerInvariant();
        return c.EndsWith("_ms", StringComparison.Ordinal) || o.EndsWith("_ms", StringComparison.Ordinal);
    }

    private static bool IsDurationSecondsColumn(string colName, string origin)
    {
        var c = colName.ToLowerInvariant();
        var o = origin.ToLowerInvariant();
        return o == "remaining_s" || c is "remaining_s" or "time_remaining_s" or "time_remaining_seconds" or "remaining_seconds";
    }

    internal static AllowedNumber MakeCountAllowed(string id, long value)
    {
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            value.ToString(CultureInfo.InvariantCulture)
        };
        if (value is >= 0 and <= 99) AddSmallWordForms(forms, (int)value);
        return new(id, value, "count", value.ToString(CultureInfo.InvariantCulture),
            forms.OrderByDescending(x => x.Length).ToArray());
    }

    internal static AllowedNumber MakePositionAllowed(string id, int pos)
    {
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            pos.ToString(CultureInfo.InvariantCulture),
            "P" + pos.ToString(CultureInfo.InvariantCulture)
        };
        if (pos is >= 1 and <= 99) AddSmallWordForms(forms, pos);
        return new(id, pos, "position", "P" + pos.ToString(CultureInfo.InvariantCulture),
            forms.OrderByDescending(x => x.Length).ToArray());
    }

    private static void AddSmallWordForms(HashSet<string> forms, int value)
    {
        if (value is < 0 or > 99) return;
        const string digits = "零一二三四五六七八九";
        var zh = value < 10 ? digits[value].ToString() : (value < 20 ? "十" : digits[value / 10] + "十") +
            (value % 10 == 0 ? "" : digits[value % 10].ToString());
        forms.Add(zh);
        if (value == 2) { forms.Add("兩"); forms.Add("两"); }
        if (value >= 1)
        {
            forms.Add("第" + zh + "名");
            forms.Add("第" + zh + "位");
        }
        string[] underTwenty =
        [
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"
        ];
        if (value < underTwenty.Length) forms.Add(underTwenty[value]);
        else
        {
            string[] tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
            forms.Add(value % 10 == 0 ? tens[value / 10] : $"{tens[value / 10]} {underTwenty[value % 10]}");
        }
    }

    // Reject forged bare numeric literals in top-level SELECT projections (e.g., SELECT 123 AS avg_ms FROM v_laps).
    private static bool HasForgedConstantProjection(RaceQueryResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Sql)) return false;
        var stripped = Regex.Replace(result.Sql, @"--[^\r\n]*|/\*[\s\S]*?\*/|'(?:''|[^'])*'", " ");
        var selectBody = ExtractTopLevelSelectList(stripped);
        if (selectBody is null) return false;
        var items = SplitTopLevelCommas(selectBody);
        for (int i = 0; i < items.Count && i < result.Origins.Length; i++)
        {
            if (!string.IsNullOrEmpty(result.Origins[i])) continue;
            var expr = items[i].Trim();
            if (string.IsNullOrEmpty(expr) || expr == "*" || expr.EndsWith(".*", StringComparison.Ordinal)) continue;
            // Remove trailing alias (`AS foo` or bare trailing identifier after whitespace).
            expr = Regex.Replace(expr, @"\s+AS\s+[A-Za-z_]\w*\s*$", "", RegexOptions.IgnoreCase).Trim();
            if (Regex.IsMatch(expr, @"[\d)]\s+[A-Za-z_]\w*\s*$"))
                expr = Regex.Replace(expr, @"\s+[A-Za-z_]\w*\s*$", "").Trim();
            if (!Regex.IsMatch(expr, @"\d")) continue;
            // Check whether the expression references any column, aggregate function, or *.
            var withoutNumeric = Regex.Replace(expr, @"\b\d+(?:\.\d+)?\b", " ");
            if (!Regex.IsMatch(withoutNumeric, @"[A-Za-z_*]"))
                return true;
        }
        return false;
    }

    private static string? ExtractTopLevelSelectList(string sql)
    {
        int depth = 0;
        int selectEnd = -1;
        for (int i = 0; i < sql.Length; i++)
        {
            char c = sql[i];
            if (c == '(') { depth++; continue; }
            if (c == ')') { depth = Math.Max(0, depth - 1); continue; }
            if (depth != 0) continue;
            if (selectEnd < 0 && MatchWord(sql, i, "SELECT"))
            {
                selectEnd = i + 6;
                while (selectEnd < sql.Length && char.IsWhiteSpace(sql[selectEnd])) selectEnd++;
                if (MatchWord(sql, selectEnd, "DISTINCT")) selectEnd += 8;
                else if (MatchWord(sql, selectEnd, "ALL")) selectEnd += 3;
                i = selectEnd - 1;
                continue;
            }
            if (selectEnd >= 0 && (MatchWord(sql, i, "FROM") || MatchWord(sql, i, "UNION") || MatchWord(sql, i, "WHERE") || c == ';'))
                return sql[selectEnd..i];
        }
        return selectEnd >= 0 ? sql[selectEnd..] : null;
    }

    private static bool MatchWord(string text, int index, string word)
    {
        if (index + word.Length > text.Length) return false;
        if (index > 0 && (char.IsLetterOrDigit(text[index - 1]) || text[index - 1] == '_')) return false;
        if (index + word.Length < text.Length && (char.IsLetterOrDigit(text[index + word.Length]) || text[index + word.Length] == '_')) return false;
        return text.AsSpan(index, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> SplitTopLevelCommas(string text)
    {
        var result = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')') depth = Math.Max(0, depth - 1);
            else if (text[i] == ',' && depth == 0)
            {
                result.Add(text[start..i]);
                start = i + 1;
            }
        }
        result.Add(text[start..]);
        return result;
    }

    private static async Task<(string Text, int? RequestedWindowCount, List<string> Tokens)> PlayerLapsAsync(
        RaceQueryResult result,
        int lapNo,
        int ms,
        int seconds,
        string question,
        bool en,
        Func<string, Task<RaceQueryResult>> proof)
    {
        if (result.Rows.Count > 10) throw new RadioEvidenceException("lap_list_too_long");
        var laps = new HashSet<long>();
        foreach (var row in result.Rows)
            if (row[lapNo] is not long lap || lap < 0 || !laps.Add(lap))
                throw new RadioEvidenceException("missing_or_duplicate_lap");

        var validOnly = Regex.IsMatch(question, @"有效圈|有效的圈|\bvalid\s+laps?\b", RegexOptions.IgnoreCase);
        var validity = validOnly ? " AND valid=1" : "";
        var recent = Regex.Match(question,
            @"(?:最近|最後|最后)\s*(\d+|[一二两兩三四五六七八九十])\s*[個个]?\s*(?:已完成|有效)的?圈|\b(?:last|most recent)\s+(\d+)\s+(?:completed|valid)\s+laps?\b",
            RegexOptions.IgnoreCase);
        var asksSelection = Regex.IsMatch(question,
            @"最快|最慢|最佳|最差|哪一圈|哪圈|\b(?:fastest|quickest|best|slowest|worst|which)\b",
            RegexOptions.IgnoreCase);

        string window;
        int? requestedWindowCount = null;
        if (recent.Success)
        {
            var number = recent.Groups[1].Success ? recent.Groups[1].Value : recent.Groups[2].Value;
            if (!int.TryParse(number, out var count))
                count = "一二三四五六七八九十".IndexOf(number.Replace('兩', '二').Replace('两', '二'), StringComparison.Ordinal) + 1;
            requestedWindowCount = count;
            if (asksSelection)
            {
                if (laps.Count < 1 || laps.Count > count)
                    throw new RadioEvidenceException("lap_count_mismatch");
            }
            else if (count != laps.Count)
            {
                throw new RadioEvidenceException("lap_count_mismatch");
            }
            window = $"ORDER BY lap_no DESC LIMIT {count}";
        }
        else window = $"AND lap_no IN ({string.Join(",", laps)})";

        var source = await proof($"SELECT lap_no,lap_ms FROM v_player_laps WHERE completed=1{validity} {window}");
        var times = source.Rows.ToDictionary(r => (long)r[0]!, r => r[1] as long?);
        var answers = new List<string>();
        var tokens = new List<string>();
        foreach (var row in result.Rows)
        {
            var lap = (long)row[lapNo]!;
            if (!times.TryGetValue(lap, out var value) || value is not long actual || actual <= 0)
                throw new RadioEvidenceException("lap_not_in_requested_window");
            if (ms >= 0 && !Equals(row[ms], actual) ||
                seconds >= 0 && (Number(row[seconds]) is not double sec || !double.IsFinite(sec) ||
                    Math.Abs(sec * 1000 - actual) > .0001))
                throw new RadioEvidenceException("lap_time_mismatch");
            var formatted = Lap(actual);
            answers.Add(en ? $"lap {lap}: {formatted}" : $"第 {lap} 圈 {formatted}");
            tokens.Add(formatted);
        }
        var text = (en ? "Your laps: " : "你的圈速：") + string.Join(en ? ", " : "，", answers) + (en ? "." : "。");
        return (text, requestedWindowCount, tokens);
    }
}

internal sealed class RadioEvidenceException(string reason) : Exception(reason);
