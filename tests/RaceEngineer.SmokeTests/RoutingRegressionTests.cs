using RaceEngineer.Application;
using RaceEngineer.Core;

internal static class RoutingRegressionTests
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    public static async Task RunAsync()
    {
        var validator = new AiNumberValidator();
        var lap = AiRequestFactory.CreateAllowedNumbers(new("test", new Dictionary<string, object?>
            { ["last_lap_seconds"] = 96.05 }, [], DateTimeOffset.UtcNow, 1, []));
        foreach (var text in new[] { "前車圈速是1:36.050。", "前車圈速是 1:36.050。", "Last lap 1:36.050.", "圈速1分36.050秒。" })
            Check(validator.Validate(text, lap).IsValid, "Grounded bilingual lap was rejected: " + text);
        foreach (var text in new[] { "前車圈速是1:36.051。", "Last lap 1:36.051.", "圈速96.05秒。" })
            Check(!validator.Validate(text, lap).IsValid, "Unsupported/total-seconds lap passed: " + text);
        var fuel = AiRequestFactory.CreateAllowedNumbers(new("test", new Dictionary<string, object?>
            { ["fuel_liters"] = 28.2 }, [], DateTimeOffset.UtcNow, 1, []));
        Check(validator.Validate("剩餘燃油為28.2公升。", fuel).IsValid, "Chinese fuel quantity was rejected");
        foreach (var text in new[] { "剩餘燃油為999.9公升。", "剩餘燃油為 999.9 公升。", "Fuel 999.9.", "Fuel 128.2 liters." })
            Check(!validator.Validate(text, fuel).IsValid, "Unsupported quantity passed: " + text);
        var positions = AiRequestFactory.CreateAllowedNumbers(new("test", new Dictionary<string, object?>
            { ["class_position"] = 12 }, [], DateTimeOffset.UtcNow, 1, []));
        Check(validator.Validate("第十二名，P12。", positions).IsValid, "Grounded rank forms were rejected");
        Check(!validator.Validate("P13。", positions).IsValid, "An ungrounded P-position was ignored");
        Check(validator.Validate("第十二位剛完成的一圈。", positions).IsValid, "Completed-lap reference was mistaken for lap number one");
        var gap = AiRequestFactory.CreateAllowedNumbers(new("test", new Dictionary<string, object?>
            { ["gap_seconds"] = 3.2 }, [], DateTimeOffset.UtcNow, 1, []));
        Check(validator.Validate("差距三點二秒。", gap).IsValid, "Grounded Chinese decimal spelling was rejected");
        Check(!validator.Validate("差距十三點二秒。", gap).IsValid, "Chinese decimal was matched as a partial quantity");
        Check(AiNumberValidator.ContainsAllowedNumber("差距三點二秒。", gap.Single()), "Action check lost a valid Chinese numeric form");
        Check(!AiNumberValidator.ContainsAllowedNumber("差距十三點二秒。", gap.Single()), "Action check accepted a partial Chinese numeric form");
        var horizon = AiRequestFactory.CreateAllowedNumbers(new("test", new Dictionary<string, object?>
            { ["decision_horizon_laps"] = 1 }, [], DateTimeOffset.UtcNow, 1, []));
        Check(validator.Validate("可以再跑一圈。", horizon).IsValid, "Grounded Chinese decision horizon was rejected");
        Check(!validator.Validate("可以再跑二圈。", horizon).IsValid, "An invented horizon passed");
        Check(validator.Validate("這點燃油不夠。", []).IsValid, "The ordinary word 點 was treated as a quantity");
        Check(!validator.Validate("差距九點一秒。", gap).IsValid, "An unsupported Chinese quantity passed");

        var knownTools = new Dictionary<string, AiToolResult>
            { ["tyre_pace"] = new("compare_tyre_pace", new Dictionary<string, object?>(), 1, []) };
        var aliased = QueryToolScope.NormalizeSelection(new(EngineerIntent.TyrePaceComparison, null, [], "", 1, "test",
            SelectedTools: ["compare_tyre_pace"]), knownTools);
        Check(aliased.SelectedTools!.Single() == "tyre_pace", "Exact request-scoped tool name was not resolved");
        var unknownTool = QueryToolScope.NormalizeSelection(aliased with { SelectedTools = ["invented_tool"] }, knownTools);
        Check(unknownTool.SelectedTools!.Single() == "invented_tool", "Unknown tool gained an unauthorized alias");
        knownTools["another_pace"] = knownTools["tyre_pace"];
        Check(QueryToolScope.NormalizeSelection(aliased with { SelectedTools = ["compare_tyre_pace"] }, knownTools)
            .SelectedTools!.Single() == "compare_tyre_pace", "Ambiguous tool name was silently resolved");
        Check(new LocalIntentRouter().Detect("後車在第五個彎比我們快嗎？").RequestedCornerNumber == 5,
            "Chinese corner classifier lost the turn number");
        Check(ClassFieldQueryService.TryGetPlayerGapClassPosition("How many seconds are we behind the leader?", out var leader) && leader == 1,
            "Explicit leader interval was confused with the immediately preceding car");

        var snapshot = Snapshot();
        var pairResult = ClassFieldQueryService.Execute(new(EngineerIntent.ClassFieldQuery, null,
            [new(1, ["class_position", "last_lap"]), new(3, ["class_position", "last_lap"])], null, 1, "test"), snapshot, DateTimeOffset.UtcNow);
        foreach (var text in new[] { "P1 was 2.000 seconds faster than P3.", "P3 was 2.000 seconds slower than P1.", "P3比P1慢2.000秒。", "P1比P3快2.000秒。" })
            Check(ClassFieldQueryService.IsLapComparisonDirectionConsistent(text, pairResult), "Valid class-car direction rejected: " + text);
        foreach (var text in new[] { "P1 was 2.000 seconds slower than P3.", "P3 was 2.000 seconds faster than P1.", "P3比P1快2.000秒。", "P1比P3慢2.000秒。" })
            Check(!ClassFieldQueryService.IsLapComparisonDirectionConsistent(text, pairResult), "Reversed class-car direction passed: " + text);
        var provider = new SpyProvider();
        var flow = new RaceInteractionCoordinator(() => snapshot, provider: provider);
        const string comparison = "雨胎比乾胎一圈快幾秒？";
        var uncertain = flow.ResolveSemanticIntent(comparison, flow.DetectLocalIntent(comparison),
            [new(EngineerIntent.TyrePaceComparison, .89), new(EngineerIntent.TyreRecommendation, .88), new(EngineerIntent.Weather, .87)], true);
        var reply = await flow.AnswerDriverQuestionAsync(comparison, snapshot, true, "zh-HK", resolvedDecision: uncertain);
        Check(provider.Calls == 1, "Scoped comparison did not retain one provider call");
        Check(provider.Last!.AvailableTools.Count <= 4 && provider.Last.AvailableTools.ContainsKey("tyre_pace"), "E5 scope lost the tyre comparison or retained full catalogue");
        Check(provider.Last.SameClassCars.Count == 0, "Unrelated class cars were sent for tyre comparison");
        Check(!provider.Last.RequiredTools.Contains("weather") && !provider.Last.RequiredTools.Contains("tyres"), "Tyre name forced unrelated tools");
        Check(reply.ToolResult.ToolName == "compare_tyre_pace", "Tyre comparison fell back to an unrelated tool: " + reply.ToolResult.ToolName);
        foreach (var text in new[] { "Dry tyres are 1.000 seconds faster per lap.", "乾胎比雨胎快1.000秒。" })
        {
            var wrongDirection = new RaceInteractionCoordinator(() => snapshot, provider: new SpyProvider(text));
            var rejected = await wrongDirection.AnswerDriverQuestionAsync(comparison, snapshot, true,
                text.StartsWith("Dry") ? "en" : "zh-HK", resolvedDecision: uncertain);
            Check(rejected.ModelFailure?.Contains("authoritative") == true, "Reversed dry/wet comparison did not reach direction rejection: " +
                text + " / " + rejected.ModelFailure + " / " + rejected.Answer);
        }
        foreach (var text in new[] { "Wet tyres are 1.000 seconds faster per lap.", "雨胎比乾胎快1.000秒。" })
        {
            var rightDirection = new RaceInteractionCoordinator(() => snapshot, provider: new SpyProvider(text));
            var accepted = await rightDirection.AnswerDriverQuestionAsync(comparison, snapshot, true,
                text.StartsWith("Wet") ? "en" : "zh-HK", resolvedDecision: uncertain);
            Check(accepted.ModelFailure is null, "Grounded dry/wet comparison was rejected: " + accepted.ModelFailure);
        }

        const string compound = "雨還在下嗎？乾胎和雨胎一圈差幾秒？";
        var compoundDecision = flow.ResolveSemanticIntent(compound, flow.DetectLocalIntent(compound),
            [new(EngineerIntent.Weather, .90), new(EngineerIntent.TyrePaceComparison, .89)], true);
        await flow.AnswerDriverQuestionAsync(compound, snapshot, true, "zh-HK", resolvedDecision: compoundDecision);
        Check(provider.Last!.RequiredTools.ToHashSet().SetEquals(["weather", "tyre_pace"]), "Independent weather/tyre-pace question lost its dimensions");
        Check(provider.Last.AvailableTools.Count <= 4, "Compound question discarded semantic scope");
        var badCompound = new RaceInteractionCoordinator(() => snapshot, provider: new SpyProvider("Rainfall 999.9, wet tyres faster."));
        var compoundFallback = await badCompound.AnswerDriverQuestionAsync(compound, snapshot, true, "en", resolvedDecision: compoundDecision);
        Check(compoundFallback.ModelFailure is not null && compoundFallback.Answer.Contains("rain", StringComparison.OrdinalIgnoreCase) &&
            compoundFallback.Answer.Contains("wet", StringComparison.OrdinalIgnoreCase), "Compound fallback silently discarded a requested dimension");

        foreach (var choice in new[] { "I mean the one behind me.", "Just the one behind me, please.", "The car behind.", "The one running behind us.", "我指後面那台。", "後面那輛車。", "是我後頭的那一位。" })
        {
            var dialogue = new ClarificationDialogue();
            dialogue.Begin(new("Ahead or behind?", [new("car ahead", "corners_ahead"), new("car behind", "corners_behind")]), snapshot, snapshot.Timestamp);
            Check(dialogue.Resolve(choice, snapshot, snapshot.Timestamp).ToolKey == "corners_behind", "Natural choice lost the pending corner metric: " + choice);
        }
        foreach (var repeat in new[] { "What did you just ask? Say that again.", "剛才你問什麼，再說一次？" })
        {
            var dialogue = new ClarificationDialogue();
            dialogue.Begin(new("Ahead or behind?", [new("ahead", "car_ahead"), new("behind", "car_behind")]), snapshot, snapshot.Timestamp);
            Check(dialogue.Resolve(repeat, snapshot, snapshot.Timestamp).Question is not null, "Repeat discarded pending clarification");
        }

        var contextual = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), new SpyProvider(), () => snapshot);
        await contextual.AskAsync("What is the gap to the car behind?", snapshot, false, "en");
        var corners = await contextual.AskAsync("Which corners is he gaining time through?", snapshot, true, "en",
            resolvedDecision: new(EngineerIntent.Unknown, null, 0, "local-semantic-ambiguous"));
        Check(corners.Decision.Intent == EngineerIntent.CornersBehind, "Rear-car follow-up changed subject or metric");
        var wind = await contextual.AskAsync("Leave him for now. What is the wind doing?", snapshot, true, "en",
            resolvedDecision: new(EngineerIntent.Wind, null, .99, "local-semantic"));
        Check(wind.Decision.Intent == EngineerIntent.Wind, "Discarded pronoun prevented a wind topic change");

        var stale = snapshot with { Timestamp = DateTimeOffset.UtcNow.AddSeconds(-2), DataAge = TimeSpan.FromSeconds(2) };
        var staleFlow = new RaceInteractionCoordinator(() => stale, provider: new SpyProvider());
        var staleReply = await staleFlow.AnswerDriverQuestionAsync("How much fuel remains?", stale, true, "en",
            resolvedDecision: new(EngineerIntent.FuelStatus, null, .99, "local-semantic"));
        Check(!staleReply.Answer.Contains("28.2"), "Scoped query bypassed stale-data protection");
    }

    private static RaceSnapshot Snapshot() => new()
    {
        Timestamp = DateTimeOffset.UtcNow, IsConnected = true, SessionType = "Race", SessionName = "routing fixture",
        Lap = 8, PlayerCarIndex = 0, PlayerClassId = 10, ClassPosition = 2, FuelLiters = 28.2,
        LastLapSeconds = 100, TrackName = "Unmapped fixture", SpeedMs = 50, YawNorthRad = .7,
        Weather = new(20, 30, .02, TrackWetnessState.MostlyDry, true, 2.1, 1.1),
        CurrentTireCompoundType = "Dry", Opponents =
        [new(1, 1, 1, 8, .6, 3, 99, false, "GT3", 10, "1", "Ahead", TireCompoundType: "Wet"),
         new(3, 3, 3, 8, .4, -4, 101, false, "GT3", 10, "3", "Behind", TireCompoundType: "Dry")]
    };

    private sealed class SpyProvider(string? answer = null) : IAiProvider
    {
        public string Name => "routing spy";
        public bool IsCloud => true;
        public int Calls { get; private set; }
        public AiQueryPlanRequest? Last { get; private set; }
        public Task<IntentDecision> DetectIntentAsync(string question, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> FormatAnswerAsync(AiRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(LocalTemplateAiProvider.Format(request.ToolResult, request.Language));
        public Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request, CancellationToken cancellationToken = default)
        {
            Calls++; Last = request;
            var key = request.RequiredTools.FirstOrDefault() ?? (request.LocalIntentHint is null ? "tyre_pace" : request.AvailableTools.Keys.First());
            if (!request.AvailableTools.TryGetValue(key, out var tool)) key = request.AvailableTools.Keys.First();
            tool = request.AvailableTools[key];
            var intent = request.LocalIntentHint is { } hint && Enum.TryParse<EngineerIntent>(hint, out var parsed)
                ? parsed : QueryToolScope.IntentForKey(key) ?? EngineerIntent.Unknown;
            return Task.FromResult(new AiQueryPlan(intent, null, [], answer ?? LocalTemplateAiProvider.Format(tool, request.Language), .9, Name,
                SelectedTools: request.RequiredTools.Count > 0 ? request.RequiredTools : [key]));
        }
    }
}
