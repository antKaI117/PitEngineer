using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using RaceEngineer.Core;
using RaceEngineer.Application;

internal static class BilingualComparison
{
    private sealed record Case(string Id, string Chinese, string English, EngineerIntent Expected, string? Prior = null,
        string? Fixture = null, PaceMode? Mode = null);
    private sealed record Result(string Id, string Language, string Question, string Expected, string Actual,
        string FinalAnswer, string? PoeAnswer, string Source, string? Failure, double Milliseconds,
        bool IntentPassed, bool LanguagePassed, IReadOnlyDictionary<string, object?> Fields,
        string Tool, string? Mode, bool ModePassed, bool FieldLeak, int ModelCalls, JsonElement? Semantic);

    /// <summary>
    /// Exercises 500 Chinese and 500 English driver utterances without a cloud provider.
    /// The corpus is derived from the complete application coverage catalogue, but each
    /// utterance receives a natural radio prefix/suffix variation.  Real local E5
    /// observations are supplied to the same coordinator resolver used by the app.
    /// This is deliberately a routing/tool/fallback regression, not an STT or Poe test.
    /// </summary>
    public static async Task<int> RunOfflineFiveHundredAsync()
    {
        var root = Environment.CurrentDirectory;
        var output = Path.Combine(root, ".local-data", "offline-bilingual-500-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(output);

        var seeds = OfflineCoverageSeeds();
        if (seeds.Length != 82)
            throw new InvalidOperationException($"Expected 82 coverage seeds, got {seeds.Length}.");

        var generated = seeds.SelectMany(seed => Enumerable.Range(0, 6)
            .Select(variant => seed with { Id = $"{seed.Id}-v{variant + 1}", Chinese = Vary(seed.Chinese, "zh", variant), English = Vary(seed.English, "en", variant) }))
            .Concat(OfflineFollowUpSeeds()).ToArray();
        if (generated.Length != 500)
            throw new InvalidOperationException($"Expected 500 bilingual utterance pairs, got {generated.Length}.");

        var contextQuestions = new[]
        {
            "前车差距多少？", "后车差距多少？", "P1 上一圈多少？",
            "What is the gap to the car ahead?", "What is the gap to the car behind?", "What was P1's last lap?"
        };
        var questions = generated.SelectMany(test => new[] { RacingTranscriptNormalizer.Normalize(test.Chinese), RacingTranscriptNormalizer.Normalize(test.English) })
            .Concat(contextQuestions.Select(RacingTranscriptNormalizer.Normalize))
            .Distinct(StringComparer.Ordinal).ToArray();
        var questionsPath = Path.Combine(output, "semantic-questions.json");
        var semanticPath = Path.Combine(output, "semantic-observations.json");
        await File.WriteAllTextAsync(questionsPath, JsonSerializer.Serialize(questions));
        var info = new ProcessStartInfo(Path.Combine(root, "voice-server", ".venv", "Scripts", "python.exe"))
        {
            WorkingDirectory = Path.Combine(root, "voice-server"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.Environment["PYTHONPATH"] = Path.Combine(root, "voice-server");
        info.ArgumentList.Add(Path.Combine(root, "voice-server", "tests", "export_semantic_classifications.py"));
        info.ArgumentList.Add(questionsPath);
        info.ArgumentList.Add(semanticPath);
        info.ArgumentList.Add("--model");
        info.ArgumentList.Add(Path.Combine(root, "voice-server", "models", "multilingual-e5-small"));
        using var process = Process.Start(info) ?? throw new InvalidOperationException("E5 regression process could not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(entireProcessTree: true); throw new TimeoutException("E5 bilingual 500 regression timed out."); }
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Real E5 classification failed: " + await stderr);
        Console.WriteLine((await stdout).Trim());

        using var semanticDocument = JsonDocument.Parse(await File.ReadAllTextAsync(semanticPath));
        var observations = semanticDocument.RootElement.GetProperty("observations").EnumerateObject()
            .ToDictionary(item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal);

        await using var simulated = new SimulatedTelemetrySource();
        var template = (await simulated.ReadAsync())! with
        {
            SessionName = "Offline bilingual 500 regression", SessionType = "Race", SessionPhase = "Racing",
            FuelPercent = 28.2 / 110, PlayerClassId = 1, PlayerClassName = "GT3", LapsRemaining = 18,
            VehicleSettings = new() { BrakeBiasPercent = 54.2, BrakeBiasSource = "live_dcBrakeBias",
                RearWingValue = 7.5, RearWingUnit = "degrees", RearWingSource = "setup" }
        };
        RaceSnapshot Frame(int lap) => template with
        {
            Lap = lap, Timestamp = DateTimeOffset.UtcNow.AddSeconds((lap - 42) * 96.4), DataAge = TimeSpan.Zero,
            SessionTimeSeconds = (lap - 1) * 96.4, LapDistance = .5, TrackSurface = 3,
            FuelLiters = 65.7 - (lap - 27) * 2.5, LastLapSeconds = 96.4,
            Opponents = template.Opponents.Select(car => car with { Lap = lap, LapDifference = 0,
                LapDistance = .5 + car.GapSeconds.GetValueOrDefault() / 96.4 }).ToArray()
        };
        var current = Frame(42) with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero };
        var results = new List<object>(1000);
        var failures = new List<object>();
        var deferred = new List<object>();

        foreach (var language in new[] { "zh-CN", "en" })
        {
            foreach (var test in generated)
            {
                var strategy = new StrategyEngine();
                for (var lap = 27; lap <= 42; lap++) strategy.Observe(Frame(lap));
                var snapshot = current;
                if (test.Fixture == "missing-leader")
                    snapshot = snapshot with { Opponents = snapshot.Opponents.Where(car => car.ClassPosition != 1).ToArray() };
                var coordinator = new RaceInteractionCoordinator(() => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }, strategy);
                IntentDecision Resolve(string text)
                {
                    var normalized = RacingTranscriptNormalizer.Normalize(text);
                    var rule = coordinator.DetectLocalIntent(normalized);
                    if (!coordinator.ShouldConsultSemanticIntent(normalized, rule))
                        return coordinator.FinalizeIntentDecision(normalized, rule, useModelForWording: false);
                    var observation = observations[normalized];
                    var candidates = observation.GetProperty("candidates").EnumerateArray()
                        .Select(item => new SemanticIntentCandidate(Enum.Parse<EngineerIntent>(item[0].GetString()!), item[1].GetDouble())).ToArray();
                    return coordinator.ResolveSemanticIntent(normalized, rule, candidates, observation.GetProperty("accepted").GetBoolean());
                }
                string PriorQuestion() => test.Prior switch
                {
                    "ahead" => language == "en" ? "What is the gap to the car ahead?" : "前车差距多少？",
                    "leader" => language == "en" ? "What was P1's last lap?" : "P1 上一圈多少？",
                    _ => language == "en" ? "What is the gap to the car behind?" : "后车差距多少？"
                };
                if (test.Prior is not null)
                {
                    var prior = PriorQuestion();
                    await coordinator.AnswerDriverQuestionAsync(prior, snapshot, false, language, resolvedDecision: Resolve(prior));
                }

                var question = language == "en" ? test.English : test.Chinese;
                EngineerIntent actual;
                string answer;
                string tool;
                var semanticDecision = Resolve(question);
                if (test.Fixture is "f10" or "auto")
                {
                    var prepared = await coordinator.PrepareSituationReportAsync(snapshot, false, language,
                        test.Fixture == "auto", test.Fixture == "auto" ? "automatic_report" : "button_report");
                    actual = EngineerIntent.SituationReport;
                    answer = prepared.Wording.Answer;
                    tool = "get_situation_report";
                }
                else
                {
                    var reply = await coordinator.AnswerDriverQuestionAsync(question, snapshot, false, language,
                        resolvedDecision: semanticDecision);
                    actual = reply.Decision.Intent;
                    answer = reply.Answer;
                    tool = reply.ToolResult.ToolName;
                }
                var semanticDeferred = semanticDecision.Intent == EngineerIntent.Unknown &&
                    semanticDecision.Source == "local-semantic-ambiguous";
                var passed = MatchesExpected(actual, test.Expected);
                var row = new
                {
                    language, test.Id, question, expected = test.Expected.ToString(), actual = actual.ToString(),
                    directPassed = passed, deferredToProvider = semanticDeferred,
                    semanticIntent = semanticDecision.Intent.ToString(), semanticSource = semanticDecision.Source,
                    answer, tool, fixture = test.Fixture, prior = test.Prior
                };
                results.Add(row);
                if (semanticDeferred) deferred.Add(row);
                else if (!passed) failures.Add(row);
            }
        }
        var summary = new
        {
            generatedAt = DateTimeOffset.Now,
            total = results.Count,
            chinese = 500,
            english = 500,
            directPassed = results.Count - failures.Count - deferred.Count,
            deferredToProvider = deferred.Count,
            hardFailures = failures.Count,
            scope = "Real local E5 observations plus application coordinator, deterministic tools and reviewed local wording. No Poe/provider, STT, TTS, UI or live telemetry.",
            failures,
            deferred,
            results
        };
        var resultPath = Path.Combine(output, "results.json");
        await File.WriteAllTextAsync(resultPath, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"OFFLINE BILINGUAL 500: {results.Count - failures.Count - deferred.Count} direct, {deferred.Count} deferred to provider, {failures.Count} hard failures; results {resultPath}");
        foreach (var item in failures.Take(40)) Console.WriteLine("FAIL: " + JsonSerializer.Serialize(item));
        return failures.Count == 0 ? 0 : 1;
    }

    private static bool MatchesExpected(EngineerIntent actual, EngineerIntent expected) =>
        actual == expected || expected == EngineerIntent.Damage && actual == EngineerIntent.Repairs ||
        expected == EngineerIntent.Repairs && actual == EngineerIntent.Damage ||
        expected == EngineerIntent.TrackState && actual == EngineerIntent.Weather;

    private static string Vary(string question, string language, int variant) => language == "zh" ? variant switch
    {
        0 => question,
        1 => "工程师，" + question,
        2 => "现在，" + question,
        3 => question + "，简短说。",
        4 => "帮我确认：" + question,
        _ => question + "，给我重点。"
    } : variant switch
    {
        0 => question,
        1 => "Engineer, " + question,
        2 => "Right now, " + question,
        3 => question + " Keep it brief.",
        4 => "Confirm this: " + question,
        _ => question + " Give me the key point."
    };

    private static Case[] OfflineCoverageSeeds() => new Case[]
    {
        new("01-fuel", "现在剩多少油？", "How much fuel remains?", EngineerIntent.FuelStatus),
        new("02-range", "这些油还能跑多少圈？", "How many laps of fuel remain?", EngineerIntent.FuelStatus),
        new("03-refuel", "下次进站应该加多少油？", "How much fuel should we add at the next stop?", EngineerIntent.RefuelAmount),
        new("04-front-gap", "前车领先多少秒？", "What is the gap to the car ahead?", EngineerIntent.CarAhead),
        new("05-front-followup", "他每圈比我快还是慢？", "Is he faster or slower per lap?", EngineerIntent.RelativePaceAhead, "ahead"),
        new("06-rear-gap", "后车落后多少秒？", "What is the gap to the car behind?", EngineerIntent.CarBehind),
        new("07-rear-followup", "他是不是正在追近？", "Is he closing on us?", EngineerIntent.RelativePaceBehind, "behind"),
        new("08-target", "目前的比赛目标圈速是多少？", "What is our race pace target?", EngineerIntent.PaceTarget),
        new("09-weather", "现在还在下雨吗？赛道湿了吗？", "Is it still raining, and is the track wet?", EngineerIntent.Weather),
        new("10-tyres", "目前用干胎还是雨胎合适？", "Are dry or wet tyres appropriate now?", EngineerIntent.TyreRecommendation),
        new("11-leader", "P1 上一圈圈速是多少？", "What was P1's last lap?", EngineerIntent.ClassFieldQuery),
        new("12-pair-gap", "第一和第二目前的差距是多少？", "What is the gap between P1 and P2?", EngineerIntent.ClassFieldQuery),
        new("13-position", "我们目前组别第几名？", "What is our current class position?", EngineerIntent.ClassPosition),
        new("14-remaining", "比赛还剩多少圈？", "How many laps remain in the race?", EngineerIntent.SessionRemaining),
        new("15-damage", "目前车辆有损伤或必要维修吗？", "Does the car have damage or required repairs?", EngineerIntent.Damage),
        new("16-brake-bias", "目前刹车比是多少？", "What is our brake bias?", EngineerIntent.BrakeBias),
        new("17-wing", "尾翼角度是多少？", "What is the rear wing angle?", EngineerIntent.RearWing),
        new("18-corners", "后车在哪个弯比我们快？", "At which corner is the car behind faster?", EngineerIntent.CornersBehind),
        new("19-report", "报告目前赛况。", "Give me a situation report.", EngineerIntent.SituationReport),
        new("20-top-speed", "上一圈最高尾速是多少？", "What was our top speed last lap?", EngineerIntent.TopSpeed)
    }.Concat(FullCoverageCases()).ToArray();

    private static Case[] OfflineFollowUpSeeds() =>
    [
        new("83-followup-ahead-lap", "那他上一圈呢？", "What about his last lap?", EngineerIntent.ClassFieldQuery, "leader"),
        new("84-followup-ahead-corner", "那他在哪些弯比我快？", "Where is he quicker than me?", EngineerIntent.CornersAhead, "ahead"),
        new("85-followup-rear-pace", "那他是不是比我快？", "So is he faster than us?", EngineerIntent.RelativePaceBehind, "behind"),
        new("86-followup-fuel", "那还能跑多少圈？", "So how many laps can we still run?", EngineerIntent.FuelStatus),
        new("87-correction-rear", "我说的是后车。", "I mean the car behind.", EngineerIntent.CarBehind, "ahead"),
        new("88-incident-current", "我现在几个叉？", "How many incident points do we have?", EngineerIntent.IncidentStatus),
        new("89-incident-remaining", "还剩几个叉会被取消资格？", "How many incident points remain before disqualification?", EngineerIntent.IncidentStatus),
        new("90-feedback", "后轴出弯一直在挣扎。", "The rear is struggling on exit.", EngineerIntent.DriverFeedback)
    ];

    public static async Task<int> RunAsync(bool fullCoverage = false, bool crossInputs = false, bool semanticFirst = false)
    {
        var root = Environment.CurrentDirectory;
        var secret = Environment.GetEnvironmentVariable("POE_API_KEY") ??
            Environment.GetEnvironmentVariable("RACE_ENGINEER_POE_API_KEY");
        if (string.IsNullOrWhiteSpace(secret) && File.Exists(Path.Combine(root, "apikey.txt")))
            secret = File.ReadAllText(Path.Combine(root, "apikey.txt")).Trim();
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Project Poe key is unavailable.");
        using var configured = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, ".local-data", "settings.json")));
        string Setting(string key, string fallback) => configured.RootElement.TryGetProperty(key, out var item)
            ? item.GetString() ?? fallback : fallback;
        var model = Setting("Model", "BotIREG4M5DIZ");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var provider = new OpenAiCompatibleProvider(http, new EngineerSettings
        {
            Provider = "Poe", Model = model, BaseUrl = Setting("BaseUrl", "https://api.poe.com/v1"), ApiKey = secret.Trim()
        });
        await using var generated = new SimulatedTelemetrySource();
        var template = (await generated.ReadAsync())! with
        {
            SessionName = "Bilingual controlled test", SessionType = "Race", SessionPhase = "Racing",
            FuelPercent = 28.2 / 110, PlayerClassId = 1, PlayerClassName = "GT3", LapsRemaining = 18,
            VehicleSettings = new() { BrakeBiasPercent = 54.2, BrakeBiasSource = "live_dcBrakeBias",
                RearWingValue = 7.5, RearWingUnit = "degrees", RearWingSource = "setup" }
        };
        var cases = new Case[]
        {
            new("01-fuel", "現在剩多少油？", "How much fuel remains?", EngineerIntent.FuelStatus),
            new("02-range", "這些油還能跑多少圈？", "How many laps of fuel remain?", EngineerIntent.FuelStatus),
            new("03-refuel", "下次進站應該加多少油？", "How much fuel should we add at the next stop?", EngineerIntent.RefuelAmount),
            new("04-front-gap", "前車領先多少秒？", "What is the gap to the car ahead?", EngineerIntent.CarAhead),
            new("05-front-followup", "他每圈比我快還是慢？", "Is he faster or slower per lap?", EngineerIntent.RelativePaceAhead, "ahead"),
            new("06-rear-gap", "後車落後多少秒？", "What is the gap to the car behind?", EngineerIntent.CarBehind),
            new("07-rear-followup", "他是不是正在追近？", "Is he closing on us?", EngineerIntent.RelativePaceBehind, "behind"),
            new("08-target", "目前的比賽目標圈速是多少？", "What is our race pace target?", EngineerIntent.PaceTarget),
            new("09-weather", "現在還在下雨嗎？賽道濕了嗎？", "Is it still raining, and is the track wet?", EngineerIntent.Weather),
            new("10-tyres", "目前用乾胎還是雨胎合適？", "Are dry or wet tyres appropriate now?", EngineerIntent.TyreRecommendation),
            new("11-leader", "P1 上一圈圈速是多少？", "What was P1's last lap?", EngineerIntent.ClassFieldQuery),
            new("12-pair-gap", "第一和第二目前的差距是多少？", "What is the gap between P1 and P2?", EngineerIntent.ClassFieldQuery),
            new("13-position", "我們目前組別第幾名？", "What is our current class position?", EngineerIntent.ClassPosition),
            new("14-remaining", "比賽還剩多少圈？", "How many laps remain in the race?", EngineerIntent.SessionRemaining),
            new("15-damage", "目前車輛有損傷或必要維修嗎？", "Does the car have damage or required repairs?", EngineerIntent.Damage),
            new("16-brake-bias", "目前刹車比是多少？", "What is our brake bias?", EngineerIntent.BrakeBias),
            new("17-wing", "尾翼角度是多少？", "What is the rear wing angle?", EngineerIntent.RearWing),
            new("18-corners", "後車在哪個彎比我們快？", "At which corner is the car behind faster?", EngineerIntent.CornersBehind),
            new("19-report", "報告目前賽況。", "Give me a situation report.", EngineerIntent.SituationReport),
            new("20-auto-report", "自動播報：附近車輛預計進站。", "Automatic nearby pit-window report.", EngineerIntent.SituationReport)
        }.Concat(fullCoverage ? FullCoverageCases() : []).ToArray();
        if (crossInputs)
            cases = cases.Where(c => new[] { "11-leader", "16-brake-bias", "22-refuel-alt", "29-push-target-alt",
                "49-repairs-alt", "71-gap-player-leader", "73-gap-leader-missing", "75-pair-context" }.Contains(c.Id)).ToArray();
        var results = new List<Result>();
        var output = Path.Combine(root, ".local-data", "bilingual-comparison-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(output);
        var semanticObservations = new Dictionary<string, JsonElement>();
        if (semanticFirst)
        {
            var questionsPath = Path.Combine(output, "semantic-questions.json");
            var semanticPath = Path.Combine(output, "semantic-observations.json");
            File.WriteAllText(questionsPath, JsonSerializer.Serialize(cases.SelectMany(c => new[] { c.Chinese, c.English })
                .Select(RacingTranscriptNormalizer.Normalize).Distinct().ToArray()));
            var info = new ProcessStartInfo(Path.Combine(root, "voice-server", ".venv", "Scripts", "python.exe"))
            { WorkingDirectory = Path.Combine(root, "voice-server"), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            info.Environment["PYTHONPATH"] = Path.Combine(root, "voice-server");
            info.ArgumentList.Add(Path.Combine(root, "voice-server", "tests", "export_semantic_classifications.py"));
            info.ArgumentList.Add(questionsPath); info.ArgumentList.Add(semanticPath);
            info.ArgumentList.Add("--model");
            info.ArgumentList.Add(Path.Combine(root, "voice-server", "models", "multilingual-e5-small"));
            using var process = Process.Start(info) ?? throw new InvalidOperationException("E5 test process could not start.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            using var startupTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await process.WaitForExitAsync(startupTimeout.Token); }
            catch { process.Kill(entireProcessTree: true); throw; }
            if (process.ExitCode != 0) throw new InvalidOperationException("Real E5 classification failed: " + await stderr);
            Console.WriteLine(await stdout);
            using var observed = JsonDocument.Parse(File.ReadAllText(semanticPath));
            semanticObservations = observed.RootElement.GetProperty("observations").EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.Clone());
        }
        var resultLock = new object();
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = fullCoverage ? 2 : 1 }, async (test, cancellationToken) =>
        {
        foreach (var language in new[] { "zh-HK", "en" })
        {
            var strategy = new StrategyEngine();
            var start = DateTimeOffset.UtcNow.AddSeconds(-16 * 96.4);
            RaceSnapshot Frame(int lap) => template with
            {
                Lap = lap, Timestamp = start.AddSeconds((lap - 27) * 96.4), DataAge = TimeSpan.Zero,
                SessionTimeSeconds = (lap - 1) * 96.4, LapDistance = .5, TrackSurface = 3,
                FuelLiters = 65.7 - (lap - 27) * 2.5, LastLapSeconds = 96.4,
                Opponents = template.Opponents.Select(car => car with { Lap = lap, LapDifference = 0,
                    LapDistance = .5 + car.GapSeconds.GetValueOrDefault() / 96.4 }).ToArray()
            };
            for (var lap = 27; lap <= 42; lap++) strategy.Observe(Frame(lap));
            var snapshot = Frame(42) with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero };
            if (test.Fixture == "missing-leader")
                snapshot = snapshot with { Opponents = snapshot.Opponents.Where(car => car.ClassPosition != 1).ToArray() };
            var orchestrator = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
                () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
            var coordinator = new RaceInteractionCoordinator(
                () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }, strategy, provider: provider);
            JsonElement? semantic = null;
            Task<EngineerReply> Ask(string text, bool cloud)
            {
                var normalized = RacingTranscriptNormalizer.Normalize(text);
                IntentDecision? resolved = null;
                if (semanticFirst && cloud)
                {
                    var rule = coordinator.DetectLocalIntent(normalized);
                    if (coordinator.ShouldConsultSemanticIntent(normalized, rule))
                    {
                        var observation = semanticObservations[normalized];
                        semantic = observation;
                        var candidates = observation.GetProperty("candidates").EnumerateArray()
                            .Select(c => new SemanticIntentCandidate(Enum.Parse<EngineerIntent>(c[0].GetString()!), c[1].GetDouble())).ToArray();
                        resolved = coordinator.ResolveSemanticIntent(normalized, rule, candidates, observation.GetProperty("accepted").GetBoolean());
                    }
                    else resolved = coordinator.FinalizeIntentDecision(normalized, rule);
                }
                return fullCoverage
                    ? coordinator.AnswerDriverQuestionAsync(normalized, snapshot, cloud, language, resolvedDecision: resolved)
                    : orchestrator.AskAsync(text, snapshot, cloud, language);
            }
            if (test.Prior is not null)
                await Ask(test.Prior switch { "ahead" => "Car ahead gap", "leader" => "P1 last lap", _ => "Car behind gap" }, false);
            var exchanges = new List<ModelExchangeTrace>();
            orchestrator.ModelExchangeLogged += exchanges.Add;
            if (fullCoverage) coordinator.ModelExchangeLogged += exchanges.Add;
            var question = (language == "en") != crossInputs ? test.English : test.Chinese;
            var timer = Stopwatch.StartNew();
            string answer;
            string? failure;
            EngineerIntent actual;
            string source;
            string tool;
            PaceMode? actualMode = null;
            IReadOnlyDictionary<string, object?> fields;
            if (test.Id == "20-auto-report")
            {
                var message = language == "en" ? "Car #2 ahead is expected to pit within the next 2 laps."
                    : "前方 2 號車預計未來 2 圈內進站。";
                var item = new SituationReportItem("same_class_pit_window", "pit", 85, .8, 2, message,
                    new Dictionary<string, object?> { ["pit_candidate_1_car_number"] = "2", ["pit_candidate_1_direction"] = "ahead",
                        ["pit_candidate_1_pit_timing"] = "within the next 2 laps", ["pit_window_timing"] = "within the next 2 laps",
                        ["same_class_pit_window_status"] = "window_approaching", ["action"] = "prepare_for_traffic_and_undercut" });
                var reply = await orchestrator.PhraseSituationReportAsync(new(message, "mid_race", [item], [item], []),
                    snapshot, true, language, interactionMode: "automatic_report");
                answer = reply.Answer; failure = reply.ModelFailure; actual = EngineerIntent.SituationReport;
                fields = item.Facts; source = reply.UsedCloudModel ? "Poe" : "Local";
                tool = "get_situation_report";
            }
            else if (test.Fixture is "f10" or "auto")
            {
                var report = await coordinator.PrepareSituationReportAsync(snapshot, true, language,
                    test.Fixture == "auto", test.Fixture == "auto" ? "automatic_report" : "button_report", cancellationToken);
                answer = report.Wording.Answer; failure = report.Wording.ModelFailure;
                actual = EngineerIntent.SituationReport; source = report.Wording.UsedCloudModel ? "Poe" : "Local";
                tool = "get_situation_report";
                fields = new Dictionary<string, object?> { ["selected_event_types"] = report.Report.SelectedItems.Select(item => item.EventType).ToArray() };
            }
            else
            {
                var reply = await Ask(question, true);
                answer = reply.Answer; failure = reply.ModelFailure; actual = reply.Decision.Intent; fields = reply.ToolResult.Fields;
                tool = reply.ToolResult.ToolName; actualMode = reply.Decision.PaceMode;
                source = test.Id == "12-pair-gap" ? "Local pair-gap calculation"
                    : !reply.UsedCloudModel || failure is not null ? "Local" : "Poe";
            }
            string? poeAnswer = null;
            var finalExchange = exchanges.LastOrDefault(x => x.Stage is "query_and_answer" or "answer_wording");
            if (finalExchange?.ResponseText is string text)
            {
                try
                {
                    using var trace = JsonDocument.Parse(text);
                    if (trace.RootElement.TryGetProperty("parsedPlan", out var plan) && plan.TryGetProperty("Answer", out var value))
                        poeAnswer = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    else poeAnswer = text;
                }
                catch (JsonException) { poeAnswer = text; }
            }
            var containsChinese = Regex.IsMatch(answer, @"[\u3400-\u9FFF]");
            var intentPassed = actual == test.Expected || test.Expected == EngineerIntent.Damage && actual == EngineerIntent.Repairs ||
                test.Expected == EngineerIntent.Repairs && actual == EngineerIntent.Damage ||
                test.Expected == EngineerIntent.TrackState && actual == EngineerIntent.Weather;
            if (source == "Poe" && poeAnswer is null) source = "Local derived after planning";
            var result = new Result(test.Id, language, question, test.Expected.ToString(), actual.ToString(), answer, poeAnswer,
                source, failure, Math.Round(timer.Elapsed.TotalMilliseconds, 1), intentPassed,
                language == "en" ? !containsChinese : containsChinese, fields, tool, actualMode?.ToString(),
                test.Mode is null || actualMode == test.Mode,
                Regex.IsMatch(answer, @"\b[a-z][a-z0-9]*(?:_[a-z0-9]+)+\b", RegexOptions.IgnoreCase), exchanges.Count, semantic);
            lock (resultLock)
            {
            results.Add(result);
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new
            {
                generatedAt = DateTimeOffset.Now, model, fullCoverage, crossInputs, semanticFirst,
                scope = fullCoverage ? "Text normalization + application coordinator + deterministic analytics + live Poe + final validation. E5, UI, STT, TTS, streamed audio and real pit commands excluded. No user setting writes." : "Core question-answer comparison",
                semanticScope = semanticFirst ? "Real quantized CPU E5 observations, classified in one warm local process, supplied to the same application resolver used by the UI. Semantic elapsed_ms recorded separately; warmup and precomputation excluded from final-answer timings." : "E5 not exercised",
                telemetry = "Synthetic controlled GT3 endurance fixture; identical zh/en facts; missing-leader cases explicitly remove P1; no fabricated corner or pit history",
                results
            }, new JsonSerializerOptions { WriteIndented = true }));
            File.AppendAllText(Path.Combine(output, "model-exchanges.jsonl"), string.Join("\n", exchanges.Select(x => JsonSerializer.Serialize(x))) + "\n");
            Console.WriteLine($"{test.Id} | {language} | {actual} | {source} | {result.Milliseconds:0} ms | {answer} | {failure ?? "ok"}");
            }
        }
        });
        var html = "<!doctype html><meta charset='utf-8'><title>中英文回复对照</title><style>body{font:15px/1.6 system-ui;max-width:1300px;margin:30px auto;padding:0 20px;color:#222}table{width:100%;border-collapse:collapse}td,th{padding:14px;border-bottom:1px solid #ddd;vertical-align:top;text-align:left}small{color:#666}h1{font-size:24px}details{margin-top:8px}</style>" +
            $"<h1>Poe 中英文回答对照</h1><p>{WebUtility.HtmlEncode(model)} · {results.Count} 次请求 · 相同模拟遥测 · {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}</p>" +
            "<p>最终回答与 Poe 原始回答分别保留；Local 表示兜底或本地计算。工具与语言检查为自动检查，不等于回答内容完全正确。</p><table><tr><th>场景</th><th>中文</th><th>English</th></tr>";
        foreach (var pair in results.OrderBy(r => r.Id).GroupBy(r => r.Id))
        {
            html += "<tr><td>" + WebUtility.HtmlEncode(pair.Key) + "</td>";
            foreach (var r in pair.OrderBy(r => r.Language == "en" ? 1 : 0))
                html += "<td><small>" + WebUtility.HtmlEncode(r.Question) + "</small><p>" + WebUtility.HtmlEncode(r.FinalAnswer) +
                    "</p><small>" + WebUtility.HtmlEncode($"{r.Actual} · {r.Source} · {r.Milliseconds} ms · intent={r.IntentPassed}, language={r.LanguagePassed}") +
                    "</small><details><summary>Poe 原始回答及诊断</summary>" + WebUtility.HtmlEncode(r.PoeAnswer) + "<p>" + WebUtility.HtmlEncode(r.Failure) + "</p></details></td>";
            html += "</tr>";
        }
        File.WriteAllText(Path.Combine(output, "comparison.html"), html + "</table>");
        Console.WriteLine($"COMPARISON SAVED: {output}");
        return results.Any(result => !result.IntentPassed || !result.LanguagePassed) ? 1 : 0;
    }

    private static Case[] FullCoverageCases() =>
    [
        new("21-fuel-colloquial", "油箱現在還有多少公升？", "How many litres are left in the tank?", EngineerIntent.FuelStatus),
        new("22-refuel-alt", "下一站要補幾公升？", "How many litres do we need at the next pit stop?", EngineerIntent.RefuelAmount),
        new("23-ahead-gap-alt", "我差前車多少？", "How far behind the car ahead am I?", EngineerIntent.CarAhead),
        new("24-behind-gap-alt", "後車離我們幾秒？", "How many seconds back is the car behind?", EngineerIntent.CarBehind),
        new("25-relative-ahead", "前車每圈比我快還是慢？", "Is the car ahead faster or slower than us per lap?", EngineerIntent.RelativePaceAhead),
        new("26-relative-behind", "後車最近幾圈有追近嗎？", "Has the car behind been gaining over the last few laps?", EngineerIntent.RelativePaceBehind),
        new("27-race-target-alt", "正常比賽節奏應該跑幾分幾秒？", "What lap time should I aim for at race pace?", EngineerIntent.PaceTarget, Mode: PaceMode.Race),
        new("28-push-target", "Push 模式的目標圈速是多少？", "What is the target lap time in push mode?", EngineerIntent.PaceTarget, Mode: PaceMode.Push),
        new("29-push-target-alt", "現在要加速追車，目標圈速給我。", "Give me a push lap-time target to chase the car ahead.", EngineerIntent.PaceTarget, Mode: PaceMode.Push),
        new("30-save-target", "Save 模式的目標圈速是多少？", "What is the target lap time in save mode?", EngineerIntent.PaceTarget, Mode: PaceMode.Save),
        new("31-save-target-alt", "保守一點跑的話，目標圈速是多少？", "What lap-time target should I use to conserve fuel?", EngineerIntent.PaceTarget, Mode: PaceMode.Save),
        new("32-can-finish", "目前的油量夠跑到終點嗎？", "Do we have enough fuel to reach the finish?", EngineerIntent.CanFinish),
        new("33-can-finish-alt", "不補油能撐到格子旗嗎？", "Can we make the chequered flag without refuelling?", EngineerIntent.CanFinish),
        new("34-stay-out", "目前油量還能在外面跑一圈嗎？", "Do we have enough fuel to stay out for another lap?", EngineerIntent.CanStayOut),
        new("35-stay-out-alt", "我能再撐一圈才進站嗎？", "Can I do one more lap before pitting?", EngineerIntent.CanStayOut),
        new("36-should-pit", "現在應該進站還是繼續跑？", "Should I pit now or stay out?", EngineerIntent.ShouldPit),
        new("37-should-pit-alt", "依照目前策略，這圈要進站嗎？", "Based on our current strategy, should I pit this lap?", EngineerIntent.ShouldPit),
        new("38-pit-window", "我們的進站窗口是第幾圈？", "What is our pit window?", EngineerIntent.PitWindow),
        new("39-pit-window-alt", "預計什麼時候進站比較合適？", "When should we plan our next pit stop?", EngineerIntent.PitWindow),
        new("40-box", "現在必須進站嗎？", "Must I box now?", EngineerIntent.BoxNow),
        new("41-box-alt", "油量是不是已經到這圈必須進站了？", "Is fuel critical enough that we must pit this lap?", EngineerIntent.BoxNow),
        new("42-position-alt", "現在排在同組第幾？", "Where are we running in class?", EngineerIntent.ClassPosition),
        new("43-weather-alt", "目前還有下雨嗎？", "Is rain falling on track right now?", EngineerIntent.Weather),
        new("44-track-state", "現在賽道是乾的還是濕的？", "Is the track currently dry or wet?", EngineerIntent.TrackState),
        new("45-track-state-alt", "路面濕度現在怎麼樣？", "What is the current track wetness?", EngineerIntent.TrackState),
        new("46-wind", "現在風速和風向是什麼？", "What are the wind speed and direction?", EngineerIntent.Wind),
        new("47-wind-alt", "車子現在遇到的是側風還是逆風？", "Are we getting a crosswind or a headwind right now?", EngineerIntent.Wind),
        new("48-repairs", "必要維修還需要多少秒？", "How many seconds of required repair time remain?", EngineerIntent.Repairs),
        new("49-repairs-alt", "現在有必修或選修項目嗎？", "Are there required or optional repairs?", EngineerIntent.Repairs),
        new("50-tyres-alt", "這個路面還適合繼續用乾胎嗎？", "Are dry tyres still suitable for this track condition?", EngineerIntent.TyreRecommendation),
        new("51-tyre-pace", "乾胎和雨胎現在每圈差多少？", "What is the current lap-time difference between dry and wet tyres?", EngineerIntent.TyrePaceComparison),
        new("52-tyre-pace-alt", "乾濕胎的 crossover 到了嗎？", "Have we reached the dry-to-wet tyre crossover?", EngineerIntent.TyrePaceComparison),
        new("53-tyre-switch", "第一台換雨胎的車跑得怎麼樣？", "How is the first car that switched to wets performing?", EngineerIntent.TyreSwitchPace),
        new("54-tyre-switch-alt", "有人先換胎了嗎？換完後圈速如何？", "Has anyone switched tyre type, and how is their pace after the stop?", EngineerIntent.TyreSwitchPace),
        new("55-corners-ahead", "前車在哪個彎對我們的優勢最大？", "At which corner does the car ahead have its biggest advantage over us?", EngineerIntent.CornersAhead),
        new("56-corners-ahead-alt", "我在哪個彎輸給前車最多？", "Where am I losing the most time to the car ahead?", EngineerIntent.CornersAhead),
        new("57-corners-behind-alt", "後車在哪個彎對我們的優勢最大？", "At which corner does the car behind have its biggest advantage over us?", EngineerIntent.CornersBehind),
        new("58-remaining-alt", "距離比賽結束還有多久？", "How much time is left in the race?", EngineerIntent.SessionRemaining),
        new("59-session", "現在是什麼賽段，處於什麼階段？", "What session and phase are we in?", EngineerIntent.SessionStatus),
        new("60-session-alt", "這場是練習賽、排位賽還是正賽？", "Is this practice, qualifying or the race?", EngineerIntent.SessionStatus),
        new("61-stint", "目前這個 stint 已經跑了幾圈？", "How many laps have we done in this stint?", EngineerIntent.StintStatus),
        new("62-stint-alt", "從上次出站到現在跑了多少圈？", "How many laps since our last pit exit?", EngineerIntent.StintStatus),
        new("63-sector-trend", "最近幾圈，我哪個 sector 在退步？", "Which of my sectors has been getting slower over recent laps?", EngineerIntent.PersonalSectorTrend),
        new("64-sector-trend-alt", "分析我最近的分段圈速趨勢。", "Analyse the trend in my recent sector times.", EngineerIntent.PersonalSectorTrend),
        new("65-debrief", "總結這場比賽目前的表現。", "Summarise our performance in this session.", EngineerIntent.SessionDebrief),
        new("66-debrief-alt", "幫我做一次賽後回顧，說主要問題。", "Give me a session debrief with the main issues.", EngineerIntent.SessionDebrief),
        new("67-brake-alt", "目前煞車偏比設定是多少？", "What is the current brake-balance setting?", EngineerIntent.BrakeBias),
        new("68-wing-alt", "設定檔裡裝的是多少度尾翼？", "What rear-wing angle is loaded in the setup?", EngineerIntent.RearWing),
        new("69-identity", "你能提供哪些賽車資訊？", "What race information can you help with?", EngineerIntent.EngineerIdentity),
        new("70-identity-alt", "你是做什麼的？", "What is your role as my engineer?", EngineerIntent.EngineerIdentity),
        new("71-gap-player-leader", "我和第一差多少？", "What's my gap to the leader?", EngineerIntent.ClassFieldQuery, "ahead"),
        new("72-gap-player-leader-alt", "我差第一名多少？", "How far behind P1 am I?", EngineerIntent.ClassFieldQuery, "ahead"),
        new("73-gap-leader-missing", "我和第一差多少？", "What's my gap to the leader?", EngineerIntent.ClassFieldQuery, "ahead", "missing-leader"),
        new("74-gap-leader-missing-alt", "我差第一名多少？", "How far behind P1 am I?", EngineerIntent.ClassFieldQuery, "ahead", "missing-leader"),
        new("75-pair-context", "第一和第二相差多少？", "What is the gap between P1 and P2?", EngineerIntent.ClassFieldQuery, "ahead"),
        new("76-lap-compare", "比較 P1 和 P12 的上一圈圈速。", "Compare the last lap times of P1 and P12.", EngineerIntent.ClassFieldQuery),
        new("77-followup-leader", "那 P12 呢，跟他上一圈比差多少？", "What about P12, how did his last lap compare with him?", EngineerIntent.ClassFieldQuery, "leader"),
        new("78-report-alt", "給我一份目前的賽況報告。", "Give me a current race status report.", EngineerIntent.SituationReport),
        new("79-F10", "按下 F10 賽況報告", "Press F10 for a situation report", EngineerIntent.SituationReport, Fixture: "f10"),
        new("80-auto-selection", "自動選擇目前最重要事件", "Automatically select the most important current event", EngineerIntent.SituationReport, Fixture: "auto"),
        new("81-repeat", "重複上一句。", "Repeat the last message.", EngineerIntent.Repeat, "ahead"),
        new("82-cancel", "取消。", "Cancel.", EngineerIntent.Cancel)
    ];
}
