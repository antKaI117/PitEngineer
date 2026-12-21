using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>Request scope and explicit dimensions, never telemetry calculations.</summary>
public static class QueryToolScope
{
    private static bool Has(string text, string pattern) => Regex.IsMatch(text, pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static AiQueryPlan NormalizeSelection(AiQueryPlan plan, IReadOnlyDictionary<string, AiToolResult> available)
    {
        // Accept only exact request keys or a unique ToolName already supplied in
        // this request. Never guess aliases, expand authority or resolve ambiguity.
        string Resolve(string supplied)
        {
            var key = available.Keys.FirstOrDefault(k => k.Equals(supplied, StringComparison.OrdinalIgnoreCase));
            if (key is not null) return key;
            var matches = available.Where(p => p.Value.ToolName.Equals(supplied, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0].Key : supplied;
        }
        return plan with { SelectedTools = plan.SelectedTools?.Select(Resolve).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
    }

    public static string CurrentTopicQuestion(string question) => Regex.Replace(question.Trim(),
        @"^(?:(?:forget|leave|never mind)\b[^.!?,]*[.!?,]\s*|(?:算了|先不[問问]他了|先不管他了)[，,。\s]*)", "",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlySet<string> ExplicitTools(string question)
    {
        var q = CurrentTopicQuestion(question).ToLowerInvariant();
        var tools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tyrePace = Has(q, @"(?:乾胎|干胎|雨胎|dry|wet|slick|wets).*(?:圈速|每圈|快多少|慢多少|差|pace|per lap|lap.time|quicker|faster|crossover)|(?:比較|比较|compare).*(?:胎|tyre|tire)");
        var tyreSwitch = Has(q, @"(?:最先|第一[台輛辆]|first).*(?:換|换|switch|chang)|(?:switch|chang).*(?:tyre|tire).*(?:pace|after)|換完|换完");
        if (tyreSwitch) tools.Add("tyre_switch");
        else if (tyrePace) tools.Add("tyre_pace");
        else if (Has(q, @"(?:胎|tyre|tire|slick|wets).*(?:合適|合适|適合|适合|該|该|should|suitab|appropriate|recommend)|(?:應該|应该|該|该|should|need).*(?:胎|tyre|tire|wets)|乾胎還是雨胎|干胎还是雨胎")) tools.Add("tyres");

        // A tyre compound is not an independent weather question.
        var weatherText = Regex.Replace(q, @"雨胎|濕胎|湿胎|乾胎|干胎|(?:wet|rain|dry)\s+(?:tyres?|tires?)", "tyres");
        if (Has(weatherText, @"weather|raining|rainfall|wetness|track.temperature|air.temperature|rain.*(?:fall|stop|still)|(?:is|has).*rain|天氣|天气|雨勢|雨势|下雨|雨.*(?:還|还|停|下)|賽道.*(?:乾|干|濕|湿|溫|温|狀況|情況)|赛道.*(?:干|湿|温|状况|情况)|路面|氣溫|气温")) tools.Add("weather");
        if (!tyrePace && !tyreSwitch && Has(q, @"tyre situation|tire situation|tyre status|tire status|輪胎狀況|轮胎状况")) tools.Add("tyres");
        if (Has(q, @"\bwind\b|headwind|tailwind|crosswind|風速|风速|風向|风向|逆風|逆风|順風|顺风|側風|侧风|風力|风力")) tools.Add("wind");
        if (VehicleSettingsReader.IsBrakeBiasQuestion(q)) tools.Add("brake_bias");
        if (VehicleSettingsReader.IsRearWingQuestion(q)) tools.Add("rear_wing");
        if (TopSpeedQuery.IsQuestion(q)) tools.Add("top_speed");
        if (IncidentQuery.IsQuestion(q)) tools.Add("incident_status");
        if (Has(q, @"repair|damage|維修|维修|損傷|损伤|受損|受损")) tools.Add("repairs");
        if (Has(q, @"(?:current|present|immediate).*(?:race )?situation|situation report|目前.*(?:局勢|局势|賽況|赛况)|現在什麼情況|现在什么情况|當前局勢|当前局势")) tools.Add("situation_report");
        var ahead = Has(q, @"car ahead|car in front|front car|前車|前车|前面那|前面的車|前面的车");
        var behind = Has(q, @"car behind|rear car|behind me|後車|后车|後面那|后面那|鏡子|镜子|mirrors");
        var corner = Has(q, @"corner|\bturn(?:s|ing)?\b|彎|弯");
        var comparison = Has(q, @"faster|slower|quicker|gain|losing|catch|closing|pace.difference|快|慢|追|賺|赚|輸|输|配速.*差");
        if (corner && (ahead || behind)) tools.Add(behind ? "corners_behind" : "corners_ahead");
        else
        {
            if (comparison && (ahead || behind)) tools.Add(behind ? "relative_pace_behind" : "relative_pace_ahead");
            if (Has(q, @"gap|distance|how far|幾秒|几秒|距離|距离|差距|多遠|多远") && !Has(q, @"pace.difference|配速.*差") && (ahead || behind))
                tools.Add(behind ? "car_behind" : "car_ahead");
        }
        if (Has(q, @"pit window|進站窗口|进站窗口|入站窗口")) tools.Add("pit_window");
        if (Has(q, @"(?:剩|還|还|目前|現在|现在).*(?:油|公升)|(?:油|油箱).*(?:剩|還|还|幾圈|几圈|多少|撐|撑)|fuel.*(?:left|remain|burn|range)|how much fuel|litres.*tank|liters.*tank")) tools.Add("fuel");
        if (Has(q, @"(?:補|补|加|入).*(?:油|公升|升)|refuel|(?:add|take).*(?:fuel|litres|liters)|fuel amount.*stop"))
        { tools.Remove("fuel"); tools.Add("refuel_amount"); }
        return tools;
    }

    public static IReadOnlySet<EngineerIntent>? CandidateIntents(string question, IntentDecision decision)
    {
        var ranked = decision.SemanticCandidates.Where(c => double.IsFinite(c.Score) && c.Score >= .75)
            .OrderByDescending(c => c.Score).ToArray();
        if (ranked.Length == 0) return null; // No reliable scope: retain the catalogue fallback.
        var candidates = ranked.Where(c => ranked[0].Score - c.Score <= .08).Take(3).Select(c => c.Intent).ToList();
        if (decision.Intent != EngineerIntent.Unknown) candidates.Add(decision.Intent);
        var intents = new HashSet<EngineerIntent>();
        foreach (var intent in candidates)
            foreach (var related in Family(intent)) intents.Add(related);
        foreach (var key in ExplicitTools(question))
            if (IntentForKey(key) is { } intent)
                foreach (var related in Family(intent)) intents.Add(related);
        return intents.Count == 0 ? null : intents;
    }

    public static EngineerIntent? IntentForKey(string key) => key switch
    {
        "fuel" => EngineerIntent.FuelStatus, "refuel_amount" => EngineerIntent.RefuelAmount,
        "pit_window" => EngineerIntent.PitWindow, "weather" => EngineerIntent.Weather,
        "wind" => EngineerIntent.Wind, "tyres" => EngineerIntent.TyreRecommendation,
        "tyre_pace" => EngineerIntent.TyrePaceComparison, "tyre_switch" => EngineerIntent.TyreSwitchPace,
        "car_ahead" => EngineerIntent.CarAhead, "car_behind" => EngineerIntent.CarBehind,
        "relative_pace_ahead" => EngineerIntent.RelativePaceAhead, "relative_pace_behind" => EngineerIntent.RelativePaceBehind,
        "corners_ahead" => EngineerIntent.CornersAhead, "corners_behind" => EngineerIntent.CornersBehind,
        "brake_bias" => EngineerIntent.BrakeBias, "rear_wing" => EngineerIntent.RearWing, "repairs" => EngineerIntent.Repairs,
        "situation_report" => EngineerIntent.SituationReport, "top_speed" => EngineerIntent.TopSpeed,
        "incident_status" => EngineerIntent.IncidentStatus,
        _ => null
    };

    private static IReadOnlyList<EngineerIntent> Family(EngineerIntent intent) => intent switch
    {
        EngineerIntent.FuelStatus or EngineerIntent.RefuelAmount or EngineerIntent.CanFinish or EngineerIntent.CanStayOut or
            EngineerIntent.ShouldPit or EngineerIntent.PitWindow or EngineerIntent.BoxNow =>
            [EngineerIntent.FuelStatus, EngineerIntent.RefuelAmount, EngineerIntent.CanFinish, EngineerIntent.CanStayOut,
             EngineerIntent.ShouldPit, EngineerIntent.PitWindow, EngineerIntent.BoxNow],
        EngineerIntent.CarAhead or EngineerIntent.CarBehind or EngineerIntent.RelativePaceAhead or EngineerIntent.RelativePaceBehind or
            EngineerIntent.CornersAhead or EngineerIntent.CornersBehind =>
            [EngineerIntent.CarAhead, EngineerIntent.CarBehind, EngineerIntent.RelativePaceAhead, EngineerIntent.RelativePaceBehind,
             EngineerIntent.CornersAhead, EngineerIntent.CornersBehind],
        EngineerIntent.Weather or EngineerIntent.TrackState or EngineerIntent.TyreRecommendation or
            EngineerIntent.TyrePaceComparison or EngineerIntent.TyreSwitchPace =>
            [EngineerIntent.Weather, EngineerIntent.TyreRecommendation, EngineerIntent.TyrePaceComparison, EngineerIntent.TyreSwitchPace],
        EngineerIntent.PaceTarget or EngineerIntent.LapDelta => [EngineerIntent.PaceTarget, EngineerIntent.LapDelta],
        EngineerIntent.Repairs or EngineerIntent.Damage => [EngineerIntent.Repairs, EngineerIntent.Damage],
        EngineerIntent.SessionRemaining or EngineerIntent.StintStatus or EngineerIntent.SessionStatus =>
            [EngineerIntent.SessionRemaining, EngineerIntent.StintStatus, EngineerIntent.SessionStatus,
             EngineerIntent.FuelStatus, EngineerIntent.SessionDebrief],
        EngineerIntent.SituationReport or EngineerIntent.SessionDebrief => [EngineerIntent.SituationReport, EngineerIntent.SessionDebrief],
        _ => [intent]
    };
}
