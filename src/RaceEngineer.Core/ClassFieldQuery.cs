using System.Globalization;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public static class ClassFieldQueryService
{
    public static bool IsLapComparisonDirectionConsistent(string answer, ToolResult result)
    {
        if (result.ToolName != "query_class_cars" ||
            !result.Fields.TryGetValue("car_2_last_lap_delta_seconds", out var value) || value is null)
            return true;
        var delta = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        if (Math.Abs(delta) < .0001) return true;
        string Labels(int index)
        {
            var prefix = $"car_{index}_";
            var labels = new List<string>();
            if (result.Fields.GetValueOrDefault(prefix + "class_position") is { } position)
            {
                labels.Add("P" + Convert.ToInt32(position, CultureInfo.InvariantCulture));
                var allowed = AiRequestFactory.CreateAllowedNumbers(new("position", new Dictionary<string, object?>
                    { ["class_position"] = position }, [], result.Timestamp, 1, []));
                labels.AddRange(allowed.SelectMany(n => n.AcceptedForms).Where(f => f.StartsWith("第")));
            }
            if (result.Fields.GetValueOrDefault(prefix + "car_number") is { } number) labels.Add("#" + number);
            if (result.Fields.GetValueOrDefault(prefix + "driver_name") is string name) labels.Add(name);
            if (result.Fields.GetValueOrDefault(prefix + "is_player") is true) labels.AddRange(["you", "we", "你", "我們", "我们"]);
            return labels.Count == 0 ? "(?!)" : "(?:" + string.Join("|", labels.Select(Regex.Escape)) + ")(?![a-z0-9])";
        }
        var first = Labels(1); var second = Labels(2);
        var identity = $"(?:(?<first>{first})|(?<second>{second}))";
        var pattern = @"(?<![a-z0-9])" + identity + @"\s*(?:比\s*(?:" + first + "|" + second + @")\s*)?" +
            @"(?:(?:was|is|are|were|ran|runs|每圈|上一圈|單圈|单圈)\s*)*" +
            @"(?:\d+(?:\.\d+)?\s*(?:seconds?|secs?|秒)?\s*)?(?<direction>\bfaster\b|\bquicker\b|\bslower\b|快|慢)";
        foreach (Match claim in Regex.Matches(answer, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var claimsFaster = !Regex.IsMatch(claim.Groups["direction"].Value, "slower|慢", RegexOptions.IgnoreCase);
            var expectedFaster = claim.Groups["first"].Success ? delta > 0 : delta < 0;
            if (claimsFaster != expectedFaster) return false;
        }
        return true;
    }

    public static IReadOnlyList<string> AllowedMetrics { get; } =
        ["driver_name", "car_number", "class_position", "overall_position", "last_lap", "current_lap", "gap_to_player", "gap_between_selected_cars", "lap_difference", "pit_status", "tyre_compound"];

    // Narrow, explicit player-to-position gap requests, not ordinal lap/sector/stop questions.
    public static bool TryGetPlayerGapClassPosition(string question, out int position)
    {
        position = 0;
        var text = question.Trim().ToLowerInvariant();
        var match = Regex.Match(text,
            @"^我(?:們|们)?(?:現在|现在|目前)?(?:和|跟|與|与|離|离)(?:同組|同组|組別|组别)?(?:第\s*(?<position>\d{1,3}|[零〇一二兩两三四五六七八九十百]{1,4})\s*(?:名|位)?|p\s*(?<position>\d{1,3})|(?<leader>頭車|头车|領先車|领先车))(?:現在|现在|目前|的)?(?:相差|差距|差|距離|距离)(?:是|有)?(?:多少|幾多|几多|多遠|多远)[?？。.!！\s]*$",
            RegexOptions.CultureInvariant);
        if (!match.Success)
            match = Regex.Match(text,
                @"^(?:what(?:'s| is) (?:my|our) gap to |how far (?:am i|are we) (?:from|behind) )(?:the )?(?:(?:class )?(?<leader>leader)|p\s*(?<position>\d{1,3}))[?？.!\s]*$",
                RegexOptions.CultureInvariant);
        if (!match.Success)
            match = Regex.Match(text,
                @"^how many seconds (?:am i|are we) behind (?:the )?(?:(?:class )?(?<leader>leader)|p\s*(?<position>\d{1,3}))[?？.!\s]*$",
                RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        var parsed = match.Groups["leader"].Success ? 1 : ParsePosition(match.Groups["position"].Value);
        if (parsed is not > 0) return false;
        position = parsed.Value;
        return true;
    }

    public static ToolResult ExecutePlayerGap(int position, RaceSnapshot snapshot, DateTimeOffset now)
    {
        var target = BuildCompactField(snapshot).FirstOrDefault(car => car.ClassPosition == position);
        var result = Execute(new AiQueryPlan(EngineerIntent.ClassFieldQuery, null,
            target is null ? [] : [new(target.CarIndex, ["class_position", "gap_to_player", "lap_difference"])],
            null, .9, "local-explicit-player-gap"), snapshot, now);
        return result with { Fields = new Dictionary<string, object?>(result.Fields)
            { ["requested_class_position"] = position } };
    }

    public static IReadOnlyList<int> ExplicitClassPositions(string question)
    {
        var mentions = new List<(int Index, int Position)>();
        foreach (Match match in Regex.Matches(question, @"(?<![a-z0-9])p\s*(?<position>\d{1,3})(?!\d)|第\s*(?<position>\d{1,3}|[零〇一二兩两三四五六七八九十百]{1,4})\s*(?:名|位)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var suffix = question[(match.Index + match.Length)..].TrimStart();
            if (Regex.IsMatch(suffix, @"^(?:圈|個?彎|个?弯|次|台|輛|辆)")) continue;
            if (ParsePosition(match.Groups["position"].Value) is int position) mentions.Add((match.Index, position));
        }
        foreach (Match match in Regex.Matches(question, @"\b(?:class\s+)?leader\b|頭車|头车|領先車|领先车", RegexOptions.IgnoreCase))
            mentions.Add((match.Index, 1));
        return mentions.OrderBy(m => m.Index).Select(m => m.Position).Distinct().Take(3).ToArray();
    }

    public static bool TryGetPairGapClassPositions(string question, out IReadOnlyList<int> positions)
    {
        positions = [];
        var text = question.Trim().ToLowerInvariant();
        if (!ContainsAny(text, "gap", "difference", "how far apart", "差距", "相差", "差多少", "差幾多", "差几多", "距離", "距离"))
            return false;

        var mentions = new List<(int Index, int Position)>();
        foreach (Match match in Regex.Matches(text, @"(?<![a-z0-9])p\s*(?<position>\d{1,3})(?!\d)", RegexOptions.CultureInvariant))
            if (int.TryParse(match.Groups["position"].Value, out var position) && position > 0)
                mentions.Add((match.Index, position));
        foreach (Match match in Regex.Matches(text, @"第\s*(?<position>\d{1,3}|[零〇一二兩两三四五六七八九十百]{1,4})\s*(?:名|位)?", RegexOptions.CultureInvariant))
            if (ParsePosition(match.Groups["position"].Value) is int position)
                mentions.Add((match.Index, position));
        foreach (Match match in Regex.Matches(text, @"\b(?<position>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)\b", RegexOptions.CultureInvariant))
            if (EnglishPosition(match.Groups["position"].Value) is int position)
                mentions.Add((match.Index, position));

        var resolved = mentions.OrderBy(item => item.Index).Select(item => item.Position).Distinct().Take(3).ToArray();
        if (resolved.Length != 2) return false;
        positions = resolved;
        return true;
    }

    public static IReadOnlyList<AiClassCar> BuildCompactField(RaceSnapshot snapshot)
    {
        var cars = new List<AiClassCar>
        {
            new(snapshot.PlayerCarIndex, true, null, null, snapshot.OverallPosition, snapshot.ClassPosition,
                snapshot.Lap, 0, 0, ValidLap(snapshot.LastLapSeconds), snapshot.OnPitRoad,
                snapshot.PlayerClassName, TyrePresentation.Category(snapshot.CurrentTireCompoundType))
        };
        cars.AddRange(snapshot.Opponents
            .Where(opponent => SameClass(snapshot, opponent))
            .Select(opponent => new AiClassCar(
                opponent.CarIndex, false, opponent.CarNumber, opponent.DriverName, opponent.Position,
                opponent.ClassPosition, opponent.Lap, opponent.LapDifference,
                opponent.GapSeconds, ValidLap(opponent.LastLapSeconds), opponent.OnPitRoad,
                opponent.ClassName, TyrePresentation.Category(opponent.TireCompoundType))));
        return cars
            .GroupBy(car => car.CarIndex)
            .Select(group => group.First())
            .OrderBy(car => car.ClassPosition ?? int.MaxValue)
            .ThenBy(car => car.CarIndex)
            .ToArray();
    }

    public static ToolResult Execute(AiQueryPlan plan, RaceSnapshot snapshot, DateTimeOffset? now = null)
    {
        var age = (now ?? DateTimeOffset.UtcNow) - snapshot.Timestamp;
        if (age < snapshot.DataAge) age = snapshot.DataAge;
        if (age > TimeSpan.FromMilliseconds(500))
            return Result(new Dictionary<string, object?>
            {
                ["telemetry_stale"] = true,
                ["selected_count"] = 0
            }, snapshot, 0, ["Telemetry became stale while the model query was running; precise class-field data was not spoken."]);

        var field = BuildCompactField(snapshot);
        var selections = plan.UsedCars
            .GroupBy(selection => selection.CarIndex)
            .Select(group => new AiCarFactSelection(
                group.Key,
                group.SelectMany(selection => selection.Metrics)
                    .Select(metric => Normalize(metric, AllowedMetrics, ""))
                    .Where(metric => metric.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()))
            .Take(3)
            .Select(selection => selection.Metrics.Count == 0
                ? selection with { Metrics = ["class_position", "last_lap"] }
                : selection)
            .ToArray();
        var selected = selections
            .Select(selection => (Selection: selection, Car: field.FirstOrDefault(car => car.CarIndex == selection.CarIndex)))
            .Where(item => item.Car is not null)
            .Select(item => (item.Selection, Car: item.Car!))
            .ToArray();
        var metrics = selected.SelectMany(item => item.Selection.Metrics)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (selected.Length == 0)
            return Result(new Dictionary<string, object?>
            {
                ["requested_metrics"] = metrics,
                ["telemetry_stale"] = false,
                ["selected_count"] = 0
            }, snapshot, 0, ["The model did not select a valid same-class car."]);

        var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["requested_metrics"] = metrics,
            ["telemetry_stale"] = false,
            ["selected_count"] = selected.Length
        };
        for (var index = 0; index < selected.Length; index++)
        {
            var prefix = $"car_{index + 1}_";
            var selection = selected[index].Selection;
            var car = selected[index].Car;
            fields[prefix + "index"] = car.CarIndex;
            fields[prefix + "is_player"] = car.IsPlayer;
            fields[prefix + "requested_metrics"] = selection.Metrics;
            AddRequestedFields(fields, prefix, car, selection.Metrics);
        }
        if (selected.Length == 2 && selected.All(item => item.Selection.Metrics.Contains("last_lap", StringComparer.OrdinalIgnoreCase)) &&
            selected[0].Car.LastLapSeconds is double first && selected[1].Car.LastLapSeconds is double second)
            fields["car_2_last_lap_delta_seconds"] = second - first;
        if (selected.Length == 2 && metrics.Contains("gap_between_selected_cars", StringComparer.OrdinalIgnoreCase))
        {
            if (selected[0].Car.LapDifferenceToPlayer != selected[1].Car.LapDifferenceToPlayer)
                fields["pair_gap_unavailable_reason"] = "different_laps";
            else if (selected[0].Car.GapToPlayerSeconds is double firstGap && selected[1].Car.GapToPlayerSeconds is double secondGap)
            {
                var signedGap = secondGap - firstGap;
                fields["car_2_gap_to_car_1_seconds"] = signedGap;
                fields["gap_between_selected_cars_seconds"] = Math.Abs(signedGap);
            }
            else
                fields["pair_gap_unavailable_reason"] = "missing_gap";
        }
        else if (selected.Length == 2 && selected.All(item => item.Selection.Metrics.Contains("gap_to_player", StringComparer.OrdinalIgnoreCase)) &&
                 selected[0].Car.GapToPlayerSeconds is double firstGap && selected[1].Car.GapToPlayerSeconds is double secondGap)
            fields["car_2_gap_to_car_1_seconds"] = secondGap - firstGap;

        return Result(fields, snapshot, Math.Clamp(plan.Confidence, .45, .9), []);
    }

    public static string Format(AiToolResult result, string language)
    {
        if (Bool(result, "telemetry_stale"))
            return language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? "Telemetry is stale. I can't give a reliable live comparison."
                : "遙測資料已過期，現在不能提供可靠的即時比較。";
        var count = Int(result, "selected_count") ?? 0;
        if (Int(result, "requested_class_position") is int requestedPosition)
        {
            var en = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
            if (count == 0)
                return en ? $"Current data for class P{requestedPosition} is unavailable, so I can't confirm your gap."
                          : $"目前缺少組別 P{requestedPosition} 的資料，無法確認與你的差距。";
            if (Bool(result, "car_1_is_player"))
                return en ? $"You are class P{requestedPosition}." : $"你目前就是組別 P{requestedPosition}。";
            if (Int(result, "car_1_lap_difference") is int lapDifference && lapDifference != 0)
                return en ? $"P{requestedPosition} is {Math.Abs(lapDifference)} laps {(lapDifference > 0 ? "ahead of" : "behind")} you."
                          : $"P{requestedPosition} {(lapDifference > 0 ? "領先" : "落後")}你 {Math.Abs(lapDifference)} 圈。";
            if (Double(result, "car_1_gap_to_player_seconds") is not double gap)
                return en ? $"Your live gap to P{requestedPosition} is unavailable."
                          : $"目前無法取得你與 P{requestedPosition} 的即時差距。";
            return en ? $"P{requestedPosition} is {Math.Abs(gap):0.0} seconds {(gap >= 0 ? "ahead of" : "behind")} you."
                      : $"P{requestedPosition} {(gap >= 0 ? "領先" : "落後")}你 {Math.Abs(gap):0.0} 秒。";
        }
        if (count == 0)
            return language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? "I couldn't match a valid same-class car."
                : "未能找到有效的同組車輛。";

        var metrics = Strings(result, "requested_metrics");
        var english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        if (metrics.Contains("gap_between_selected_cars") && count != 2)
            return english ? "I couldn't identify exactly two cars for the gap comparison."
                           : "未能確認要比較的兩輛車，暫時無法提供差距。";
        if (count == 2 && metrics.Contains("gap_between_selected_cars"))
        {
            var reference = CarLabel(result, 1, english, Strings(result, "car_1_requested_metrics"));
            var target = CarLabel(result, 2, english, Strings(result, "car_2_requested_metrics"));
            if (Double(result, "car_2_gap_to_car_1_seconds") is not double relativeGap)
                return Text(result, "pair_gap_unavailable_reason") == "different_laps"
                    ? english ? $"{reference} and {target} are not on the same lap, so their live gap is unavailable."
                              : $"{reference} 和 {target} 不在同一圈，暫時無法提供即時差距。"
                    : english ? $"The live gap between {reference} and {target} is unavailable."
                              : $"目前無法取得 {reference} 和 {target} 的即時差距。";
            if (Math.Abs(relativeGap) < .0001)
                return english ? $"{target} is level with {reference}." : $"{target} 與 {reference} 差距相同。";
            var targetAhead = relativeGap > 0;
            return english
                ? $"{target} is {Math.Abs(relativeGap):0.0} seconds {(targetAhead ? "ahead of" : "behind")} {reference}."
                : $"{target} 比 {reference} {(targetAhead ? "領先" : "落後")} {Math.Abs(relativeGap):0.0} 秒。";
        }
        if (count == 2 && metrics.Contains("gap_to_player") &&
            Double(result, "car_2_gap_to_car_1_seconds") is double legacyRelativeGap)
        {
            var reference = CarLabel(result, 1, english, Strings(result, "car_1_requested_metrics"));
            var target = CarLabel(result, 2, english, Strings(result, "car_2_requested_metrics"));
            if (Math.Abs(legacyRelativeGap) < .0001)
                return english ? $"{target} is level with {reference}." : $"{target} 與 {reference} 差距相同。";
            var targetAhead = legacyRelativeGap > 0;
            return english
                ? $"{target} is {Math.Abs(legacyRelativeGap):0.0} seconds {(targetAhead ? "ahead of" : "behind")} {reference}."
                : $"{target} 比 {reference} {(targetAhead ? "領先" : "落後")} {Math.Abs(legacyRelativeGap):0.0} 秒。";
        }
        if (count == 2 && metrics.Contains("last_lap"))
        {
            var first = CarLabel(result, 1, english, Strings(result, "car_1_requested_metrics"));
            var second = CarLabel(result, 2, english, Strings(result, "car_2_requested_metrics"));
            var firstLap = Double(result, "car_1_last_lap_seconds");
            var secondLap = Double(result, "car_2_last_lap_seconds");
            var delta = Double(result, "car_2_last_lap_delta_seconds");
            if (firstLap is null || secondLap is null || delta is null)
                return english ? $"No valid last-lap comparison for {first} and {second}." : $"{first} 和 {second} 沒有有效的上一圈可供比較。";
            var faster = delta < 0 ? second : first;
            return english
                ? $"{first} {Lap(firstLap.Value)}, {second} {Lap(secondLap.Value)}. {faster} was {Math.Abs(delta.Value):0.000} seconds faster."
                : $"{first} {Lap(firstLap.Value)}，{second} {Lap(secondLap.Value)}。{faster} 快 {Math.Abs(delta.Value):0.000} 秒。";
        }

        return FormatSingle(result, 1, metrics, english);
    }

    private static string FormatSingle(AiToolResult result, int index, IReadOnlySet<string> metrics, bool english)
    {
        var prefix = $"car_{index}_";
        var carMetrics = Strings(result, prefix + "requested_metrics");
        var label = CarLabel(result, index, english, carMetrics.Count > 0 ? carMetrics : metrics);
        var parts = new List<string>();
        if (metrics.Contains("current_lap"))
            parts.Add(Int(result, prefix + "current_lap") is int currentLap
                ? english ? $"on lap {currentLap}" : $"正在第 {currentLap} 圈"
                : english ? "current lap unavailable" : "目前圈數尚未取得");
        if (metrics.Contains("class_position") && Int(result, prefix + "class_position") is int position && label != $"P{position}")
            parts.Add(english ? $"class P{position}" : $"組別第 {position}");
        if (metrics.Contains("overall_position") && Int(result, prefix + "overall_position") is int overall)
            parts.Add(english ? $"overall P{overall}" : $"全場第 {overall}");
        if (metrics.Contains("last_lap") && Double(result, prefix + "last_lap_seconds") is double lap)
            parts.Add(english ? $"last lap {Lap(lap)}" : $"上一圈 {Lap(lap)}");
        else if (metrics.Contains("last_lap"))
            parts.Add(english ? "last lap time unavailable" : "上一圈圈速尚未取得");
        if (metrics.Contains("gap_to_player") && Double(result, prefix + "gap_to_player_seconds") is double gap && Math.Abs(gap) > .0001)
            parts.Add(english ? $"{Math.Abs(gap):0.0} seconds {(gap > 0 ? "ahead" : "behind")}" : $"{(gap > 0 ? "領先" : "落後")}你 {Math.Abs(gap):0.0} 秒");
        if (metrics.Contains("lap_difference") && Int(result, prefix + "lap_difference") is int lapDifference && lapDifference != 0)
            parts.Add(english ? $"{Math.Abs(lapDifference)} laps {(lapDifference > 0 ? "ahead" : "behind")}" : $"{(lapDifference > 0 ? "領先" : "落後")} {Math.Abs(lapDifference)} 圈");
        if (metrics.Contains("pit_status") && Bool(result, prefix + "on_pit_road"))
            parts.Add(english ? "on pit road" : "正在維修區");
        if (metrics.Contains("tyre_compound") && Text(result, prefix + "tyre_compound") is string tyre)
            parts.Add(english ? $"on {tyre} tyres" : $"使用{TyrePresentation.Chinese(tyre)}");
        if (parts.Count == 0) parts.Add(english ? "data available" : "資料已找到");
        return label + (english ? ", " : "，") + string.Join(english ? ", " : "，", parts) + (english ? "." : "。");
    }

    private static void AddRequestedFields(
        IDictionary<string, object?> fields,
        string prefix,
        AiClassCar car,
        IReadOnlyList<string> metrics)
    {
        foreach (var metric in metrics)
            switch (metric)
            {
                case "driver_name": fields[prefix + "driver_name"] = car.DriverName; break;
                case "car_number": fields[prefix + "car_number"] = car.CarNumber; break;
                case "class_position": fields[prefix + "class_position"] = car.ClassPosition; break;
                case "overall_position": fields[prefix + "overall_position"] = car.OverallPosition; break;
                case "last_lap": fields[prefix + "last_lap_seconds"] = car.LastLapSeconds; break;
                case "current_lap": fields[prefix + "current_lap"] = car.Lap > 0 ? car.Lap : (int?)null; break;
                case "gap_to_player": fields[prefix + "gap_to_player_seconds"] = car.GapToPlayerSeconds; break;
                case "lap_difference": fields[prefix + "lap_difference"] = car.LapDifferenceToPlayer; break;
                case "pit_status": fields[prefix + "on_pit_road"] = car.OnPitRoad; break;
                case "tyre_compound": fields[prefix + "tyre_compound"] = car.TyreCompoundType; break;
            }
    }

    private static bool SameClass(RaceSnapshot snapshot, OpponentSnapshot opponent)
    {
        if (snapshot.PlayerClassId is int playerClass && opponent.ClassId is int opponentClass) return playerClass == opponentClass;
        var playerKnown = Known(snapshot.PlayerClassName);
        var opponentKnown = Known(opponent.ClassName);
        if (playerKnown && opponentKnown) return snapshot.PlayerClassName.Equals(opponent.ClassName, StringComparison.OrdinalIgnoreCase);
        return !playerKnown;
    }

    private static bool Known(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    private static bool ContainsAny(string value, params string[] candidates) => candidates.Any(value.Contains);
    private static int? EnglishPosition(string value) => value switch
    {
        "first" => 1, "second" => 2, "third" => 3, "fourth" => 4, "fifth" => 5,
        "sixth" => 6, "seventh" => 7, "eighth" => 8, "ninth" => 9, "tenth" => 10, _ => null
    };
    private static int? ParsePosition(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var arabic))
            return arabic > 0 ? arabic : null;
        static int Digit(char c) => c switch
        {
            '零' or '〇' => 0, '一' => 1, '二' or '兩' or '两' => 2, '三' => 3, '四' => 4,
            '五' => 5, '六' => 6, '七' => 7, '八' => 8, '九' => 9, _ => -1
        };
        var total = 0;
        var hundred = value.IndexOf('百');
        if (hundred >= 0)
        {
            var multiplier = hundred == 0 ? 1 : Digit(value[hundred - 1]);
            if (multiplier < 1) return null;
            total = multiplier * 100;
            value = value[(hundred + 1)..];
        }
        var ten = value.IndexOf('十');
        if (ten >= 0)
        {
            var multiplier = ten == 0 ? 1 : Digit(value[ten - 1]);
            if (multiplier < 1) return null;
            total += multiplier * 10;
            value = value[(ten + 1)..];
        }
        if (value.Length > 0)
        {
            var digit = Digit(value[^1]);
            if (digit < 0) return null;
            total += digit;
        }
        return total > 0 ? total : null;
    }
    private static double? ValidLap(double? value) => value is > 30 and < 1200 ? value : null;
    private static string Normalize(string? value, IReadOnlyList<string> allowed, string fallback) =>
        allowed.FirstOrDefault(item => item.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? fallback;
    private static ToolResult Result(IReadOnlyDictionary<string, object?> fields, RaceSnapshot snapshot, double confidence, IReadOnlyList<string> warnings) =>
        new("query_class_cars", fields, [], snapshot.Timestamp, confidence, warnings);
    private static string Lap(double seconds) => $"{(int)(seconds / 60)}:{seconds % 60:00.000}";
    private static string CarLabel(AiToolResult result, int index, bool english, IReadOnlySet<string> metrics)
    {
        var prefix = $"car_{index}_";
        if (Bool(result, prefix + "is_player")) return english ? "you" : "你";
        if (metrics.Contains("driver_name") && Text(result, prefix + "driver_name") is string requestedDriver) return requestedDriver;
        if (metrics.Contains("car_number") && Text(result, prefix + "car_number") is string requestedNumber) return $"#{requestedNumber}";
        if (metrics.Contains("class_position") && Int(result, prefix + "class_position") is int requestedPosition) return $"P{requestedPosition}";
        return Int(result, prefix + "class_position") is int position ? $"P{position}"
            : Text(result, prefix + "car_number") is string number ? $"#{number}"
            : Text(result, prefix + "driver_name") is string driver ? driver
            : english ? "selected car" : "所選車輛";
    }
    private static string? Text(AiToolResult result, string key) => result.Fields.TryGetValue(key, out var value) ? value?.ToString() : null;
    private static double? Double(AiToolResult result, string key) => result.Fields.TryGetValue(key, out var value) && value is not null ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null;
    private static int? Int(AiToolResult result, string key) => Double(result, key) is double value ? (int)value : null;
    private static bool Bool(AiToolResult result, string key) => result.Fields.TryGetValue(key, out var value) && value is true;
    private static IReadOnlySet<string> Strings(AiToolResult result, string key) =>
        result.Fields.TryGetValue(key, out var value) && value is IEnumerable<string> strings
            ? strings.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
