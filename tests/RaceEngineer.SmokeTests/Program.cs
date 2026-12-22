using RaceEngineer.Application;
using RaceEngineer.Core;
using System.Net;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

var recordingAuditIndex = Array.FindIndex(args,
    value => value.Equals("--audit-recording", StringComparison.OrdinalIgnoreCase));
if (recordingAuditIndex >= 0)
{
    if (recordingAuditIndex + 1 >= args.Length)
    {
        Console.Error.WriteLine("--audit-recording requires a telemetry recording directory.");
        return 2;
    }
    return await RunRecordingAudit(args[recordingAuditIndex + 1]);
}

var historicalReplayIndex = Array.FindIndex(args,
    value => value.Equals("--replay-log-day", StringComparison.OrdinalIgnoreCase));
if (historicalReplayIndex >= 0)
{
    if (historicalReplayIndex + 1 >= args.Length ||
        !DateOnly.TryParse(args[historicalReplayIndex + 1], out var replayDay))
    {
        Console.Error.WriteLine("--replay-log-day requires a date in YYYY-MM-DD format.");
        return 2;
    }
    var replayLanguageIndex = Array.FindIndex(args,
        value => value.Equals("--replay-language", StringComparison.OrdinalIgnoreCase));
    var replayLanguage = replayLanguageIndex >= 0 && replayLanguageIndex + 1 < args.Length
        ? args[replayLanguageIndex + 1]
        : "en";
    return await RunHistoricalLogReplay(replayDay, Path.Combine(Environment.CurrentDirectory, ".local-data"),
        replayLanguage);
}

if (args.Contains("--live-poe-action-followup", StringComparer.OrdinalIgnoreCase))
    return await RunLiveActionFollowUp();
if (args.Contains("--live-poe-bilingual-compare", StringComparer.OrdinalIgnoreCase))
    return await BilingualComparison.RunAsync();
if (args.Contains("--live-poe-bilingual-functions", StringComparer.OrdinalIgnoreCase))
    return await BilingualComparison.RunAsync(fullCoverage: true);
if (args.Contains("--live-poe-bilingual-cross", StringComparer.OrdinalIgnoreCase))
    return await BilingualComparison.RunAsync(fullCoverage: true, crossInputs: true);
if (args.Contains("--live-poe-bilingual-e5", StringComparer.OrdinalIgnoreCase))
    return await BilingualComparison.RunAsync(fullCoverage: true, semanticFirst: true);
if (args.Contains("--offline-bilingual-500", StringComparer.OrdinalIgnoreCase))
    return await BilingualComparison.RunOfflineFiveHundredAsync();
if (args.Contains("--live-poe-forty", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeBilingualForty();
if (args.Contains("--live-poe-explicit-100", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeFuzzyHundred(true);
if (args.Contains("--live-poe-racing-explicit-100", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeRacingExplicitHundred();
if (args.Contains("--live-poe-fuzzy-100", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeFuzzyHundred();
if (args.Contains("--live-poe-corners", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeCornerAccuracy();
if (args.Contains("--live-poe-auto-zh", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeAutomaticReports("zh-HK");
if (args.Contains("--live-poe-sector-replay", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeSectorReplay();
if (args.Contains("--live-poe-auto", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeAutomaticReports("en");
if (args.Contains("--demo-auto-fuel", StringComparer.OrdinalIgnoreCase))
    return RunAutomaticFuelDemo();
if (args.Contains("--live-poe-race-memory-20", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeRaceMemoryTwenty();
if (args.Contains("--live-poe", StringComparer.OrdinalIgnoreCase) ||
    args.Contains("--live-poe-mixed", StringComparer.OrdinalIgnoreCase))
    return await RunLivePoeFuzzyConversation(args.Contains("--live-poe-mixed", StringComparer.OrdinalIgnoreCase));
if (args.Contains("--replay-sqlite", StringComparer.OrdinalIgnoreCase))
    return await DatabaseTests.Replay();

if (args.Contains("--stress-sqlite", StringComparer.OrdinalIgnoreCase))
    return await DatabaseTests.Stress();

if (args.Contains("--stress-race-memory", StringComparer.OrdinalIgnoreCase))
    return RunRaceMemoryStress();

var tests = new List<(string Name, Func<Task> Run)>
{
    ("AI provider presets, compatibility options and credential isolation", TestProviderPresets),
    ("Complete embedded persona across providers and request paths", TestEmbeddedPersona),
    ("Private C# semantic ranking and speech preparation", TestPrivateSpeechLogic),
    ("Direct inference IPC credentials and malformed response safety", TestDirectInferenceProtocol),
    ("Packaged asset paths and settings survive upgrade", TestPackagedSettings),
    ("Packaged first-run voice defaults and legacy opt-out migration", PackagedVoiceDefaultsTests.RunAsync),
    ("Simplified Chinese radio presentation and legacy language migration", TestSimplifiedChinese),
    ("Chinese intent routing", TestIntent),
    ("Repeated corner offtrack and incident limit warnings", TestDriverDisciplineWarnings),
    ("Incident SDK binary fields and unchanged tick", TestIncidentSdkFields),
    ("Preferred SDK lap/temperature fields, legacy fallback and reconnect", SdkPreferredFieldsTests.RunAsync),
    ("Chinese incident slang queries and missing/stale safety", TestIncidentSlangQueries),
    ("Repair SDK boolean fields and timers", TestRepairSdkFields),
    ("Corner ABS consecutive laps, exclusions and radio cooldown", TestCornerAbs),
    ("Presented report follow-up resolves rear identity and expires", TestReportFollowUp),
    ("Spoken correction reuses the topic with fresh facts", TestSpokenCorrection),
    ("Personal clean-sector trend and exclusions", TestPersonalSectorTrend),
    ("Session debrief uses bounded observed history", TestSessionDebrief),
    ("Suspected P-position transcription uses full model catalogue", TestSuspectedPositionTranscription),
    ("Historical query fallback and replay clock", TestHistoricalQueryFallback),
    ("Racing transcript normalization", TestRacingTranscriptNormalization),
    ("Fuel EWMA and range", TestFuel),
    ("Session remaining and stint status", TestSessionRemainingAndStint),
    ("Pace modes", TestPace),
    ("Adaptive pace windows and context isolation", TestAdaptivePaceWindows),
    ("Pace stint observation", TestPaceStintObservation),
    ("Statistical pace factors", TestStatisticalPaceFactors),
    ("Statistical pace provisional fallback", TestStatisticalPaceFallback),
    ("Opponent selection", TestOpponent),
    ("Opponent start-finish and lapped gaps", TestOpponentGaps),
    ("Multiclass opponent filtering", TestMulticlassOpponent),
    ("Same-class tyre switch pace", TestTyreSwitchPace),
    ("SessionInfo typed parsing", TestSessionInfo),
    ("Vehicle settings SDK, local queries and model unit guards", TestVehicleSettings),
    ("Bounded race intelligence and driver swaps", TestRaceIntelligenceStore),
    ("Player top-speed memory, 60 Hz peaks, bilingual queries and safety", TestTopSpeed),
    ("Prediction excludes yellow, first-observed, in-lap and out-lap samples", TestPredictionLapExclusions),
    ("Per-lap opponent gap compression", TestLapGapSummary),
    ("Net position, opponent issue, and faster-class traffic", TestPositionIntelligence),
    ("Practice pit benchmark recording and selection", TestPitBenchmark),
    ("AI request contract and allowed numbers", TestAiRequest),
    ("Voice Server telemetry contract", TestVoiceQueryContract),
    ("Voice Server endpoint transport policy", TestVoiceServerEndpointPolicy),
    ("AI number validation", TestNumberValidation),
    ("Selected driver names do not authorize unrelated race numbers", TestDriverNameNumberValidation),
    ("Model-enabled PTT rejects invented numbers", TestInventedNumberFallback),
    ("Model answer accepts sent snapshot numbers during telemetry drift", TestSentSnapshotNumberValidation),
    ("Retired fuel-save advice cannot be reintroduced by the model", TestRetiredFuelSaveAdvice),
    ("Next-stop refuel amount is locally authoritative", TestRefuelAmountAuthority),
    ("Model-enabled known PTT uses one direct call", TestEnglishRequest),
    ("Compound PTT selects and validates multiple local tools", TestCompoundMultiToolQuery),
    ("Accepted E5 intent locks the tool and retains provider wording", TestSemanticIntentHint),
    ("E5 first: ordinary rules cannot lock low-confidence requests", TestSemanticFirstRouting),
    ("E5 overrides keyword routing while retaining one provider call", TestSemanticPriorityAndWording),
    ("Bilingual numeric boundaries, scoped tools and metric-preserving follow-ups", RoutingRegressionTests.RunAsync),
    ("Unknown PTT retains the class field", TestUnknownRequestRetainsClassField),
    ("Provider JSON compatibility and local intent fallback", TestProviderCompatibilityAndFallback),
    ("App language governs all model paths and Chinese fallback wording", TestRadioReplyLanguage),
    ("Poe stream first-sentence safety", TestStreamingSentenceSafety),
    ("Bilingual TTS chunks preserve numbers and Chinese sentence boundaries", TestSpeechTextSegments),
    ("Single-call natural class-field query", TestSingleCallClassFieldQuery),
    ("Class-field direct-answer and stale-data guards", TestClassFieldSafetyGuards),
    ("Selected-car gap is resolved and calculated locally", TestSelectedCarGap),
    ("Player-to-position gap accepts omitted Chinese rank suffixes", TestPlayerPositionGap),
    ("Unknown weather remains unknown", TestUnknownWeather),
    ("Relative wind classification and stale guard", TestRelativeWind),
    ("Race prediction planner and first decision analyzers", TestDecisionArchitecture),
    ("Decision follow-up context and model reversal guard", TestDecisionContextAndModelGuard),
    ("Crew Chief landmark session corner comparison", TestCornerComparison),
    ("Rapid rear-car official-sector automatic report", TestAutomaticRearSectorReport),
    ("Stable adjacent-car changes and new rear-sector observation", TestAdjacentTraffic),
    ("Situation report scoring and stale guard", TestSituationReport),
    ("Automatic same-class pit-window report and cooldown", TestAutomaticPitReport),
    ("Situation report model wording and fallback", TestSituationReportModelWording),
    ("Critical fuel supersedes redundant pit timing in both report languages", TestCriticalFuelReportPriority),
    ("Finishing position is not a fuel-to-finish query", TestFinishingPositionRouting),
    ("Report actions guard full answers and streamed audio", TestReportActionPermissions),
    ("PTT follow-up context and report isolation", TestPttContext),
    ("Driver action follow-up cannot become engineer identity", TestDriverActionFollowUp),
    ("Subjective driver feedback dialogue and manual-control boundary", TestDriverFeedbackDialogue),
    ("AI clarification parsing, topic lifetime and fresh answers", TestClarificationDialogue),
    ("Model exchange request logging", TestModelExchangeLogging),
    ("Intel efficiency-core selection", TestEfficiencyCoreSelection),
    ("Offline orchestration", TestOrchestrator),
    ("Application interaction coordinator", TestInteractionCoordinator),
    ("Dual SQLite disk, join, driver ranking and replay", DatabaseTests.Storage),
    ("SQLite permission, budget and recovery", DatabaseTests.Guards),
    ("SQLite archive, reconnect, restart and incompatible file", DatabaseTests.Recovery),
    ("Dual SQLite radio evidence and fallback", DatabaseTests.Radio),
    ("SQLite flexible windows, trimmed means, grouped drivers and adjacent corners", DatabaseTests.FlexibleStatistics),
    ("SQLite player lap lists, units, validity and safe diagnostics", DatabaseTests.LapLists),
    ("Second-turn radio acknowledgements, timing and cancellation", DatabaseTests.Acknowledgements),
    ("Scheduled rear alert hysteresis and session reset", DatabaseTests.Reminder),
    ("60 Hz telemetry capture fan-out and failure isolation", TestTelemetryCapture),
    ("Real telemetry recording is versioned, private and replayable", TestTelemetryRecording),
    ("Eyes-free PTT audio cue generation", TestPttAudioCues),
    ("Confirmed iRacing tyre preparation commands", TestPitTireCommands),
    ("Automatic telemetry never falls back after a real session", TestTelemetrySourceIsolation),
    ("Simulation source", TestSimulation),
    ("Tyre radio uses Dry/Wet and retains diagnostic labels", TestTyrePresentation),
    ("Recorded demo timing, source isolation and unavailable files", TestRecordedDemo)
};
var failed = 0;
foreach (var test in tests)
{
    try { await test.Run(); Console.WriteLine($"PASS  {test.Name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL  {test.Name}: {ex.Message}"); }
}
Console.WriteLine($"\n{tests.Count - failed}/{tests.Count} smoke tests passed.");
return failed;

static Task TestSimplifiedChinese()
{
    var ui = RaceEngineer.App.UiLocalization.Get("zh-CN");
    Equal("工程师", ui.Engineer);
    Equal("等待遥测数据", ui.WaitingForTelemetry);
    Equal("应用设置", ui.ApplyModel);
    Equal("ENGINEER", RaceEngineer.App.UiLocalization.Get("en").Engineer);
    if (OperatingSystem.IsWindows())
    {
        Equal("赛道正在下雨，但路面仍大致干燥，留意抓地力。",
            RaceEngineer.App.ChineseRadioText.Format("賽道正在下雨，但路面仍大致乾燥，留意抓地力。", "zh-CN"));
        Equal("P1 1:36.050 2.8 秒 😀 干胎", RaceEngineer.App.ChineseRadioText.Format("P1 1:36.050 2.8 秒 😀 乾胎", "zh-CN"));
        Equal("Track is dry. P1 2.8", RaceEngineer.App.ChineseRadioText.Format("Track is dry. P1 2.8", "en"));
    }
    var directory = Path.Combine(Path.GetTempPath(), "race-language-" + Guid.NewGuid().ToString("N"));
    try
    {
        var store = new RaceEngineer.App.EngineerSettingsStore(directory);
        store.Save(new EngineerSettings { Language = "en", VoiceLanguage = "zh-HK", SttLanguage = "auto" });
        var migrated = new EngineerSettings(); store.LoadInto(migrated);
        Equal("en", migrated.Language); Equal("zh-CN", migrated.VoiceLanguage); Equal("auto", migrated.SttLanguage);
        store.Save(new EngineerSettings { Language = "zh-HK", VoiceLanguage = "en", SttLanguage = "zh-HK" });
        store.LoadInto(migrated);
        Equal("zh-CN", migrated.Language); Equal("en", migrated.VoiceLanguage); Equal("zh-CN", migrated.SttLanguage);
    }
    finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    return Task.CompletedTask;
}

static Task TestDirectInferenceProtocol()
{
    const string id = "synthetic-id";
    var result = RaceEngineer.App.JsonLineWorker.ParseResponse(Encoding.UTF8.GetBytes("{\"version\":\"1.0\",\"id\":\"synthetic-id\",\"ok\":true,\"result\":{\"value\":1}}"), id);
    Equal(1, result.GetProperty("value").GetInt32());
    foreach (var malformed in new[] { "not-json", "{}", "{\"version\":\"2.0\",\"id\":\"synthetic-id\",\"ok\":true,\"result\":{}}",
        "{\"version\":\"1.0\",\"id\":\"wrong\",\"ok\":true,\"result\":{}}", "{\"version\":\"1.0\",\"id\":\"synthetic-id\",\"ok\":false,\"error\":\"ValueError\"}" })
    {
        var rejected = false;
        try { RaceEngineer.App.JsonLineWorker.ParseResponse(Encoding.UTF8.GetBytes(malformed), id); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or IOException or InvalidDataException) { rejected = true; }
        True(rejected, "Malformed/mismatched worker response accepted");
    }
    const string syntheticVariable = "RACE_ENGINEER_SHARED_TOKEN";
    var previous = Environment.GetEnvironmentVariable(syntheticVariable);
    try
    {
        Environment.SetEnvironmentVariable(syntheticVariable, "synthetic-not-a-key");
        var start = RaceEngineer.App.JsonLineWorker.CreateStartInfo("python", Path.Combine(Path.GetTempPath(), "worker.py"));
        True(!start.Environment.ContainsKey(syntheticVariable), "Shared token forwarded to speech process");
        True(!start.Environment.ContainsKey("LLM_API_KEY"), "Provider key forwarded to speech process");
        True(!start.UseShellExecute && start.CreateNoWindow && start.ArgumentList[0] == "-I", "Worker not isolated/hidden");
    }
    finally { Environment.SetEnvironmentVariable(syntheticVariable, previous); }
    return Task.CompletedTask;
}

static Task TestPrivateSpeechLogic()
{
    Equal("第一名 上一圈 一分三十六点零五零秒，G T 三 A B S。", SpeechTextPreparation.Prepare("P1 上一圈 1:36.050，GT3 ABS。", "zh-CN", true));
    Equal("前车快零点一三秒。", SpeechTextPreparation.Prepare("前车快0.13秒。", "zh-CN", true));
    Equal("one minute thirty six point zero five zero", SpeechTextPreparation.Prepare("1:36.050", "en", false));
    Equal("minus zero point zero five", SpeechTextPreparation.Prepare("-0.05", "en", false));
    Equal("1:36.050", SpeechTextPreparation.Prepare("1:36.050", "zh-CN", false));
    var index = new SemanticIntentIndex(["CarAhead", "Weather", "CarAhead"], [[1f, 0f], [0f, 1f], [.9f, .1f]]);
    var result = index.Classify([1f, 0f]);
    Equal("CarAhead", result.Intent ?? "");
    Equal(2, result.Candidates.Count);
    True(result.Accepted && result.Margin > .9, "Private E5 max-per-label ranking changed");
    var ambiguous = new SemanticIntentIndex(["CarAhead", "Weather"], [[.9f, 0f], [.899f, 0f]]).Classify([1f, 0f]);
    True(!ambiguous.Accepted && ambiguous.Intent is null, "Ambiguous embedding was accepted");
    var missing = false;
    try { index.Classify([float.NaN, 0f]); } catch (ArgumentException) { missing = true; }
    True(missing, "Invalid semantic input was accepted");
    return Task.CompletedTask;
}

static async Task TestEmbeddedPersona()
{
    var normalized = EngineerPersonaPrompt.Text.Replace("\r\n", "\n").TrimEnd() + "\n";
    Equal("A20478DC0C46D21C9B03B561BACDBC3B3DCF24676CDA57CD20CFCC69635346EA",
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(normalized))));
    const string response = "{\"choices\":[{\"message\":{\"content\":\"{\\\"intent\\\":\\\"Weather\\\",\\\"answer\\\":\\\"Copy.\\\"}\"},\"finish_reason\":\"stop\"}]}";
    foreach (var name in new[] { "Poe", "DeepSeek", "Qwen", "Gemini", "Ollama", "OpenAI-Compatible" })
    foreach (var language in new[] { "zh-CN", "en" })
    {
        var handler = new StaticResponseHandler(response);
        using var http = new HttpClient(handler);
        var provider = new OpenAiCompatibleProvider(http, new EngineerSettings
        {
            Provider = name, BaseUrl = "http://localhost/v1", Model = "test"
        });
        void Check(string taskRule)
        {
            using var body = JsonDocument.Parse(handler.LastRequestBody!);
            var messages = body.RootElement.GetProperty("messages");
            Equal(2, messages.GetArrayLength());
            var system = messages[0].GetProperty("content").GetString()!;
            True(system.StartsWith(EngineerPersonaPrompt.Text, StringComparison.Ordinal), "Full persona omitted: " + name);
            Equal(1, system.Split(EngineerPersonaPrompt.Text, StringSplitOptions.None).Length - 1);
            True(system.IndexOf(taskRule, EngineerPersonaPrompt.Text.Length, StringComparison.OrdinalIgnoreCase) > 0,
                "Task instructions lost or reordered: " + name);
        }
        await provider.DetectIntentAsync("weather");
        Check("Reply ONLY JSON");
        var snapshot = Snapshot(3, 20, 96);
        var tools = new Dictionary<string, AiToolResult>
        { ["weather"] = new("get_weather", new Dictionary<string, object?>(), .9, []) };
        var plan = AiRequestFactory.CreateQueryPlan("weather", snapshot, language, tools);
        await provider.PlanQueryAsync(plan);
        Check("return ONLY JSON");
        var direct = AiRequestFactory.CreateQueryPlan("weather", snapshot, language, tools, localIntentHint: EngineerIntent.Weather);
        await provider.PlanQueryAsync(direct);
        Check("Return only the final spoken answer");
        var tool = new ToolResult("get_weather", new Dictionary<string, object?>(), [], snapshot.Timestamp, .9, []);
        var report = AiRequestFactory.Create("report", new(EngineerIntent.SituationReport, null, 1, "test"), tool, snapshot, language);
        await provider.FormatAnswerAsync(report);
        Check("local engine has already selected the report events");
        await provider.FormatAnswerStreamingAsync(report, _ => ValueTask.CompletedTask);
        Check("allowed_pit_actions");
    }
}

static async Task TestProviderPresets()
{
    const string response = "{\"choices\":[{\"message\":{\"content\":\"{\\\"intent\\\":\\\"Weather\\\"}\"},\"finish_reason\":\"stop\"}]}";
    var handler = new StaticResponseHandler(response);
    using var http = new HttpClient(handler);
    foreach (var name in new[] { "DeepSeek", "Qwen", "Gemini" })
    {
        var preset = AiProviderPresets.Find(name)!;
        True(preset.BaseUrl.StartsWith("https://", StringComparison.Ordinal), "Cloud preset is not HTTPS");
        var settings = new EngineerSettings { Provider = name, BaseUrl = preset.BaseUrl, Model = preset.Model, ApiKey = "fixture-" + name };
        var provider = new OpenAiCompatibleProvider(http, settings);
        Equal(EngineerIntent.Weather, (await provider.DetectIntentAsync("weather")).Intent);
        Equal(preset.BaseUrl + "/chat/completions", handler.LastRequestUri ?? "");
        Equal("Bearer fixture-" + name, handler.LastAuthorization ?? "");
        True(http.DefaultRequestHeaders.Authorization is null, "Session credential leaked into shared HTTP defaults");
        using var payload = JsonDocument.Parse(handler.LastRequestBody!);
        var body = payload.RootElement;
        Equal(preset.Model, body.GetProperty("model").GetString()!);
        Equal(2, body.GetProperty("messages").GetArrayLength());
        if (name == "DeepSeek") Equal("disabled", body.GetProperty("thinking").GetProperty("type").GetString()!);
        if (name == "Qwen") Equal(false, body.GetProperty("enable_thinking").GetBoolean());
        if (name == "Gemini") Equal("minimal", body.GetProperty("reasoning_effort").GetString()!);

        settings.ApiKey = "";
        await provider.DetectIntentAsync("weather");
        True(handler.LastAuthorization is null, "Previous provider's key survived an empty session key");

        const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"Copy.\"},\"finish_reason\":null}]}\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
        var streamHandler = new StreamingResponseHandler(sse);
        using var streamHttp = new HttpClient(streamHandler);
        var streamProvider = new OpenAiCompatibleProvider(streamHttp, settings);
        var snapshot = Snapshot(3, 20, 96);
        var tool = new ToolResult("get_weather", new Dictionary<string, object?>(), [], snapshot.Timestamp, .9, []);
        var request = AiRequestFactory.Create("weather", new(EngineerIntent.Weather, null, 1, "test"), tool, snapshot, "en");
        Equal("Copy.", await streamProvider.FormatAnswerStreamingAsync(request, _ => ValueTask.CompletedTask));
        using var streamBody = JsonDocument.Parse(streamHandler.LastRequestBody!);
        Equal(true, streamBody.RootElement.GetProperty("stream").GetBoolean());
        True(streamBody.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!
            .StartsWith(EngineerPersonaPrompt.Text, StringComparison.Ordinal), "Streaming request lost the complete persona");

        settings.Model = "custom-model";
        await provider.DetectIntentAsync("weather");
        using var custom = JsonDocument.Parse(handler.LastRequestBody!);
        True(!custom.RootElement.TryGetProperty("thinking", out _) &&
             !custom.RootElement.TryGetProperty("enable_thinking", out _) &&
             !custom.RootElement.TryGetProperty("reasoning_effort", out _), "Preset options leaked to an unverified custom model");
    }
    True(AiProviderPresets.Find("OpenAI-Compatible") is null, "Generic connection forced a vendor preset");
}

static async Task TestPackagedSettings()
{
    var root = Path.Combine(Path.GetTempPath(), "race-package-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var assets = Path.Combine(root, "voice-runtime");
    Directory.CreateDirectory(assets);
    foreach (var name in new[] { "python.exe", "melo.exe", "en.onnx", "ffmpeg.exe" })
        File.WriteAllText(Path.Combine(assets, name), name);
    Directory.CreateDirectory(Path.Combine(assets, "source"));
    Directory.CreateDirectory(Path.Combine(assets, "data"));
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("en.onnx")));
    File.WriteAllText(Path.Combine(assets, "package.json"), JsonSerializer.Serialize(new
    {
        schemaVersion = 1, runtimePython = "python.exe", englishModel = "en.onnx", ffmpeg = "ffmpeg.exe",
        sttEngine = "faster-whisper", sttModel = "models/faster-whisper-small",
        meloPython = "melo.exe", meloSource = "source", meloData = "data",
        integrity = new[] { new { path = "en.onnx", sha256 = hash } }
    }));
    var settings = new EngineerSettings { PttVirtualKey = 0x47, SubtitleOverlayLeft = 123,
        SubtitleOverlayScale = 1.2, VoiceLanguage = "en", LocalChineseTtsEngine = "melo" };
    RaceEngineer.App.PackagedVoiceAssets.Apply(settings, root);
    Equal("faster-whisper", settings.LocalSttEngine);
    Equal(Path.Combine(assets, "models", "faster-whisper-small"), settings.LocalWhisperModel);
    Equal(Path.Combine(assets, "en.onnx"), settings.LocalPiperEnglishModel);
    Equal(0x47, settings.PttVirtualKey);
    Equal(123d, settings.SubtitleOverlayLeft!.Value);
    Equal("en", settings.VoiceLanguage);
    await RaceEngineer.App.PackagedVoiceAssets.VerifyAsync(root);
    var store = new RaceEngineer.App.EngineerSettingsStore(Path.Combine(root, "user"));
    settings.ApiKey = "test-secret-must-not-be-saved";
    store.Save(settings);
    True(!File.ReadAllText(Path.Combine(root, "user", "settings.json")).Contains(settings.ApiKey), "A credential was persisted");
    var restored = new EngineerSettings();
    store.LoadInto(restored);
    Equal(settings.PttVirtualKey, restored.PttVirtualKey);
    Equal(settings.SubtitleOverlayScale, restored.SubtitleOverlayScale);
    Equal("melo", restored.LocalChineseTtsEngine);
    var chinesePiper = Path.Combine(assets, "zh.onnx");
    True(!RaceEngineer.App.PiperVoiceModel.IsAvailable(chinesePiper), "Missing Piper model accepted");
    File.WriteAllText(chinesePiper, "fixture");
    True(!RaceEngineer.App.PiperVoiceModel.IsAvailable(chinesePiper), "Piper without configuration accepted");
    File.WriteAllText(chinesePiper + ".json", "{}");
    True(RaceEngineer.App.PiperVoiceModel.IsAvailable(chinesePiper), "Complete Piper file pair rejected");
    True(!RaceEngineer.App.PiperVoiceModel.IsAvailable(""), "Empty Piper path accepted");
    True(!RaceEngineer.App.PiperVoiceModel.IsAvailable(chinesePiper + ".json"), "Non-model file accepted");
    restored.LocalChineseTtsEngine = "piper";
    restored.LocalPiperChineseModel = chinesePiper;
    store.Save(restored);
    var piperRestored = new EngineerSettings();
    store.LoadInto(piperRestored);
    Equal("piper", piperRestored.LocalChineseTtsEngine);
    Equal(chinesePiper, piperRestored.LocalPiperChineseModel);
    Equal(settings.LocalPiperEnglishModel, piperRestored.LocalPiperEnglishModel);
    True(RaceEngineer.App.RadioHotkeys.IsValidPair(0x75, 0x76), "F6/F7 bindings rejected");
    True(!RaceEngineer.App.RadioHotkeys.IsValidPair(0x75, 0x75), "Conflicting bindings accepted");
    True(!RaceEngineer.App.RadioHotkeys.IsValidPair(0x10, 0x79), "Modifier-only key accepted");
    var invalidKeys = new EngineerSettings { PttVirtualKey = 0, ReportVirtualKey = 0 };
    RaceEngineer.App.RadioHotkeys.Normalize(invalidKeys);
    True(RaceEngineer.App.RadioHotkeys.IsValidPair(invalidKeys.PttVirtualKey, invalidKeys.ReportVirtualKey), "Invalid saved bindings not repaired");
    invalidKeys.PttVirtualKey = invalidKeys.ReportVirtualKey = 0x79;
    RaceEngineer.App.RadioHotkeys.Normalize(invalidKeys);
    True(RaceEngineer.App.RadioHotkeys.IsValidPair(invalidKeys.PttVirtualKey, invalidKeys.ReportVirtualKey), "Conflicting saved F10 bindings not repaired");
    restored.PttVirtualKey = 0x75;
    restored.ReportVirtualKey = 0x76;
    store.Save(restored);
    var rebound = new EngineerSettings();
    store.LoadInto(rebound);
    Equal(0x75, rebound.PttVirtualKey);
    Equal(0x76, rebound.ReportVirtualKey);
    try { RaceEngineer.App.PackagedVoiceAssets.Resolve(assets, "../apikey.txt"); throw new Exception("Traversal was accepted"); }
    catch (InvalidDataException) { }
    File.WriteAllText(Path.Combine(assets, "en.onnx"), "corrupt");
    try { await RaceEngineer.App.PackagedVoiceAssets.VerifyAsync(root); throw new Exception("Corruption was accepted"); }
    catch (InvalidDataException) { }
}

static async Task<int> RunRecordingAudit(string directory)
{
    var fullPath = Path.GetFullPath(directory);
    if (!Directory.Exists(fullPath))
    {
        Console.Error.WriteLine($"Recording directory not found: {fullPath}");
        return 2;
    }

    var files = Directory.GetFiles(fullPath, "*-strategy.jsonl.gz")
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    if (files.Length == 0)
    {
        Console.Error.WriteLine("No strategy recording segments were found.");
        return 2;
    }

    var engine = new StrategyEngine();
    var statusCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var estimatedTransitions = new List<object>();
    string? previousEstimate = null;
    var frames = 0;
    var estimatedWhilePlayerOrOpponentPitting = 0;
    var estimatedWithUnknownFastRepairState = 0;
    var completedPitVisits = 0;
    var earlyPitVisits = 0;
    var unknownFastRepairPitVisits = 0;
    var firstObservedAlreadyPitting = 0;
    var corruptedFrames = 0;
    var corruptedSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var pitStates = new Dictionary<int, (bool OnPitRoad, int? EntryLap, int? EntryFastRepairs)>();
    DateTimeOffset? firstTimestamp = null;
    DateTimeOffset? lastTimestamp = null;

    foreach (var file in files)
    {
        await using var compressed = File.OpenRead(file);
        await using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (await reader.ReadLineAsync() is string line)
        {
            RaceSnapshot? snapshot;
            try
            {
                snapshot = JsonSerializer.Deserialize<RaceSnapshot>(line,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (JsonException)
            {
                // A recorder process can be stopped between writing the JSON value and
                // its newline. Preserve the recording and audit every complete frame.
                corruptedFrames++;
                corruptedSegments.Add(Path.GetFileName(file));
                continue;
            }
            if (snapshot is null) continue;
            frames++;
            firstTimestamp ??= snapshot.Timestamp;
            lastTimestamp = snapshot.Timestamp;

            var observedCars = snapshot.Opponents.Select(car =>
                    (car.CarIndex, car.OnPitRoad, car.Lap, car.FastRepairsUsed))
                .Append((CarIndex: snapshot.PlayerCarIndex, OnPitRoad: snapshot.OnPitRoad,
                    Lap: snapshot.Lap, FastRepairsUsed: snapshot.FastRepairsUsed));
            foreach (var car in observedCars)
            {
                if (!pitStates.TryGetValue(car.CarIndex, out var prior))
                {
                    pitStates[car.CarIndex] = (car.OnPitRoad,
                        car.OnPitRoad ? car.Lap : null,
                        car.OnPitRoad ? car.FastRepairsUsed : null);
                    if (car.OnPitRoad) firstObservedAlreadyPitting++;
                    continue;
                }
                var entryLap = prior.EntryLap;
                var entryFastRepairs = prior.EntryFastRepairs;
                if (!prior.OnPitRoad && car.OnPitRoad)
                {
                    entryLap = car.Lap;
                    entryFastRepairs = car.FastRepairsUsed;
                }
                else if (prior.OnPitRoad && !car.OnPitRoad)
                {
                    completedPitVisits++;
                    if (entryLap is null or <= 2) earlyPitVisits++;
                    if (entryFastRepairs is null || car.FastRepairsUsed is null)
                        unknownFastRepairPitVisits++;
                    entryLap = null;
                    entryFastRepairs = null;
                }
                pitStates[car.CarIndex] = (car.OnPitRoad, entryLap, entryFastRepairs);
            }

            var estimate = engine.AnalyzeRacePosition(snapshot).NetPosition;
            statusCounts[estimate.Status] = statusCounts.GetValueOrDefault(estimate.Status) + 1;
            if (estimate.Status != "estimated")
            {
                previousEstimate = null;
                continue;
            }

            if (snapshot.OnPitRoad || snapshot.Opponents.Any(car => car.OnPitRoad))
                estimatedWhilePlayerOrOpponentPitting++;
            if (snapshot.FastRepairsUsed is null || snapshot.Opponents.Any(car =>
                    car.FastRepairsUsed is null && car.ClassId == snapshot.PlayerClassId))
                estimatedWithUnknownFastRepairState++;

            var signature = $"{estimate.CurrentClassPosition}>{estimate.EstimatedNetClassPosition}:" +
                            $"{estimate.CarsAheadOwingCycle}:{estimate.CarsBehindOnAdvancedCycle}";
            if (signature == previousEstimate) continue;
            previousEstimate = signature;
            estimatedTransitions.Add(new
            {
                timestamp = snapshot.Timestamp,
                snapshot.Lap,
                currentClassPosition = estimate.CurrentClassPosition,
                estimatedNetClassPosition = estimate.EstimatedNetClassPosition,
                carsAheadOwingCycle = estimate.CarsAheadOwingCycle,
                carsBehindOnAdvancedCycle = estimate.CarsBehindOnAdvancedCycle,
                estimate.Confidence
            });
        }
    }

    Console.WriteLine(JsonSerializer.Serialize(new
    {
        recording = fullPath,
        segments = files.Length,
        frames,
        firstTimestamp,
        lastTimestamp,
        statusCounts,
        completedPitVisits,
        earlyPitVisits,
        unknownFastRepairPitVisits,
        firstObservedAlreadyPitting,
        corruptedFrames,
        corruptedSegments = corruptedSegments.OrderBy(value => value),
        estimatedTransitions,
        estimatedWhilePlayerOrOpponentPitting,
        estimatedWithUnknownFastRepairState,
        passed = estimatedWhilePlayerOrOpponentPitting == 0 &&
                 estimatedWithUnknownFastRepairState == 0
    }, new JsonSerializerOptions { WriteIndented = true }));
    return estimatedWhilePlayerOrOpponentPitting == 0 && estimatedWithUnknownFastRepairState == 0 ? 0 : 1;
}

static async Task<int> RunHistoricalLogReplay(DateOnly day, string localDataDirectory, string language)
{
    var diagnosticsPath = Path.Combine(localDataDirectory, "stt-diagnostics.jsonl");
    var tracesPath = Path.Combine(localDataDirectory, "traces.jsonl");
    var modelExchangesPath = Path.Combine(localDataDirectory, "model-exchanges.jsonl");
    var recordingsDirectory = Path.Combine(localDataDirectory, "telemetry-recordings");
    if (!File.Exists(diagnosticsPath) || !File.Exists(tracesPath) ||
        !File.Exists(modelExchangesPath) || !Directory.Exists(recordingsDirectory))
    {
        Console.Error.WriteLine("STT diagnostics, traces, or telemetry recordings are missing.");
        return 2;
    }

    var traceQuestions = new List<(DateTimeOffset Timestamp, string Question, string OldAnswer)>();
    foreach (var line in File.ReadLines(tracesPath))
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var timestamp = root.GetProperty("recordedAt").GetDateTimeOffset();
            if (DateOnly.FromDateTime(timestamp.Date) != day) continue;
            var reply = root.GetProperty("reply");
            traceQuestions.Add((timestamp,
                reply.GetProperty("Question").GetString() ?? "",
                reply.GetProperty("Answer").GetString() ?? ""));
        }
        catch (JsonException) { }
    }

    var sttEvents = new List<HistoricalSttEvent>();
    foreach (var line in File.ReadLines(diagnosticsPath))
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var timestamp = root.GetProperty("timestampUtc").GetDateTimeOffset();
            if (DateOnly.FromDateTime(timestamp.Date) != day) continue;
            var outcome = root.GetProperty("outcome").GetString() ?? "unknown";
            var confidence = root.TryGetProperty("confidenceApprox", out var confidenceElement) &&
                             confidenceElement.ValueKind == JsonValueKind.Number
                ? confidenceElement.GetDouble()
                : (double?)null;
            var nearest = outcome.Equals("success", StringComparison.OrdinalIgnoreCase)
                ? traceQuestions.MinBy(item => Math.Abs((item.Timestamp - timestamp).TotalSeconds))
                : default;
            var matched = nearest.Question is not null &&
                          Math.Abs((nearest.Timestamp - timestamp).TotalSeconds) <= 5;
            sttEvents.Add(new(timestamp, outcome,
                matched ? nearest.Question : null,
                matched ? nearest.OldAnswer : null,
                confidence));
        }
        catch (JsonException) { }
    }
    sttEvents.Sort((left, right) => left.Timestamp.CompareTo(right.Timestamp));

    var buttonReportEvents = new List<HistoricalButtonReportEvent>();
    foreach (var line in File.ReadLines(modelExchangesPath))
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var timestamp = root.GetProperty("TimestampUtc").GetDateTimeOffset();
            if (DateOnly.FromDateTime(timestamp.Date) != day ||
                !string.Equals(root.GetProperty("InteractionMode").GetString(), "button_report",
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(root.GetProperty("Stage").GetString(), "answer_wording",
                    StringComparison.OrdinalIgnoreCase))
                continue;
            buttonReportEvents.Add(new(timestamp,
                root.TryGetProperty("ResponseText", out var response) && response.ValueKind == JsonValueKind.String
                    ? response.GetString()
                    : null,
                root.GetProperty("Outcome").GetString() ?? "unknown"));
        }
        catch (JsonException) { }
    }
    buttonReportEvents.Sort((left, right) => left.Timestamp.CompareTo(right.Timestamp));

    var strategy = new StrategyEngine();
    var router = new LocalIntentRouter();
    var replayClock = DateTimeOffset.MinValue;
    var orchestrator = new RaceEngineerOrchestrator(strategy, router, new LocalTemplateAiProvider(router), utcNow: () => replayClock);
    var reports = new SituationReportEngine(strategy, () => replayClock);
    var replayedStt = new List<object>();
    var replayedButtonReports = new List<object>();
    var automaticReports = new List<object>();
    var forwardHazardCandidates = new List<object>();
    var observedForwardHazards = new HashSet<string>(StringComparer.Ordinal);
    var personalTrends = new List<object>();
    var sessionDebriefs = new Dictionary<string, object>();
    var correctionProbes = new List<object>();
    var nextSttIndex = 0;
    var nextButtonReportIndex = 0;
    var corruptedFrames = 0;
    var positionFramesReplayed = 0L;
    var positionFramesWithBrakeAndAbs = 0L;
    var sectorTimingStatuses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var freshSectorComparisons = 0;
    var sectorComparisonsAboveThreshold = 0;
    var sectorAutomaticCandidates = 0;
    double? maximumSectorGainSeconds = null;
    string? sessionKey = null;
    RaceSnapshot? previousSnapshot = null;

    var recordingFiles = Directory.GetDirectories(recordingsDirectory)
        .Where(path => Path.GetFileName(path).StartsWith(day.ToString("yyyyMMdd"), StringComparison.OrdinalIgnoreCase))
        .SelectMany(path => Directory.GetFiles(path, "*-strategy.jsonl.gz"))
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    foreach (var file in recordingFiles)
    {
        var positionFile = file.Replace("-strategy.jsonl.gz", "-positions.jsonl.gz", StringComparison.OrdinalIgnoreCase);
        await using var positionCompressed = File.Exists(positionFile) ? File.OpenRead(positionFile) : null;
        await using var positionGzip = positionCompressed is null
            ? null
            : new GZipStream(positionCompressed, CompressionMode.Decompress);
        using var positionReader = positionGzip is null ? null : new StreamReader(positionGzip);
        var nextPosition = positionReader is null ? null : await ReadNextPositionFrameAsync(positionReader);

        await using var compressed = File.OpenRead(file);
        await using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (await reader.ReadLineAsync() is string line)
        {
            RaceSnapshot? snapshot;
            try
            {
                snapshot = JsonSerializer.Deserialize<RaceSnapshot>(line,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (JsonException)
            {
                corruptedFrames++;
                continue;
            }
            if (snapshot is null || snapshot.IsSimulated) continue;

            while (nextPosition is not null && nextPosition.Timestamp <= snapshot.Timestamp)
            {
                strategy.ObserveCornerSegments(MergePositionFrame(snapshot, nextPosition));
                positionFramesReplayed++;
                if (nextPosition.Brake.HasValue && nextPosition.BrakeAbsActive.HasValue) positionFramesWithBrakeAndAbs++;
                nextPosition = positionReader is null ? null : await ReadNextPositionFrameAsync(positionReader);
            }

            var currentSessionKey = $"{snapshot.SubSessionId}:{snapshot.SessionId}:{snapshot.TrackCode}";
            if (!string.Equals(sessionKey, currentSessionKey, StringComparison.Ordinal))
            {
                sessionKey = currentSessionKey;
                reports.ResetSession();
            }

            replayClock = snapshot.Timestamp;
            strategy.Observe(snapshot);
            while (nextSttIndex < sttEvents.Count && sttEvents[nextSttIndex].Timestamp <= snapshot.Timestamp)
            {
                var stt = sttEvents[nextSttIndex++];
                if (!stt.Outcome.Equals("success", StringComparison.OrdinalIgnoreCase) || stt.Question is null)
                {
                    replayedStt.Add(new
                    {
                        timestamp = stt.Timestamp,
                        stt.Outcome,
                        stt.Confidence,
                        question = (string?)null,
                        oldAnswer = (string?)null,
                        newAnswer = (string?)null
                    });
                    continue;
                }

                var selectedSnapshot = previousSnapshot is not null &&
                    Math.Abs((previousSnapshot.Timestamp - stt.Timestamp).TotalMilliseconds) <
                    Math.Abs((snapshot.Timestamp - stt.Timestamp).TotalMilliseconds)
                    ? previousSnapshot
                    : snapshot;
                var normalizedQuestion = RacingTranscriptNormalizer.Normalize(stt.Question);
                var reply = await orchestrator.AskAsync(normalizedQuestion, selectedSnapshot,
                    useModelForWording: false, language: language);
                if (normalizedQuestion == "批问上一圈速")
                {
                    var probe = new RaceEngineerOrchestrator(strategy, router, new LocalTemplateAiProvider(router), utcNow: () => replayClock);
                    await probe.AskAsync(normalizedQuestion, selectedSnapshot, false, language);
                    var correction = await probe.AskAsync("我说的是P1", selectedSnapshot, false, language);
                    correctionProbes.Add(new { timestamp = selectedSnapshot.Timestamp, originalQuestion = normalizedQuestion,
                        correction = "我说的是P1", resolvedQuestion = correction.Question, answer = correction.Answer, facts = correction.ToolResult.Fields });
                }
                replayedStt.Add(new
                {
                    timestamp = stt.Timestamp,
                    stt.Outcome,
                    stt.Confidence,
                    question = stt.Question,
                    normalizedQuestion,
                    oldAnswer = stt.OldAnswer,
                    newIntent = reply.Decision.Intent.ToString(),
                    newTool = reply.ToolResult.ToolName,
                    toolFields = reply.ToolResult.Fields,
                    toolWarnings = reply.ToolResult.Warnings,
                    newAnswer = reply.Answer
                });
            }

            while (nextButtonReportIndex < buttonReportEvents.Count &&
                   buttonReportEvents[nextButtonReportIndex].Timestamp <= snapshot.Timestamp)
            {
                var button = buttonReportEvents[nextButtonReportIndex++];
                var selectedSnapshot = previousSnapshot is not null &&
                    Math.Abs((previousSnapshot.Timestamp - button.Timestamp).TotalMilliseconds) <
                    Math.Abs((snapshot.Timestamp - button.Timestamp).TotalMilliseconds)
                    ? previousSnapshot
                    : snapshot;
                replayClock = selectedSnapshot.Timestamp;
                var report = reports.Build(selectedSnapshot, language);
                replayedButtonReports.Add(new
                {
                    timestamp = button.Timestamp,
                    lap = selectedSnapshot.Lap,
                    classPosition = selectedSnapshot.ClassPosition,
                    onPitRoad = selectedSnapshot.OnPitRoad,
                    lastLapSeconds = selectedSnapshot.LastLapSeconds,
                    bestLapSeconds = selectedSnapshot.BestLapSeconds,
                    trackWetness = selectedSnapshot.Weather.TrackWetness.ToString(),
                    oldOutcome = button.Outcome,
                    oldAnswer = button.OldAnswer,
                    events = report.SelectedItems.Select(item => item.EventType).ToArray(),
                    topCandidates = report.RankedCandidates.Take(3).Select(item => new
                    {
                        item.EventType,
                        item.Score,
                        item.Confidence,
                        item.Metric
                    }).ToArray(),
                    newAnswer = report.Answer
                });
                replayClock = snapshot.Timestamp;
            }

            var sectorTiming = strategy.CompareLatestSectorBehind(snapshot);
            sectorTimingStatuses[sectorTiming.Status] =
                sectorTimingStatuses.GetValueOrDefault(sectorTiming.Status) + 1;
            if (sectorTiming.CompletedAt is DateTimeOffset sectorCompleted &&
                snapshot.Timestamp - sectorCompleted is { TotalSeconds: >= 0 and <= 8 })
            {
                freshSectorComparisons++;
                if (sectorTiming.OpponentGainSeconds is double sectorGain)
                {
                    maximumSectorGainSeconds = maximumSectorGainSeconds is double maximum
                        ? Math.Max(maximum, sectorGain) : sectorGain;
                    if (sectorGain >= .25) sectorComparisonsAboveThreshold++;
                }
            }
            var automatic = reports.BuildAutomatic(snapshot, language);
            sectorAutomaticCandidates += automatic.RankedCandidates.Count(item => item.EventType == "sector_loss_behind");
            foreach (var hazard in automatic.RankedCandidates.Where(item => item.EventType == "forward_incident"))
            {
                var signature = $"{sessionKey}:{hazard.Facts.GetValueOrDefault("opponent_car_index")}:" +
                                $"{hazard.Facts.GetValueOrDefault("risk_episode_id")}";
                if (!observedForwardHazards.Add(signature)) continue;
                forwardHazardCandidates.Add(new
                {
                    timestamp = snapshot.Timestamp,
                    lap = snapshot.Lap,
                    selected = automatic.SelectedItems.Contains(hazard),
                    answer = hazard.Message,
                    facts = hazard.Facts
                });
            }
            if (automatic.SelectedItems.Count > 0)
            {
                automaticReports.Add(new
                {
                    timestamp = snapshot.Timestamp,
                    lap = snapshot.Lap,
                    classPosition = snapshot.ClassPosition,
                    events = automatic.SelectedItems.Select(item => item.EventType).ToArray(),
                    selectedItems = automatic.SelectedItems,
                    answer = automatic.Answer
                });
            }
            if (previousSnapshot is null || previousSnapshot.Lap != snapshot.Lap)
            {
                var trend = strategy.Execute(new(EngineerIntent.PersonalSectorTrend, null, 1, "replay-probe"), snapshot);
                personalTrends.Add(new { timestamp = snapshot.Timestamp, lap = snapshot.Lap,
                    answer = LocalTemplateAiProvider.Format(trend, language), facts = trend.Fields });
            }
            previousSnapshot = snapshot;
        }

        while (nextPosition is not null && previousSnapshot is not null)
        {
            strategy.ObserveCornerSegments(MergePositionFrame(previousSnapshot, nextPosition));
            positionFramesReplayed++;
            nextPosition = positionReader is null ? null : await ReadNextPositionFrameAsync(positionReader);
        }
        if (previousSnapshot is not null)
        {
            var debrief = strategy.Execute(new(EngineerIntent.SessionDebrief, null, 1, "replay-probe"), previousSnapshot);
            sessionDebriefs[$"{previousSnapshot.SubSessionId}:{previousSnapshot.SessionId}:{previousSnapshot.SessionName}:{previousSnapshot.SessionType}"] =
                new { timestamp = previousSnapshot.Timestamp, session = previousSnapshot.SessionType,
                    answer = LocalTemplateAiProvider.Format(debrief, language), facts = debrief.Fields };
        }
    }

    while (nextSttIndex < sttEvents.Count)
    {
        var stt = sttEvents[nextSttIndex++];
        replayedStt.Add(new
        {
            timestamp = stt.Timestamp,
            stt.Outcome,
            stt.Confidence,
            question = stt.Question,
            oldAnswer = stt.OldAnswer,
            newAnswer = (string?)null,
            reason = "No matching recorded telemetry snapshot."
        });
    }

    Console.WriteLine(JsonSerializer.Serialize(new
    {
        day,
        language,
        recordingSegments = recordingFiles.Length,
        positionFramesReplayed,
        positionFramesWithBrakeAndAbs,
        corruptedFrames,
        sectorTimingDiagnostics = new
        {
            statuses = sectorTimingStatuses,
            freshSectorComparisons,
            sectorComparisonsAboveThreshold,
            maximumSectorGainSeconds,
            sectorAutomaticCandidates
        },
        sttEvents = replayedStt,
        correctionProbes,
        personalTrends,
        sessionDebriefs = sessionDebriefs.Values,
        buttonReports = replayedButtonReports,
        forwardHazardCandidates,
        automaticReports
    }, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

static async Task TestSpokenCorrection()
{
    var now = DateTimeOffset.UtcNow;
    var snapshot = Snapshot(5, 30, 96) with { Timestamp = now, ClassPosition = 1 };
    var app = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), new LocalTemplateAiProvider(new()),
        () => snapshot, () => now);
    await app.AskAsync("批问上一圈速", snapshot, false);
    now = now.AddSeconds(5);
    snapshot = snapshot with { Timestamp = now, LastLapSeconds = 94.7 };
    var corrected = await app.AskAsync("我说的是P1", snapshot, false);
    Equal(EngineerIntent.ClassFieldQuery, corrected.Decision.Intent);
    True(corrected.Answer.Contains("1:34.700"), "Correction must calculate from current facts");
    True(!corrected.Answer.Contains("1:36.000"), "Previous race numbers must not be reused");
    now = now.AddSeconds(46);
    Equal("correction_clarification", (await app.AskAsync("我说的是P1", snapshot, false)).ToolResult.ToolName);
    True(PttCorrectionResolver.Resolve("我说的是P1", "比较P2和P3的圈速") is null, "Two targets require clarification");
    True(PttCorrectionResolver.Resolve("我说的是P1", "还剩多少油") is null, "A target cannot replace an unrelated fuel question");
    Equal("What was the car behind last lap?", PttCorrectionResolver.Resolve("I meant the car behind", "What was the car ahead last lap?")!);
    var empty = new RaceEngineerOrchestrator(new StrategyEngine(), new(), new LocalTemplateAiProvider(new()));
    Equal("correction_clarification", (await empty.AskAsync("I meant P1", snapshot, false)).ToolResult.ToolName);
}

static Task TestPersonalSectorTrend()
{
    var origin = DateTimeOffset.UtcNow;
    RaceSnapshot At(double elapsed, bool traffic = false, bool yellow = false)
    {
        var lap = 1;
        var within = elapsed;
        while (within >= 90 + lap * .4) { within -= 90 + lap * .4; lap++; }
        var first = 30 + lap * .4;
        var distance = within < first ? within / first / 3 : within < first + 30
            ? 1d / 3 + (within - first) / 90 : 2d / 3 + (within - first - 30) / 90;
        return Snapshot(lap, 30, 90 + (lap - 1) * .4) with { Timestamp = origin.AddSeconds(elapsed),
            SessionId = 555, PlayerCarIndex = 0, LapDistance = distance, TrackSurface = 3,
            SectorStartPercentages = [0, 1d / 3, 2d / 3], SessionFlags = yellow && lap == 3 ? 8 : 0,
            Opponents = traffic && lap == 3 ? [new(7, 1, 1, lap, distance, 1, 90, false)] : [] };
    }
    var tracker = new SectorTimingComparisonTracker();
    var trafficTracker = new SectorTimingComparisonTracker();
    var yellowTracker = new SectorTimingComparisonTracker();
    var pitTracker = new SectorTimingComparisonTracker();
    var offTrackTracker = new SectorTimingComparisonTracker();
    for (var tick = 0; tick <= 370 * 60; tick++)
    {
        tracker.Observe(At(tick / 60d));
        trafficTracker.Observe(At(tick / 60d, traffic: true));
        yellowTracker.Observe(At(tick / 60d, yellow: true));
        var current = At(tick / 60d);
        pitTracker.Observe(current with { OnPitRoad = current.Lap == 3 });
        offTrackTracker.Observe(current with { TrackSurface = current.Lap == 3 ? 0 : 3 });
    }
    var trend = tracker.ComparePersonal(At(370));
    Equal("worsening", trend.Status);
    Equal(1, trend.SectorNumber!.Value);
    True(trend.LossSeconds is > .79 and < .81, "Three clean laps should show 0.8 seconds of sector loss");
    Equal("collecting", trafficTracker.ComparePersonal(At(370)).Status);
    Equal("collecting", yellowTracker.ComparePersonal(At(370)).Status);
    Equal("collecting", pitTracker.ComparePersonal(At(370)).Status);
    Equal("collecting", offTrackTracker.ComparePersonal(At(370)).Status);
    Equal("sector_metadata_unavailable", new SectorTimingComparisonTracker().ComparePersonal(At(370)).Status);
    Equal("unavailable", tracker.ComparePersonal(At(370) with { DataAge = TimeSpan.FromSeconds(1) }).Status);
    tracker.Observe(At(371) with { SessionId = 556 });
    Equal("collecting", tracker.ComparePersonal(At(371) with { SessionId = 556 }).Status);
    return Task.CompletedTask;
}

static Task TestSessionDebrief()
{
    var memory = new RaceIntelligenceStore();
    var initial = Snapshot(1, 50, 96) with { Timestamp = DateTimeOffset.UtcNow, SessionId = 100,
        ClassPosition = 8, TrackSurface = 3, PlayerCarIndex = 0 };
    True(SessionDebriefService.Build(memory, initial).Fields["observed_first_lap"] is null, "Missing history must remain unknown");
    memory.Observe(initial);
    var later = initial with { Timestamp = initial.Timestamp.AddSeconds(96), Lap = 2, ClassPosition = 6 };
    memory.Observe(later);
    var result = SessionDebriefService.Build(memory, later);
    memory.Observe(later with { Timestamp = later.Timestamp.AddSeconds(1), Lap = -1 });
    Equal(8, Convert.ToInt32(SessionDebriefService.Build(memory, later).Fields["observed_first_class_position"]));
    Equal(8, Convert.ToInt32(result.Fields["observed_first_class_position"]));
    Equal(6, Convert.ToInt32(result.Fields["observed_last_class_position"]));
    True(LocalTemplateAiProvider.Format(result).Contains("觀察到"), "Debrief must not claim official finishing positions");
    var strategy = new StrategyEngine();
    strategy.Observe(initial);
    strategy.Observe(later);
    strategy.Observe(later with { Timestamp = later.Timestamp.AddSeconds(1), Lap = -1 });
    var preserved = strategy.Execute(new(EngineerIntent.SessionDebrief, null, 1, "test"), later);
    Equal(8, Convert.ToInt32(preserved.Fields["observed_first_class_position"]));
    memory.Observe(later with { Timestamp = later.Timestamp.AddSeconds(1), SessionId = 101, ClassPosition = 3 });
    Equal(3, Convert.ToInt32(SessionDebriefService.Build(memory, later).Fields["observed_first_class_position"]));
    return Task.CompletedTask;
}

static async Task TestHistoricalQueryFallback()
{
    var router = new LocalIntentRouter();
    var snapshot = Snapshot(6, 30, 96) with
    {
        Timestamp = new DateTimeOffset(2026, 8, 30, 13, 30, 0, TimeSpan.Zero),
        ClassPosition = 1, SessionType = "Qualify"
    };
    var now = snapshot.Timestamp;
    var app = new RaceEngineerOrchestrator(new StrategyEngine(), router, new LocalTemplateAiProvider(router), utcNow: () => now);
    foreach (var question in new[] { "头车现在的圈速", "P1 圈速是多少" })
    {
        var reply = await app.AskAsync(question, snapshot, false);
        Equal("query_class_cars", reply.ToolResult.ToolName);
        True(reply.Answer.Contains("1:36.000"), reply.Answer);
    }
    foreach (var question in new[] { "现在第一的圈数是多少", "P 一现在的圈数" })
    {
        var reply = await app.AskAsync(question, snapshot, false);
        True(reply.Answer.Contains("第 6 圈"), reply.Answer);
    }
    foreach (var question in new[] { "现在是排位赛吗？", "我们车队目前的圈数" })
    {
        var reply = await app.AskAsync(question, snapshot, false);
        Equal(EngineerIntent.SessionStatus, reply.Decision.Intent);
        True(reply.Answer.Contains("排位賽"), reply.Answer);
    }
    now = snapshot.Timestamp.AddSeconds(1);
    var stale = await app.AskAsync("头车现在的圈速", snapshot, false);
    True(!stale.Answer.Contains("1:36.000"), "Replay clock must still enforce the live freshness boundary");
    True(LocalExplicitQuery.TryExecute("批问上一圈速", snapshot, snapshot.Timestamp) is null, "Do not guess corrupted transcripts");
    True(LocalExplicitQuery.TryExecute("头车圈速比P2快多少", snapshot, snapshot.Timestamp) is null, "Do not reduce a comparison to a single car");
    var absent = LocalExplicitQuery.TryExecute("头车现在的圈速", snapshot with { ClassPosition = null, Opponents = [] }, snapshot.Timestamp)!;
    True(LocalTemplateAiProvider.Format(absent).Contains("未能找到"), "Missing leader must stay unknown");
    var missing = LocalExplicitQuery.TryExecute("头车现在的圈速", snapshot with { LastLapSeconds = null }, snapshot.Timestamp)!;
    True(LocalTemplateAiProvider.Format(missing).Contains("尚未取得"), "Missing lap must not say data found");
    var pace = new ToolResult("get_car_ahead", new Dictionary<string, object?> { ["gap_seconds"] = 2.2, ["relative_pace_seconds_per_lap"] = null }, [], snapshot.Timestamp, .3, []);
    var missingPaceAnswer = LocalTemplateAiProvider.Format(pace);
    True(missingPaceAnswer.Contains("前車") && missingPaceAnswer.Contains("2.2") && missingPaceAnswer.Contains("不能判斷誰更快"),
        "Missing pace must preserve the gap and state that the speed comparison is unavailable");
    var emptyPace = pace with { ToolName = "get_pace_target", Fields = new Dictionary<string, object?>() };
    True(LocalTemplateAiProvider.Format(emptyPace).Contains("沒有可靠的圈速資料"), "Missing facts must not be reported as unknown intent");
}

static async Task TestSuspectedPositionTranscription()
{
    var snapshot = Snapshot(6, 30, 96) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        Opponents = [new(7, 1, 1, 6, .8, 3.2, 95.4, false, "GT3", CarNumber: "77", DriverName: "Leader")]
    };
    var plan = new AiQueryPlan(EngineerIntent.ClassFieldQuery, null,
        [new(7, ["class_position", "last_lap"])], "P1 last lap 1:35.400.", .9, "Fake");
    var provider = new FakeProvider("unused", plan);
    var app = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), provider,
        () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
    var reply = await app.AskAsync("批问上一圈速", snapshot, true, "en");
    Equal(EngineerIntent.ClassFieldQuery, reply.Decision.Intent);
    True(provider.LastPlanRequest?.SameClassCars.Any(car => car.ClassPosition == 1) == true,
        "A suspected P-position transcription must include the compact class field for Poe.");
    True(provider.LastPlanRequest?.AvailableTools.Count > 1,
        "A suspected P-position transcription must not be locked to pace_race.");

    var ordinaryProvider = new FakeProvider("unused", new(EngineerIntent.PaceTarget, PaceMode.Race, [], "Hold pace.", .9, "Fake", SelectedTools: ["pace_race"]));
    var ordinary = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), ordinaryProvider,
        () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
    await ordinary.AskAsync("上一圈圈速", snapshot, true, "en");
    Equal(1, ordinaryProvider.LastPlanRequest!.AvailableTools.Count);
    True(ordinaryProvider.LastPlanRequest.AvailableTools.ContainsKey("pace_race"),
        "A normal pace question must retain the low-latency narrow request.");
}

static Task TestIntent()
{
    var r = new LocalIntentRouter();
    True(!Enum.IsDefined(typeof(EngineerIntent), 2), "The retired numeric fuel-strategy contract must remain invalid");
    Equal(3, (int)EngineerIntent.PaceTarget);
    Equal(EngineerIntent.CarAhead, r.Detect("Front car distance").Intent);
    Equal(EngineerIntent.CarAhead, r.Detect("How far is the car in front?").Intent);
    Equal(EngineerIntent.CarAhead, r.Detect("What's the front gap?").Intent);
    Equal(EngineerIntent.SituationReport, r.Detect("現在什麼情況").Intent);
    Equal(EngineerIntent.SituationReport, r.Detect("What's the current situation?").Intent);
    Equal(EngineerIntent.SituationReport, r.Detect("Give me a status report").Intent);
    Equal(EngineerIntent.Weather, r.Detect("賽道狀況").Intent);
    Equal(EngineerIntent.Weather, r.Detect("赛道情况").Intent);
    Equal(EngineerIntent.Weather, r.Detect("Track condition").Intent);
    Equal(EngineerIntent.CarAhead, r.Detect("前車現在是甚麼 pace？").Intent);
    Equal(EngineerIntent.CarAhead, r.Detect("目前前車距離是多少？").Intent);
    var numberedCorner = r.Detect(RacingTranscriptNormalizer.Normalize("十一号玩前车比我们快吗"));
    Equal(EngineerIntent.CornersAhead, numberedCorner.Intent);
    Equal(11, numberedCorner.RequestedCornerNumber ?? -1);
    Equal(EngineerIntent.Damage, r.Detect("目前車輛是否有損傷或必要維修？").Intent);
    Equal(EngineerIntent.Damage, r.Detect("当前车辆是否有损伤或必要维修？").Intent);
    Equal(EngineerIntent.Damage, r.Detect("當前車輛有沒有損傷？").Intent);
    True(r.Detect("目前車輛狀況如何？").Intent != EngineerIntent.CarAhead,
        "Current-vehicle wording was incorrectly parsed as the car ahead");
    Equal(EngineerIntent.ClassFieldQuery, r.Detect("P11現在圈速多少？").Intent);
    Equal(EngineerIntent.ClassFieldQuery,
        r.Detect(RacingTranscriptNormalizer.Normalize("P一圈速是多少？")).Intent);
    Equal(EngineerIntent.ClassFieldQuery, r.Detect("What was P1's last lap?").Intent);
    Equal(EngineerIntent.FuelStatus, r.Detect("還有多少油，要不要慳油？").Intent);
    Equal(EngineerIntent.FuelStatus, r.Detect("Need to save fuel?").Intent);
    Equal(EngineerIntent.FuelStatus, r.Detect("How much oil is left?").Intent);
    Equal(EngineerIntent.FuelStatus, r.Detect("Oil").Intent);
    Equal(EngineerIntent.FuelStatus, r.Detect("流量检测").Intent);
    Equal(EngineerIntent.SessionRemaining, r.Detect("离比赛结束还有多少圈").Intent);
    Equal(EngineerIntent.SessionRemaining, r.Detect("剩余圈").Intent);
    Equal(EngineerIntent.StintStatus, r.Detect("我这个 steam 跑了多少圈").Intent);
    Equal(EngineerIntent.Weather, r.Detect("report trap temperature").Intent);
    Equal(EngineerIntent.Weather, r.Detect("下一道情况").Intent);
    Equal(EngineerIntent.Unknown, r.ResolveSemanticCandidates("汇报车辆损伤情况", r.Detect("汇报车辆损伤情况"),
        [new(EngineerIntent.SituationReport, .86), new(EngineerIntent.Repairs, .84)], true).Intent);
    Equal(EngineerIntent.Unknown, r.ResolveSemanticCandidates("ambiguous", r.Detect("ambiguous"),
        [new(EngineerIntent.Weather, .86), new(EngineerIntent.SituationReport, .855)], false).Intent);
    Equal(EngineerIntent.PitWindow, r.ResolveSemanticCandidates("Who stops soon?", r.Detect("Who stops soon?"),
        [new(EngineerIntent.PitWindow, .91), new(EngineerIntent.ShouldPit, .87)], true).Intent);
    Equal(EngineerIntent.RefuelAmount, r.Detect("那下次進站應該加多少油").Intent);
    Equal(EngineerIntent.RefuelAmount, r.Detect("How much fuel should we add at the next stop?").Intent);
    string[] fuzzyRefuelAmountQuestions =
    [
        "下次停站油槍得灌多少？",
        "進去那趟要補幾多油才夠？",
        "How much do you want in the tank at the next stop?",
        "What fuel number are we putting in when I box?",
        "next stop 要 add 多少 fuel？"
    ];
    foreach (var question in fuzzyRefuelAmountQuestions)
    {
        var refuelDecision = r.Detect(question);
        Equal(EngineerIntent.RefuelAmount, refuelDecision.Intent);
        True(r.ShouldConsultSemantic(question, refuelDecision),
            $"An ordinary refuel question bypassed E5: {question}");
    }
    Equal(EngineerIntent.FuelStatus, r.Detect("How much fuel is left?").Intent);
    Equal(EngineerIntent.FuelStatus, r.Detect("油箱還有多少油？").Intent);
    Equal(EngineerIntent.ShouldPit, r.Detect("Should we pit now?").Intent);
    var ambiguousFuelStop = "下一次進站要入幾多公升？";
    var broadRule = r.Detect(ambiguousFuelStop);
    Equal(EngineerIntent.RefuelAmount, broadRule.Intent);
    True(r.ShouldConsultSemantic(ambiguousFuelStop, broadRule), "An explicit refuel-amount phrase must still consult E5");
    Equal(EngineerIntent.RefuelAmount, r.ResolveSemantic(ambiguousFuelStop, broadRule,
        new(EngineerIntent.RefuelAmount, null, .91, "local-semantic")).Intent);
    Equal(EngineerIntent.ShouldPit, r.ResolveSemantic("Should we pit now?", r.Detect("Should we pit now?"),
        new(EngineerIntent.ShouldPit, null, .91, "local-semantic")).Intent);
    True(r.ShouldConsultSemantic("What is the gap ahead?", r.Detect("What is the gap ahead?")),
        "An explicit front-gap query bypassed E5");
    var fuzzyFuel = "油看著不多了，我還能賴在外面一圈不？";
    var fuzzyFuelRule = r.Detect(fuzzyFuel);
    Equal(EngineerIntent.FuelStatus, fuzzyFuelRule.Intent);
    True(r.ShouldConsultSemantic(fuzzyFuel, fuzzyFuelRule),
        "A fuzzy one-more-lap fuel question was incorrectly locked to FuelStatus");
    Equal(EngineerIntent.Unknown, r.ResolveSemanticCandidates(fuzzyFuel, fuzzyFuelRule,
        [new(EngineerIntent.CanStayOut, .903), new(EngineerIntent.FuelStatus, .896)], false).Intent);
    True(LocalIntentRouter.IsContextualFollowUp("照這樣下去，我還有機會摸到他嗎？"),
        "A natural catchability follow-up did not retain PTT context");
    True(!LocalIntentRouter.IsContextualFollowUp("照這節奏前面那台能摸到嗎？"),
        "An explicitly targeted catchability question was incorrectly treated as a contextual follow-up");
    Equal(EngineerIntent.RelativePaceAhead, r.Detect("照這節奏前面那台能摸到嗎？").Intent);
    True(r.ShouldConsultSemantic("照這節奏前面那台能摸到嗎？", r.Detect("照這節奏前面那台能摸到嗎？")),
        "An explicitly targeted catchability question bypassed E5");
    Equal(EngineerIntent.CarAhead, r.Detect("前車離我多遠？").Intent);
    True(LocalIntentRouter.IsContextualFollowUp("照這個 pace，我還能 catch 到他嗎？"),
        "A mixed-language catchability follow-up did not retain PTT context");
    True(LocalIntentRouter.IsContextualFollowUp("他是不是開始逼近了？"),
        "A pronoun-based closing follow-up did not retain the previous target");
    True(LocalIntentRouter.IsContextualFollowUp("那十二名呢，跟他比差多少？"),
        "A natural class-field comparison follow-up did not retain PTT context");
    Equal(EngineerIntent.ClassFieldQuery, r.Detect("那十二名呢，跟他比差多少？").Intent);
    Equal(EngineerIntent.TyreRecommendation, r.Detect("這天氣怪怪的，咱們這套胎還合適嗎？").Intent);
    Equal(EngineerIntent.Unknown, r.ResolveSemantic("What is the gap ahead?", r.Detect("What is the gap ahead?"),
        new(EngineerIntent.Unknown, null, .74, "local-semantic")).Intent);
    Equal(EngineerIntent.Unknown, r.ResolveSemantic("賽道狀況", r.Detect("賽道狀況"),
        new(EngineerIntent.Unknown, null, .88, "local-semantic")).Intent);
    True(!r.ShouldConsultSemantic("cancel", r.Detect("cancel")), "Cancel must remain a deterministic command");
    True(!r.ShouldConsultSemantic("What should I do now?", r.Detect("What should I do now?")),
        "Contextual follow-ups must be resolved against PTT conversation context before semantic classification");
    Equal(EngineerIntent.Unknown, r.Detect("What is the oil pressure?").Intent);
    Equal(EngineerIntent.Unknown, r.Detect("What is the oil temperature?").Intent);
    Equal(EngineerIntent.Wind, r.Detect("What is the wind doing?").Intent);
    Equal(EngineerIntent.Wind, r.Detect("現在是逆風還是順風？").Intent);
    Equal(EngineerIntent.PitWindow, r.Detect("When is the pit window?").Intent);
    Equal(EngineerIntent.PitWindow, r.Detect("Which nearby car is likely to pit soon?").Intent);
    Equal(EngineerIntent.PitWindow, r.Detect("Who is pitting soon?").Intent);
    Equal(EngineerIntent.CornersAhead, r.Detect("Which corners is the car ahead faster?").Intent);
    Equal(EngineerIntent.CornersBehind, r.Detect("後車在哪些彎比我快？").Intent);
    Equal(EngineerIntent.CornersAhead, r.Detect("前車在那幾個彎這個 session 比我快？").Intent);
    Equal(EngineerIntent.CornersAhead, r.Detect("前車在哪個彎對我們的優勢最大？").Intent);
    Equal(EngineerIntent.CornersBehind, r.Detect("後車在哪個彎對我們的優勢最大？").Intent);
    Equal(EngineerIntent.CornersAhead, r.Detect("Report the corner where we lose the most time to the car ahead.").Intent);
    Equal(EngineerIntent.CornersBehind, r.Detect("Report the corner where the car behind gains the most time on us.").Intent);
    Equal(PaceMode.Push, r.Detect("目標圈速，現在 push").PaceMode ?? PaceMode.Race);
    Equal(EngineerIntent.EngineerIdentity, r.Detect("Who are you?").Intent);
    Equal(EngineerIntent.EngineerIdentity, r.Detect("你可以做甚麼？").Intent);
    Equal(EngineerIntent.TyreRecommendation, r.Detect("我應該用哪種輪胎？").Intent);
    Equal(EngineerIntent.TyreRecommendation, r.Detect("Should I use wet tyres?").Intent);
    Equal(EngineerIntent.TyreRecommendation, r.Detect("if rain keeps coming，下一圈要不要 switch to wets？").Intent);
    Equal(EngineerIntent.Weather, r.Detect("What's happening with the rain?").Intent);
    Equal(EngineerIntent.RelativePaceBehind, r.Detect("rear car 正在 closing fast 嗎？").Intent);
    Equal(EngineerIntent.RelativePaceBehind, r.Detect("後車的 pace 是不是 slower than me？").Intent);
    Equal(EngineerIntent.TyrePaceComparison, r.Detect("雨胎車圈速比我們乾胎快多少？").Intent);
    Equal(EngineerIntent.TyrePaceComparison, r.Detect("How much faster are the wet tyre cars?").Intent);
    Equal(EngineerIntent.TyreSwitchPace, r.Detect("第一個換乾胎的同組別車圈速是多少？").Intent);
    Equal(EngineerIntent.TyreSwitchPace, r.Detect("How fast was the first same-class car to switch to dry tyres?").Intent);
    var identity = new StrategyEngine().Execute(
        new(EngineerIntent.EngineerIdentity, null, 1, "test"), Snapshot(1, 20, 95));
    Equal("get_engineer_identity", identity.ToolName);
    True(identity.Fields.ContainsKey("capabilities"), "Identity capabilities must be tool-grounded");
    return Task.CompletedTask;
}

static Task TestRacingTranscriptNormalization()
{
    Equal("雨势情况", RacingTranscriptNormalizer.Normalize("女士情况"));
    Equal("雨势现在如何", RacingTranscriptNormalizer.Normalize("浴室现在如何"));
    Equal("油量检测", RacingTranscriptNormalizer.Normalize("流量检测"));
    Equal("report track temperature", RacingTranscriptNormalizer.Normalize("report trap temperature"));
    Equal("stint 跑了多少圈", RacingTranscriptNormalizer.Normalize("steam 跑了多少圈"));
    Equal("第一名圈速是多少", RacingTranscriptNormalizer.Normalize("第一名劝苏轼多少"));
    Equal("前車剛才的圈速是多少", RacingTranscriptNormalizer.Normalize("前車剛才的圈蘇軾多少"));
    Equal("P1圈速是多少", RacingTranscriptNormalizer.Normalize("P一圈速是多少"));
    Equal("P12的上一圈是多少", RacingTranscriptNormalizer.Normalize("P十二的上一圈是多少"));
    Equal("比較 P23 和 P7", RacingTranscriptNormalizer.Normalize("比較 P二十三 和 P七"));
    Equal("第一名圈數是多少", RacingTranscriptNormalizer.Normalize("第一名圈數是多少"));
    Equal("還剩多少圈", RacingTranscriptNormalizer.Normalize("還剩多少圈"));
    return Task.CompletedTask;
}

static Task TestSessionRemainingAndStint()
{
    var engine = new StrategyEngine();
    var timed = Snapshot(20, 40, 100) with
    {
        LapsRemaining = null,
        SessionTimeRemainingSeconds = 950,
        LastLapSeconds = 100,
        Timestamp = DateTimeOffset.UtcNow
    };
    var remaining = engine.Execute(new(EngineerIntent.SessionRemaining, null, 1, "test"), timed);
    Equal("get_session_remaining", remaining.ToolName);
    Equal(10, Convert.ToInt32(remaining.Fields["estimated_laps_remaining"]));
    True(remaining.Warnings.Any(warning => warning.Contains("time-based", StringComparison.OrdinalIgnoreCase)),
        "Timed-session lap estimate must be labelled as estimated");
    True(LocalTemplateAiProvider.Format(remaining, "en").Contains("About 10 laps", StringComparison.Ordinal),
        "Timed-session remaining-lap template did not expose the local estimate");

    var stint = engine.Execute(new(EngineerIntent.StintStatus, null, 1, "test"), timed);
    Equal("get_stint_status", stint.ToolName);
    Equal(1, Convert.ToInt32(stint.Fields["stint_laps_observed"]));
    True(stint.Warnings.Any(warning => warning.Contains("started during", StringComparison.OrdinalIgnoreCase)),
        "A mid-stint app start must not claim a complete stint count");
    return Task.CompletedTask;
}

static Task TestFuel()
{
    var e = SeedEngine();
    var s = Snapshot(6, 37.0, 96.2) with { FuelPercent = 37.0 / 110.0 };
    var r = e.Execute(new(EngineerIntent.FuelStatus, null, 1, "test"), s);
    var perLap = Convert.ToDouble(r.Fields["fuel_per_lap"]);
    True(perLap is > 2.4 and < 2.8, $"Unexpected fuel/lap {perLap}");
    True(Convert.ToDouble(r.Fields["laps_remaining_baseline"]) > 13, "Fuel range missing");
    var refuel = e.Execute(new(EngineerIntent.RefuelAmount, null, 1, "test"),
        s with { LapsRemaining = 73 });
    Equal("get_refuel_amount", refuel.ToolName);
    Equal("fill_to_capacity", refuel.Fields["strategy"]?.ToString() ?? "");
    True(Convert.ToDouble(refuel.Fields["recommended_refuel_liters"]) is > 90 and < 110,
        "Next-stop refuel amount should fill the estimated tank, less predicted arrival fuel");
    var missingCapacity = e.Execute(new(EngineerIntent.RefuelAmount, null, 1, "test"),
        (s with { LapsRemaining = 73, FuelPercent = null }));
    True(missingCapacity.Fields["recommended_refuel_liters"] is null,
        "Refuel amount must remain unknown without tank capacity");
    return Task.CompletedTask;
}

static Task TestPace()
{
    var e = SeedEngine(); var s = Snapshot(6, 37, 96.4);
    var push = e.Execute(new(EngineerIntent.PaceTarget, PaceMode.Push, 1, "test"), s);
    var save = e.Execute(new(EngineerIntent.PaceTarget, PaceMode.Save, 1, "test"), s);
    var fresh = e.Execute(new(EngineerIntent.PaceTarget, PaceMode.Race, 1, "test"), s);
    var stale = e.Execute(new(EngineerIntent.PaceTarget, PaceMode.Race, 1, "test"), s with { DataAge = TimeSpan.FromSeconds(1) });
    True(Convert.ToDouble(push.Fields["target_lap_seconds"]) < Convert.ToDouble(save.Fields["target_lap_seconds"]), "Push target should be faster than save target");
    True(push.Fields.ContainsKey("fuel_effect_seconds_per_liter"), "Pace factors missing from ToolResult");
    True(!push.Fields.ContainsKey("tyre_degradation_seconds_per_lap"), "Pace result must not claim tyre-consumption telemetry");
    True(stale.Confidence < fresh.Confidence && stale.Warnings.Any(x => x.Contains("stale", StringComparison.OrdinalIgnoreCase)),
        "Stale telemetry must reduce pace confidence and emit a warning");
    return Task.CompletedTask;
}

static Task TestAdaptivePaceWindows()
{
    var samples = Enumerable.Range(1, 20)
        .Select(lap => new PaceLapSample(lap, 1, lap, 100 - (lap - 1) * .15,
            60 - lap * 2, 2, 30, 0, true, "Dry", 101, TrackWetnessState.Dry))
        .ToArray();
    var model = new LocalPaceStatistics();
    var baseSnapshot = Snapshot(21, 20, 97.15) with
    {
        ActiveDriverUserId = 101,
        CurrentTireCompoundType = "Dry",
        Weather = new(null, 30, null, TrackWetnessState.Dry, false, null),
        SessionType = "Race",
        SessionTotalLaps = 160,
        LapsRemaining = 80
    };

    var endurance = model.Estimate(samples, baseSnapshot, 20, PaceMode.Race, false);
    var finalFive = model.Estimate(samples, baseSnapshot with { LapsRemaining = 5 }, 20, PaceMode.Race, false);
    var timedFinalFive = model.Estimate(samples, baseSnapshot with
    {
        LapsRemaining = null,
        SessionTimeRemainingSeconds = 97.15 * 5
    }, 20, PaceMode.Race, false);
    var sprint = model.Estimate(samples, baseSnapshot with { SessionTotalLaps = 30, LapsRemaining = 15 }, 20, PaceMode.Race, false);
    var push = model.Estimate(samples, baseSnapshot, 20, PaceMode.Push, false);

    Equal("endurance_15_with_recent_5_trend", endurance.WindowProfile);
    Equal("endurance_final_5_recent_weighted", finalFive.WindowProfile);
    Equal("endurance_final_5_recent_weighted", timedFinalFive.WindowProfile);
    Equal("sprint_recent_5", sprint.WindowProfile);
    Equal("qualifying_push_3_to_5", push.WindowProfile);
    Equal(5, endurance.ShortWindowSamples);
    Equal(15, endurance.MediumWindowSamples);
    True(sprint.TargetLapSeconds < finalFive.TargetLapSeconds && finalFive.TargetLapSeconds < endurance.TargetLapSeconds,
        "Adaptive pace windows did not increase recent-five weighting from endurance to sprint/final-lap modes");

    var driverSwap = new[]
    {
        new PaceLapSample(1, 1, 1, 95.0, 50, 2, 30, 0, true, "Dry", 101, TrackWetnessState.Dry),
        new PaceLapSample(2, 1, 2, 95.1, 48, 2, 30, 0, true, "Dry", 101, TrackWetnessState.Dry),
        new PaceLapSample(3, 1, 3, 94.9, 46, 2, 30, 0, true, "Dry", 101, TrackWetnessState.Dry),
        new PaceLapSample(4, 1, 4, 99.5, 70, 2, 30, 0, true, "Dry", 202, TrackWetnessState.Dry),
        new PaceLapSample(5, 1, 5, 99.4, 68, 2, 30, 0, true, "Dry", 202, TrackWetnessState.Dry)
    };
    var afterSwap = model.Estimate(driverSwap, baseSnapshot with { ActiveDriverUserId = 202 }, 2, PaceMode.Race, false);
    Equal(2, afterSwap.CurrentDriverSamples);
    True(afterSwap.TargetLapSeconds is > 99 && afterSwap.Confidence <= .35 && afterSwap.RecentContextReset,
        "Previous-driver pace leaked into the new driver's provisional target");
    True(afterSwap.Warnings.Any(warning => warning.Contains("Previous-driver", StringComparison.Ordinal)),
        "Driver-change sample isolation warning is missing");

    var mixedConditions = driverSwap.Concat(new[]
    {
        new PaceLapSample(6, 2, 1, 103.0, 66, 2, 27, 0, true, "Wet", 202, TrackWetnessState.LightlyWet),
        new PaceLapSample(7, 2, 2, 102.8, 64, 2, 27, 0, true, "Wet", 202, TrackWetnessState.LightlyWet),
        new PaceLapSample(8, 2, 3, 102.9, 62, 2, 27, 0, true, "Wet", 202, TrackWetnessState.LightlyWet)
    }).ToArray();
    var wetTarget = model.Estimate(mixedConditions, baseSnapshot with
    {
        ActiveDriverUserId = 202,
        CurrentTireCompoundType = "Wet",
        Weather = new(null, 27, .2, TrackWetnessState.LightlyWet, true, null)
    }, 3, PaceMode.Race, false);
    Equal(3, wetTarget.CurrentDriverSamples);
    True(wetTarget.TargetLapSeconds is > 102,
        "Dry-condition laps leaked into the wet-tyre pace target");
    return Task.CompletedTask;
}

static Task TestStatisticalPaceFactors()
{
    var samples = new List<PaceLapSample>();
    var lap = 1;
    for (var stint = 1; stint <= 2; stint++)
    {
        for (var stintLap = 1; stintLap <= 6; stintLap++)
        {
            var fuel = (stint == 1 ? 52 : 41) - stintLap * (stint == 1 ? 2.4 : 1.7);
            var temperature = 29 + ((stintLap * 2 + stint) % 4) * 1.2;
            var lapTime = 95 + .04 * (fuel - 30) + .03 * (stintLap - 3) + .02 * (temperature - 30);
            samples.Add(new(lap++, stint, stintLap, lapTime, fuel, 2.5, temperature, 0, true));
        }
    }
    samples.Add(new(lap++, 2, 7, 98.1, 28, 2.5, 32, .8, true));
    samples.Add(new(lap, 2, 8, 98.3, 26, 2.5, 33, .9, true));
    samples.Add(new(++lap, 2, 9, 150, 24, 2.5, 33, 0, true));

    var snapshot = Snapshot(20, 25, 95.8) with
    {
        Weather = new(null, 33, null, null, null, null),
        LapsRemaining = 18
    };
    var estimate = new LocalPaceStatistics().Estimate(samples, snapshot, 7, PaceMode.Race, true);
    Equal(12, estimate.CleanSampleCount);
    Equal(2, estimate.StintCount);
    True(estimate.FuelEffectSecondsPerLiter is not null, "Fuel factor should be available after two varied stints");
    True(estimate.TrackTemperatureEffectSecondsPerC is not null, "Temperature factor should be available after sufficient variation");
    True(estimate.TrafficLossSeconds is > 1, "Traffic loss was not separated from clean pace");
    True(estimate.TargetLapSeconds is > 90 and < 100, "Statistical target is implausible");
    return Task.CompletedTask;
}

static Task TestPaceStintObservation()
{
    var engine = new StrategyEngine();
    engine.Observe(Snapshot(1, 50, 96.4));
    engine.Observe(Snapshot(2, 47.5, 96.3));
    engine.Observe(Snapshot(3, 45, 96.2));
    engine.Observe(Snapshot(4, 42.5, 96.1));
    engine.Observe(Snapshot(4, 42.1, 96.1) with { OnPitRoad = true });
    engine.Observe(Snapshot(4, 55, 96.1) with { OnPitRoad = false });
    engine.Observe(Snapshot(5, 52.5, 97.8)); // Completes and rejects the pit/out-lap.
    engine.Observe(Snapshot(6, 50, 96.5));   // Completes the first clean lap of stint two.

    var result = engine.Execute(new(EngineerIntent.PaceTarget, PaceMode.Race, 1, "test"), Snapshot(6, 50, 96.5));
    Equal(2, Convert.ToInt32(result.Fields["stint_count"]));
    Equal(4, Convert.ToInt32(result.Fields["clean_sample_count"]));
    return Task.CompletedTask;
}

static Task TestStatisticalPaceFallback()
{
    var snapshot = Snapshot(1, 50, 96.2);
    var estimate = new LocalPaceStatistics().Estimate([], snapshot, 1, PaceMode.Race, false);
    True(Math.Abs((estimate.TargetLapSeconds ?? 0) - 96.3) < .001, "Empty history should use last-lap provisional target");
    True(estimate.FuelEffectSecondsPerLiter is null,
        "Provisional model must not invent factor coefficients");
    True(estimate.Warnings.Count > 0 && estimate.Confidence == 0, "Provisional model requires a warning and zero statistical confidence");
    return Task.CompletedTask;
}

static Task TestSituationReport()
{
    var fuelEngine = SeedEngine();
    var fuelReport = new SituationReportEngine(fuelEngine).Build(
        Snapshot(6, 4, 96.4) with { LapsRemaining = 4, SessionPhase = "Racing" }, "en");
    True(fuelReport.SelectedItems.Any(item => item.EventType is "fuel_shortfall" or "fuel_critical"),
        "Final-lap fuel shortage must be prioritised");
    True(fuelReport.RankedCandidates.All(item => !item.EventType.Contains("tyre_wear", StringComparison.OrdinalIgnoreCase)),
        "Situation reports must not infer tyre consumption");

    var cautionReport = new SituationReportEngine(SeedEngine()).Build(
        Snapshot(6, 37, 96.4) with { LapsRemaining = 30, SessionPhase = "Racing", SessionFlags = 0x4000 }, "en");
    True(cautionReport.RacePhase.Contains("caution", StringComparison.Ordinal), "Caution phase must be active");
    True(cautionReport.SelectedItems.Any(item => item.EventType == "full_course_yellow"),
        "Full-course caution flag must be a high-priority report item");

    var staleReport = new SituationReportEngine(SeedEngine()).Build(
        Snapshot(6, 37, 96.4) with { DataAge = TimeSpan.FromSeconds(1) }, "en");
    Equal("stale", staleReport.RacePhase);
    True(staleReport.SelectedItems.Count == 0 && staleReport.Warnings.Count > 0,
        "Stale telemetry must suppress precise situation advice");

    var provisionalPaceReport = new SituationReportEngine(new StrategyEngine()).Build(
        Snapshot(1, 50, 96.2) with { SessionPhase = "Racing" }, "en");
    Equal("Situation stable. Continue the current plan.", provisionalPaceReport.Answer);
    var pitPaceReport = new SituationReportEngine(SeedEngine()).Build(
        Snapshot(6, 37, 500) with { SessionPhase = "Racing", OnPitRoad = true }, "en");
    True(!pitPaceReport.Answer.Contains("target pace", StringComparison.OrdinalIgnoreCase),
        "F10 spoke a target pace while the player was on pit road");

    var now = new DateTimeOffset(2026, 7, 31, 12, 0, 0, TimeSpan.Zero);
    var weatherEngine = new SituationReportEngine(SeedEngine(), () => now);
    var rainingMostlyDry = Snapshot(6, 37, 96.4) with
    {
        LapsRemaining = 30,
        SessionPhase = "Racing",
        Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2)
    };
    var firstWeather = weatherEngine.Build(rainingMostlyDry, "en");
    True(firstWeather.SelectedItems.Any(item => item.EventType == "rain_state"),
        "Initial rain state must be reportable");
    now = now.AddSeconds(20);
    var repeatedWeather = weatherEngine.Build(rainingMostlyDry, "en");
    True(repeatedWeather.SelectedItems.All(item => item.EventType != "rain_state") &&
         repeatedWeather.Answer.StartsWith("Situation stable", StringComparison.Ordinal),
        "Unchanged weather must not repeat inside the 60-second hard cooldown");
    now = now.AddSeconds(1);
    var newlyWet = weatherEngine.Build(rainingMostlyDry with
    {
        Weather = new(24, 30, .02, TrackWetnessState.VeryLightlyWet, true, 2)
    }, "en");
    True(newlyWet.SelectedItems.Any(item => item.EventType == "rain_state"),
        "MostlyDry to VeryLightlyWet must unlock the weather report immediately");
    now = now.AddSeconds(1);
    var rainStopped = weatherEngine.Build(rainingMostlyDry with
    {
        Weather = new(24, 30, 0, TrackWetnessState.VeryLightlyWet, true, 2)
    }, "en");
    True(rainStopped.SelectedItems.Any(item => item.EventType == "rain_state") &&
         rainStopped.Answer.Contains("Rain has stopped", StringComparison.Ordinal),
        "Rain stopping must unlock an immediate weather-state report");

    var criticalEngine = new SituationReportEngine(SeedEngine(), () => now);
    var criticalSnapshot = Snapshot(6, 4, 96.4) with { LapsRemaining = 4, SessionPhase = "Racing" };
    criticalEngine.Build(criticalSnapshot, "en");
    var repeatedCritical = criticalEngine.Build(criticalSnapshot, "en");
    True(repeatedCritical.SelectedItems.Any(item => item.EventType is "fuel_shortfall" or "fuel_critical"),
        "Critical fuel events must be allowed to break the cooldown");

    var trafficEngine = new SituationReportEngine(SeedEngine(), () => now);
    var rearPressure = Snapshot(6, 37, 96.4) with
    {
        LapsRemaining = 30,
        SessionPhase = "Racing",
        Opponents = [new(9, 7, 5, 6, .4, -1.2, 95.5, false, "GT3")]
    };
    var firstTraffic = trafficEngine.Build(rearPressure, "en");
    True(firstTraffic.SelectedItems.All(item => item.EventType != "rear_pressure"),
        "A single opponent lap must not trigger an unverified rear-pressure report");
    now = now.AddSeconds(20);
    var repeatedTraffic = trafficEngine.Build(rearPressure, "en");
    True(repeatedTraffic.SelectedItems.All(item => item.EventType != "rear_pressure"),
        "An unchanged unverified rear-pressure estimate must remain silent");

    var positionNow = new DateTimeOffset(2026, 8, 31, 11, 0, 0, TimeSpan.Zero);
    var positionReports = new SituationReportEngine(new StrategyEngine(), () => positionNow);
    var positionBaseline = Snapshot(6, 37, 96.4) with
    {
        Timestamp = positionNow, SessionType = "Race", SessionPhase = "Racing",
        ClassPosition = 10, OverallPosition = 14, Opponents = []
    };
    True(positionReports.BuildAutomatic(positionBaseline, "en").SelectedItems.Count == 0,
        "Initial player position must establish a silent automatic-report baseline");
    positionNow = positionNow.AddSeconds(.5);
    True(positionReports.BuildAutomatic(positionBaseline with
        {
            Timestamp = positionNow, ClassPosition = 8, OverallPosition = 12
        }, "en").SelectedItems.Count == 0,
        "A sub-second player-position change was reported before persistence confirmation");
    positionNow = positionNow.AddSeconds(1.5);
    var gainedPosition = positionReports.BuildAutomatic(positionBaseline with
    {
        Timestamp = positionNow, ClassPosition = 8, OverallPosition = 12
    }, "en");
    True(gainedPosition.SelectedItems.Count == 1 &&
         gainedPosition.SelectedItems[0].EventType == "player_position_change",
        "A persistent player class-position change did not trigger automatic reporting");
    Equal("Good progress — we're up 2 places to P8 in class.", gainedPosition.Answer);
    var positionRequest = AiRequestFactory.CreateSituationReport(gainedPosition,
        positionBaseline with { Timestamp = positionNow, ClassPosition = 8, OverallPosition = 12 }, "en",
        "automatic_report");
    True(positionRequest.AllowedNumbers.Any(number => number.Id == "positions_changed" && number.Value == 2) &&
         positionRequest.AllowedNumbers.Any(number => number.Id == "class_position" && number.Value == 8),
        "Player-position change numbers were not exposed to model validation");

    var transientNow = positionNow.AddMinutes(1);
    var transientPositions = new SituationReportEngine(new StrategyEngine(), () => transientNow);
    transientPositions.BuildAutomatic(positionBaseline with { Timestamp = transientNow }, "en");
    transientNow = transientNow.AddSeconds(.5);
    transientPositions.BuildAutomatic(positionBaseline with { Timestamp = transientNow, ClassPosition = 8 }, "en");
    transientNow = transientNow.AddSeconds(.5);
    True(transientPositions.BuildAutomatic(positionBaseline with { Timestamp = transientNow }, "en")
            .SelectedItems.All(item => item.EventType != "player_position_change"),
        "A transient player-position jump that recovered triggered radio");

    return Task.CompletedTask;
}

static async Task TestCriticalFuelReportPriority()
{
    var now = DateTimeOffset.UtcNow;
    StrategyEngine SeedFuelStrategy()
    {
        var engine = new StrategyEngine();
        for (var lap = 27; lap <= 31; lap++)
            engine.Observe(Snapshot(lap, 16.6 - (lap - 27) * 2.6, 96.4) with
            { Timestamp = now.AddSeconds(lap - 32), SessionType = "Race", SessionPhase = "Racing" });
        return engine;
    }
    foreach (var language in new[] { "zh-CN", "en" })
    foreach (var fuel in new[] { 0d, .01, 1.4 })
    foreach (var remaining in new[] { 73, 2 })
    {
        var snapshot = Snapshot(32, fuel, 96.4) with { Timestamp = now, SessionType = "Race", SessionPhase = "Racing", LapsRemaining = remaining };
        foreach (var automatic in new[] { false, true })
        {
            var strategy = SeedFuelStrategy();
            var reports = new SituationReportEngine(strategy, () => now);
            var report = automatic ? reports.BuildAutomatic(snapshot, language) : reports.Build(snapshot, language);
            True(report.SelectedItems.Any(item => item.EventType == "fuel_critical"), $"Critical fuel lost priority: {language}, fuel={fuel}, remaining={remaining}, automatic={automatic}; {report.Answer}");
            True(report.RankedCandidates.All(item => item.EventType is not ("pit_window_closing" or "fuel_shortfall")), "Duplicate fuel action entered report candidates");
            var critical = report.SelectedItems.Single(item => item.EventType == "fuel_critical");
            Equal(language == "en" ? "Fuel is critical. Box this lap." : "燃油已到临界，建议本圈进站。", critical.Message);
            True(!critical.Facts.ContainsKey("fuel_laps_conservative"), "A rounded zero range remained available for model speech");
            var dto = AiRequestFactory.CreateSituationReport(report, snapshot, language, automatic ? "automatic_report" : "button_report");
            True(!dto.AllowedNumbers.Any(number => number.Id is "fuel_laps_conservative" or "latest_lap"), "Redundant range/deadline numbers leaked into wording permissions");
        }
    }
    foreach (var language in new[] { "zh-CN", "en" })
    {
        var snapshot = Snapshot(32, 0, 96.4) with { Timestamp = now, LapsRemaining = 73, SessionType = "Race", SessionPhase = "Racing" };
        var strategy = SeedFuelStrategy();
        var report = new SituationReportEngine(strategy, () => now).Build(snapshot, language);
        var delayed = new FakeProvider("must not be spoken", formatDelay: TimeSpan.FromSeconds(3));
        var flow = new RaceEngineerOrchestrator(strategy, new(), delayed, () => snapshot);
        var fallback = await flow.PhraseSituationReportAsync(report, snapshot, true, language);
        True(!fallback.UsedCloudModel && fallback.ModelFailure?.Contains("timed out") == true, "Provider timeout was not exercised");
        Equal(report.Answer, fallback.Answer);
        True(!fallback.Answer.Contains("0.0") && !fallback.Answer.Contains("32"), "Timeout restored the old concatenated report");
        var warm = Snapshot(32, 10, 96.4) with { Timestamp = now, SessionType = "Race", SessionPhase = "Racing", LapsRemaining = 73 };
        var advance = new SituationReportEngine(SeedFuelStrategy(), () => now).Build(warm, language);
        True(advance.RankedCandidates.Any(item => item.EventType == "pit_window_closing"), "Non-critical advance pit timing was removed");
        foreach (var missing in new[] { snapshot with { FuelLiters = null }, snapshot with { FuelLiters = double.NaN }, snapshot with { FuelLiters = -1 }, snapshot with { DataAge = TimeSpan.FromSeconds(1) }, snapshot with { IsConnected = false } })
        {
            var invalid = new SituationReportEngine(SeedFuelStrategy(), () => now).Build(missing, language);
            True(invalid.SelectedItems.All(item => item.EventType is not ("fuel_critical" or "pit_window_closing")), "Invalid or stale fuel became a precise fuel-derived pit instruction");
        }
    }
}

static async Task TestSituationReportModelWording()
{
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        LapsRemaining = 30,
        SessionPhase = "Racing",
        Opponents = [new(9, 7, 5, 6, .4, -1.2, 95.5, false, "GT3")]
    };
    var strategy = SeedEngine();
    var reportItem = new SituationReportItem("rear_pressure", "traffic", 90, .9, 1,
        "Car behind is 1.2 seconds back and 0.90 seconds faster per lap.",
        new Dictionary<string, object?>
        {
            ["gap_seconds"] = 1.2,
            ["relative_pace_seconds_per_lap"] = -0.9,
            ["relative_pace_reliable"] = true,
            ["opponent_relation"] = "behind_and_closing"
        });
    var report = new SituationReport(reportItem.Message, "mid_race", [reportItem], [reportItem], []);

    var router = new LocalIntentRouter();
    var validProvider = new FakeProvider("Rear car is 1.2 seconds back and 0.90 seconds faster per lap.");
    var orchestrator = new RaceEngineerOrchestrator(strategy, router, validProvider);
    var phrased = await orchestrator.PhraseSituationReportAsync(report, snapshot, true, "en");
    True(phrased.UsedCloudModel, "Valid report wording should use the configured model provider");
    Equal("SituationReport", validProvider.LastRequest?.Intent ?? "");
    Equal("button_report", validProvider.LastRequest?.ToolResult.Fields["interaction_mode"]?.ToString() ?? "");
    True(validProvider.LastRequest?.AllowedNumbers.Any(number => number.Id == "gap_seconds") == true,
        "Report request must include allowed local numbers");
    True(validProvider.LastRequest?.ToolResult.Fields.ContainsKey("local_fallback") == false &&
         validProvider.LastRequest.ToolResult.Fields.ContainsKey("authoritative_local_messages") == false,
        "Fixed local wording must not be sent to the provider as report facts");
    var automaticWording = await orchestrator.PhraseSituationReportAsync(
        report, snapshot, true, "en", interactionMode: "automatic_report");
    True(automaticWording.UsedCloudModel, "Automatic report wording should use the configured model provider");
    Equal("automatic_report", validProvider.LastRequest?.ToolResult.Fields["interaction_mode"]?.ToString() ?? "");

    var delayedProvider = new FakeProvider(
        "Rear car is 1.2 seconds back and 0.90 seconds faster per lap.",
        formatDelay: TimeSpan.FromMilliseconds(2250));
    var delayedOrchestrator = new RaceEngineerOrchestrator(strategy, router, delayedProvider);
    var delayedAutomaticWording = await delayedOrchestrator.PhraseSituationReportAsync(
        report, snapshot, true, "en", interactionMode: "automatic_report_demo");
    True(delayedAutomaticWording.UsedCloudModel,
        "Automatic reports must accept a valid provider response that arrives after the former two-second limit");

    var incompleteProvider = new FakeProvider("Rear car is 1.2 seconds back and");
    var incompleteOrchestrator = new RaceEngineerOrchestrator(strategy, router, incompleteProvider);
    var incompleteWording = await incompleteOrchestrator.PhraseSituationReportAsync(
        report, snapshot, true, "en", interactionMode: "automatic_report_demo");
    True(!incompleteWording.UsedCloudModel && incompleteWording.Answer == report.Answer,
        "An incomplete automatic report must fall back to the complete local wording");
    Equal(2, incompleteProvider.FormatCallCount);

    var invalidProvider = new FakeProvider("Rear car is 999 seconds back and 0.90 seconds faster per lap.");
    var fallbackOrchestrator = new RaceEngineerOrchestrator(strategy, router, invalidProvider);
    var fallback = await fallbackOrchestrator.PhraseSituationReportAsync(report, snapshot, true, "en");
    True(!fallback.UsedCloudModel && fallback.Answer == report.Answer &&
         fallback.ModelFailure?.Contains("unsupported numbers", StringComparison.OrdinalIgnoreCase) == true,
        "Invented report numbers must fall back to the local report");

    var tyreSwitchReport = new SituationReport(
        "Car 05 was first in class to switch from Dry to Wet tyres on lap 10; waiting for a valid lap.",
        "mid_race",
        [new SituationReportItem("tyre_switch_pace", "weather", 95, .9, 1,
            "Car 05 was first in class to switch from Dry to Wet tyres on lap 10; waiting for a valid lap.",
            new Dictionary<string, object?>
            {
                ["first_switch_car_number"] = "05", ["from_tyre_type"] = "Dry", ["to_tyre_type"] = "Wet",
                ["switch_lap"] = 10, ["comparison_available"] = false
            })], [], []);
    var omittedSwitchFacts = new FakeProvider("Car 05 switched from Dry to Wet tyres on lap 10.");
    var omittedSwitchOrchestrator = new RaceEngineerOrchestrator(strategy, router, omittedSwitchFacts);
    var omittedSwitchWording = await omittedSwitchOrchestrator.PhraseSituationReportAsync(
        tyreSwitchReport, snapshot, true, "en", interactionMode: "automatic_report_demo");
    True(!omittedSwitchWording.UsedCloudModel && omittedSwitchWording.Answer == tyreSwitchReport.Answer,
        "A tyre-switch report that omits first-in-class or valid-lap status must use the complete local wording");
    Equal(2, omittedSwitchFacts.FormatCallCount);

    var wrongRearDirection = new FakeProvider("前方車輛正在逼近，差距1.2秒，每圈快0.90秒。");
    var wrongRearOrchestrator = new RaceEngineerOrchestrator(strategy, router, wrongRearDirection);
    var wrongRearWording = await wrongRearOrchestrator.PhraseSituationReportAsync(
        report, snapshot, true, "zh-HK", interactionMode: "automatic_report_demo");
    True(!wrongRearWording.UsedCloudModel && wrongRearWording.Answer == report.Answer,
        "A rear-pressure report with a front-car subject must be rejected");

    var crossoverReport = new SituationReport(
        "同組別雨胎目前每圈約快 1.8 秒。", "mid_race",
        [new SituationReportItem("tyre_crossover", "weather", 95, .9, 1,
            "同組別雨胎目前每圈約快 1.8 秒。",
            new Dictionary<string, object?>
            {
                ["comparison_tyre_type"] = "Wet", ["comparison_faster_by_seconds_per_lap"] = 1.8
            })], [], []);
    var inventedTransition = new FakeProvider("雨胎快1.8秒，track開始轉濕。");
    var inventedTransitionOrchestrator = new RaceEngineerOrchestrator(strategy, router, inventedTransition);
    var inventedTransitionWording = await inventedTransitionOrchestrator.PhraseSituationReportAsync(
        crossoverReport, snapshot, true, "zh-HK", interactionMode: "automatic_report_demo");
    True(!inventedTransitionWording.UsedCloudModel && inventedTransitionWording.Answer == crossoverReport.Answer,
        "A tyre-crossover report must not invent an unsupported track transition");
    var inventedRain = new FakeProvider("雨胎快1.8秒，track有雨。");
    var inventedRainOrchestrator = new RaceEngineerOrchestrator(strategy, router, inventedRain);
    var inventedRainWording = await inventedRainOrchestrator.PhraseSituationReportAsync(
        crossoverReport, snapshot, true, "zh-HK", interactionMode: "automatic_report_demo");
    True(!inventedRainWording.UsedCloudModel && inventedRainWording.Answer == crossoverReport.Answer,
        "A tyre-crossover report must not invent unsupported rain on track");

    var stable = report with { SelectedItems = [], Answer = "Situation stable. Continue the current plan." };
    var unusedProvider = new FakeProvider("This must not be called.");
    var stableOrchestrator = new RaceEngineerOrchestrator(strategy, router, unusedProvider);
    var stableWording = await stableOrchestrator.PhraseSituationReportAsync(stable, snapshot, true, "en");
    True(!stableWording.UsedCloudModel && unusedProvider.LastRequest is null,
        "Stable reports must not consume a model request");
}

static async Task TestFinishingPositionRouting()
{
    var router = new LocalIntentRouter();
    var snapshot = Snapshot(15, 34.2, 96.4) with { LapsRemaining = 73 };
    string[] forecasts = [
        "我目前的速度完赛能追到第几？", "我母亲的速度完赛能追到第几？",
        "按目前配速，完賽能到第幾？", "能以第几名完赛？",
        "Where will I finish at this pace?", "What position can we finish in?",
        "Can you predict my finishing position?"
    ];
    foreach (var question in forecasts)
    {
        Equal(EngineerIntent.Unknown, router.Detect(question).Intent);
        foreach (var language in new[] { "en", "zh-HK" })
        {
            var provider = new FakeProvider("No, fuel is short by 155.8 liters.");
            var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), router, provider);
            // Reproduce an upstream semantic misclassification, not just direct routing.
            var reply = await orchestrator.AskAsync(question, snapshot, true, language,
                resolvedDecision: new(EngineerIntent.CanFinish, null, .9, "local-semantic"));
            Equal("finishing_position_unavailable", reply.ToolResult.ToolName);
            Equal(0, provider.PlanCallCount);
            True(!reply.UsedCloudModel && AiRequestFactory.CreateAllowedNumbers(reply.ToolResult).Count == 0,
                "Unsupported finishing-position forecast exposed race numbers");
            True(reply.Answer.Contains(language == "en" ? "finishing position" : "完賽名次"),
                "Forecast limitation ignored the app's answer language");
            Console.WriteLine($"DEMO {question} [{language}] -> {reply.Answer}");
        }
    }
    foreach (var question in new[] { "这些油够完赛吗？", "目前燃油可以完賽嗎？",
                 "Can we finish on this fuel?", "Can we finish without refueling?" })
        Equal(EngineerIntent.CanFinish, router.Detect(question).Intent);
    foreach (var question in new[] { "完赛前能追上前车吗？", "Can we catch the car ahead before the finish?" })
        Equal(EngineerIntent.RelativePaceAhead, router.Detect(question).Intent);
    True(!LocalIntentRouter.IsFinishingPositionQuestion("What is my position and can we finish on fuel?"),
        "A current-position/fuel compound question became an unsupported forecast");
}

static async Task TestReportActionPermissions()
{
    var snapshot = Snapshot(15, 34.2, 96.4);
    var item = new SituationReportItem("tyre_crossover", "weather", 95, .82, .512,
        "Wets are currently 0.512 seconds faster per lap.",
        new Dictionary<string, object?> { ["comparison_tyre_type"] = "Wet",
            ["comparison_faster_by_seconds_per_lap"] = .512 });
    var report = new SituationReport(item.Message, "rain_transition", [item], [item], []);
    var request = AiRequestFactory.CreateSituationReport(report, snapshot, "en", "automatic_report");
    True(!((IEnumerable<string>)request.ToolResult.Fields["allowed_pit_actions"]!).Any(),
        "Crossover pace authorized a pit action");
    var factual = "Wets are faster by 0.512 seconds per lap on track.";
    foreach (var action in new[] { "Box now.", "Pit this lap.", "Come in now.", "We should pit.",
                 "Prepare to box.", "Switch to wets.", "Stay out.", "Box.",
                 "The pit window is closing.", "Pit lane is closed.", "Wet tyres are permitted." })
    {
        var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new(), new FakeProvider(factual + " " + action));
        var logs = new List<ModelExchangeTrace>();
        orchestrator.ModelExchangeLogged += logs.Add;
        var reply = await orchestrator.PhraseSituationReportAsync(report, snapshot, true, "en",
            interactionMode: "automatic_report");
        Equal(report.Answer, reply.Answer);
        True(!reply.UsedCloudModel && logs.Any(log => log.Outcome == "action_rejected_local_fallback"),
            "An unsupported pit action was accepted or not logged");
    }
    var chineseReport = report with { Answer = "雨胎目前每圈快 0.512 秒。" };
    foreach (var action in new[] { "现在进站。", "今圈進站。", "建议进站。", "換上雨胎。",
                 "進站窗口即將關閉。", "维修区关闭了。", "已允许使用雨胎。", "已允許使用雨胎。" })
    {
        var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new(), new FakeProvider("雨胎每圈快 0.512 秒。" + action));
        var reply = await orchestrator.PhraseSituationReportAsync(chineseReport, snapshot, true, "zh-HK");
        True(!reply.UsedCloudModel && reply.Answer == chineseReport.Answer,
            "Chinese unsupported pit recommendation was accepted");
    }
    // Reproduce the logged response: the first sentence is factual, the second
    // sentence must never be returned for playback after the stream completes.
    var streamed = new RaceEngineerOrchestrator(SeedEngine(), new(), new StreamingFakeProvider(factual + " Box now."));
    var spoken = new List<string>();
    var streamedReply = await streamed.PhraseSituationReportAsync(report, snapshot, true, "en",
        interactionMode: "automatic_report", streamedSentenceReady: sentence => spoken.Add(sentence.Text));
    True(spoken.SequenceEqual(new[] { factual }) && streamedReply.Answer == report.Answer && !streamedReply.UsedCloudModel,
        "A valid streamed prefix let the unauthorized final pit call through");
    var unsafeFirst = new RaceEngineerOrchestrator(SeedEngine(), new(), new StreamingFakeProvider("Box now. " + factual));
    spoken.Clear();
    var unsafeReply = await unsafeFirst.PhraseSituationReportAsync(report, snapshot, true, "en",
        streamedSentenceReady: sentence => spoken.Add(sentence.Text));
    True(spoken.Count == 0 && !unsafeReply.UsedCloudModel, "An unsafe first sentence reached audio");
    var valid = new RaceEngineerOrchestrator(SeedEngine(), new(), new FakeProvider(factual));
    True((await valid.PhraseSituationReportAsync(report, snapshot, true, "en")).UsedCloudModel,
        "A factual tyre crossover was rejected");
    // Reporting another car's observed switch is a fact, not a command to us.
    True(SituationReportActionPolicy.IsConsistent(
        "Car 5 was the first car to switch to wet tyres.", request.ToolResult.Fields) &&
        SituationReportActionPolicy.IsConsistent("5號車是首台改用雨胎的車。", request.ToolResult.Fields),
        "Observed opponent tyre-switch facts were mistaken for player advice");

    foreach (var (action, message) in new[] { ("box_this_lap", "Fuel is critical. Box this lap."),
                 ("save_fuel_or_box", "Fuel is short. Consider pitting."),
                 ("prepare_to_box", "Fuel range is limited. Prepare to box.") })
    {
        var authorizedItem = item with { EventType = "fuel_critical", Facts = new Dictionary<string, object?> { ["action"] = action } };
        var authorizedReport = report with { SelectedItems = [authorizedItem] };
        var authorizedRequest = AiRequestFactory.CreateSituationReport(authorizedReport, snapshot, "en", "automatic_report");
        True(!SituationReportActionPolicy.IsConsistent("The pit window is closing. Prepare to box.", authorizedRequest.ToolResult.Fields),
            "A fuel pit permission authorized an unsupported pit-window closure");
        var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new(), new FakeProvider(message));
        True((await orchestrator.PhraseSituationReportAsync(authorizedReport, snapshot, true, "en")).UsedCloudModel,
            "A locally authorized pit action was rejected");
        if (action != "box_this_lap")
        {
            var escalated = new RaceEngineerOrchestrator(SeedEngine(), new(), new FakeProvider("Box now."));
            True(!(await escalated.PhraseSituationReportAsync(authorizedReport, snapshot, true, "en")).UsedCloudModel,
                "Preparation or consideration was escalated to an immediate pit call");
        }
    }
    Console.WriteLine($"DEMO {factual} Box now. -> {streamedReply.Answer} [action_rejected_local_fallback]");
}

static Task TestCornerAbs()
{
    var map = new TrackLandmarkCatalog().Find("spielberg gp", 4283)!;
    var corner = map.Landmarks.First(c => c.EndPercent - c.StartPercent > .01);
    var origin = DateTimeOffset.UtcNow;
    var results = new List<object>();
    foreach (var mode in new[] { "high", "half", "one_lap", "missing", "yellow", "offtrack", "pit", "stale", "gap", "recovery",
        "short_brake", "missing_brake", "disconnect", "unknown_track", "qualifying", "pit_exit" })
    {
        var strategy = new StrategyEngine();
        var clock = origin;
        var reports = new SituationReportEngine(strategy, () => clock);
        var answers = new List<string>();
        var expected = mode is "high" or "pit_exit" ? 1 : mode == "recovery" ? 2 : 0;
        var interval = 1d / 60;
        for (var lap = 1; lap <= 8; lap++)
        for (var step = 0; step < 7200; step++)
        {
            if (mode == "gap" && lap >= 3 && step is >= 3500 and <= 3512) continue;
            var pct = step / 7200d;
            var inside = pct >= corner.StartPercent && pct < corner.EndPercent;
            var relative = (pct - corner.StartPercent) / (corner.EndPercent - corner.StartPercent);
            var high = mode != "half" && (mode != "one_lap" || lap == 2) && (mode != "recovery" || lap != 4);
            clock = origin.AddSeconds(((lap - 1) * 7200 + step) * interval);
            var s = new RaceSnapshot { Timestamp = clock, IsConnected = true, DataAge = TimeSpan.Zero,
                TrackCode = "spielberg gp", TrackLengthMeters = 4283, SessionType = "Race", SessionName = "Race",
                Lap = lap, LapDistance = pct, TrackSurface = 3, Brake = inside ? .7 : 0,
                BrakeAbsActive = inside && high && relative < .8 };
            if (mode == "half")
            {
                var start = (int)Math.Ceiling(corner.StartPercent * 7200) + 2;
                var duration = ((int)((corner.EndPercent - corner.StartPercent) * 7200) - 6) / 2 * 2;
                s = s with { Brake = step >= start && step < start + duration ? .7 : 0,
                    BrakeAbsActive = step >= start && step < start + duration / 2 };
            }
            if (mode == "short_brake")
                s = s with { Brake = inside && relative < .02 ? .7 : 0, BrakeAbsActive = true };
            if (lap >= 3 && mode is not ("high" or "recovery" or "half" or "one_lap"))
                s = mode switch {
                    "missing" => s with { BrakeAbsActive = null },
                    "yellow" => s with { SessionFlags = 8 },
                    "offtrack" => s with { TrackSurface = 0 },
                    "pit" => s with { OnPitRoad = true },
                    "stale" => s with { DataAge = TimeSpan.FromSeconds(1) },
                    "missing_brake" => s with { Brake = null },
                    "disconnect" => s with { IsConnected = false },
                    "unknown_track" => s with { TrackCode = "unmapped" },
                    "qualifying" => s with { SessionType = "Qualifying", SessionName = "Qualifying" },
                    "pit_exit" when lap == 3 => s with { OnPitRoad = true },
                    _ => s };
            strategy.ObserveCornerSegments(s);
            if (step % 15 != 0) continue;
            var report = reports.BuildAutomatic(s, "zh-HK");
            if (report.SelectedItems.Any(i => i.EventType == "repeated_corner_abs"))
            {
                True(!inside && s.Brake == 0, "ABS report interrupted braking/corner");
                if (mode == "pit_exit") Equal(7, lap);
                answers.Add(report.Answer);
            }
        }
        Equal(expected, answers.Count);
        results.Add(new { scenario = mode, reports = answers.Count, answers });
    }
    Console.WriteLine(JsonSerializer.Serialize(results));
    return Task.CompletedTask;
}

static async Task TestRepairSdkFields()
{
    var strategy = new StrategyEngine();
    ToolResult Read(RaceSnapshot s) => strategy.Execute(new(EngineerIntent.Repairs, null, 1, "test"), s);
    var snapshot = new RaceSnapshot { IsConnected = true, Timestamp = DateTimeOffset.UtcNow,
        OnPitRoad = true, Repairs = new(true, false, 42, 99) };
    Equal(42d, (double)Read(snapshot).Fields["required_seconds"]!);
    True(LocalTemplateAiProvider.Format(Read(snapshot), "en").Contains("42 seconds"), "Repair timer missing from answer");
    var neededOnly = Read(snapshot with { Repairs = new(true, false, null) });
    True(LocalTemplateAiProvider.Format(neededOnly, "en").Contains("time is not available"), "Needed flag became a duration");
    True(LocalTemplateAiProvider.Format(Read(snapshot with { Repairs = new(false, false, null) }), "en")
        .Contains("No required or optional"), "Known false flags were not distinguished from missing data");
    True(LocalTemplateAiProvider.Format(Read(snapshot with { Repairs = new(null, null, null) }), "en")
        .Contains("unavailable"), "Unknown flags became no damage");
    var legacy = JsonSerializer.Deserialize<RepairSnapshot>("{\"RequiredSeconds\":1,\"OptionalSeconds\":0,\"RemainingSeconds\":42}")!;
    True(legacy.RequiredNeeded is null && legacy.OptionalNeeded is null,
        "Legacy numeric flags were accepted as repair facts");
    Equal(snapshot.Repairs, JsonSerializer.Deserialize<RepairSnapshot>(JsonSerializer.Serialize(snapshot.Repairs))!);
    True(Read(snapshot).Fields["optional_seconds"] is null, "False flag leaked optional timer");
    foreach (var sample in new[] { snapshot with { OnPitRoad = false },
        snapshot with { Repairs = new(true, false, double.NaN) },
        snapshot with { Repairs = new(true, false, -1) },
        snapshot with { Repairs = new(true, false, 0) },
        snapshot with { Repairs = new(null, null, 42) },
        snapshot with { DataAge = TimeSpan.FromSeconds(1) }, snapshot with { IsConnected = false } })
        True(Read(sample).Fields["required_seconds"] is null, "Invalid timer was speakable");
    True(Read(snapshot with { DataAge = TimeSpan.FromSeconds(1) }).Fields["required_needed"] is null,
        "Stale repair flag remained live");
    Equal(15d, (double)Read(snapshot with { Repairs = new(false, true, 42, 15) }).Fields["optional_seconds"]!);
    if (!OperatingSystem.IsWindows()) return;
    var name = "Local\\RaceEngineerRepairFixture" + Guid.NewGuid().ToString("N");
    using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(name, 16384);
    using var view = map.CreateViewAccessor();
    view.Write(0, 2); view.Write(4, 1); view.Write(12, 1);
    view.Write(24, 6); view.Write(28, 112); view.Write(32, 1); view.Write(36, 128);
    view.Write(48, 10); view.Write(52, 8192);
    var variables = new[] { ("PitRepairNeeded", 1, 20), ("PitOptRepairNeeded", 1, 21),
        ("PitRepairLeft", 4, 24), ("PitOptRepairLeft", 4, 28), ("Brake", 4, 36), ("BrakeABSactive", 1, 40) };
    for (var i = 0; i < variables.Length; i++)
    {
        var (field, type, offset) = variables[i]; var header = 112 + 144 * i;
        view.Write(header, type); view.Write(header + 4, offset); view.Write(header + 8, 1);
        var bytes = Encoding.ASCII.GetBytes(field); view.WriteArray(header + 16, bytes, 0, bytes.Length);
    }
    view.Write(8212, (byte)1); view.Write(8213, (byte)0);
    view.Write(8216, 42.5f); view.Write(8220, 15.25f);
    view.Write(8228, .75f); view.Write(8232, (byte)1);
    await using var source = new IracingSharedMemorySource(name);
    var first = (await source.ReadAsync())!;
    True(first.Repairs.RequiredNeeded == true && first.Repairs.OptionalNeeded == false, "SDK bool decoding failed");
    Equal(42.5, first.Repairs.RemainingSeconds!.Value);
    Equal(.75, first.Brake!.Value);
    True(first.BrakeAbsActive == true, "SDK ABS flag lost");
    Equal(15.25, first.Repairs.OptionalRemainingSeconds!.Value);
    Equal(first.Timestamp, (await source.ReadAsync())!.Timestamp);
    view.Write(8212, (byte)0); view.Write(8213, (byte)1); view.Write(48, 11);
    var changed = (await source.ReadAsync())!;
    True(changed.Repairs.RequiredNeeded == false && changed.Repairs.OptionalNeeded == true, "Flag transition lost");
    view.Write(4, 0); True(await source.ReadAsync() is null, "Disconnected repair facts accepted");
    view.Write(4, 1); view.Write(24, 0); view.Write(48, 12);
    var missing = (await source.ReadAsync())!.Repairs;
    True(missing.RequiredNeeded is null && missing.OptionalNeeded is null && missing.RemainingSeconds is null,
        "Missing SDK repair fields became zero or false");
}

static async Task TestIncidentSlangQueries()
{
    var now = DateTimeOffset.UtcNow;
    var snapshot = new RaceSnapshot { Timestamp = now, IsConnected = true, TeamIncidentCount = 12, PlayerIncidentCount = 4, IncidentLimit = 17 };
    var router = new LocalIntentRouter();
    var app = new RaceEngineerOrchestrator(new StrategyEngine(), router, new LocalTemplateAiProvider(router), utcNow: () => now);
    foreach (var question in new[] { "我还剩多少个叉？", "还能吃几个叉", "還剩幾個叉", "还剩多少X", "我还能吃几个 x？", "还剩几Ｘ", "How many more incident points before the limit?" })
    {
        True(IncidentQuery.IsQuestion(question), $"Missed incident slang: {question}");
        Equal(EngineerIntent.IncidentStatus, router.Detect(question).Intent);
        True(QueryToolScope.ExplicitTools(question).Contains("incident_status"), "Missing query scope");
        var reply = await app.AskAsync(question, snapshot, true, "zh-CN",
            resolvedDecision: new(EngineerIntent.SessionRemaining, null, .95, "wrong-semantic-hint"));
        Equal(EngineerIntent.IncidentStatus, reply.Decision.Intent);
        True(reply.Answer.Contains("5") && reply.Answer.Contains("取消资格") && !reply.Answer.Contains("叉"), "Wrong remaining incident answer: " + reply.Answer);
    }
    var current = await app.AskAsync("我现在几个叉？", snapshot, false, "zh-CN");
    True(current.Answer.Contains("12") && !current.Answer.Contains("叉"), "Current team count was lost");
    foreach (var question in new[] { "还剩多少圈", "前车差几秒", "X轴", "Turn X", "经过交叉路口", "前车几个叉", "我的Box还有几圈", "我的Xbox还有电吗" })
        True(!IncidentQuery.IsQuestion(question), "False incident match: " + question);
    foreach (var missing in new[] { snapshot with { TeamIncidentCount = null, PlayerIncidentCount = null }, snapshot with { IncidentLimit = null }, snapshot with { IncidentLimit = -1 }, snapshot with { DataAge = TimeSpan.FromSeconds(1) }, snapshot with { IsConnected = false } })
    {
        var result = IncidentQuery.Build(missing, "还剩几个叉");
        True(result.Fields["points_to_dq_limit"] is null, "Unavailable incident range was invented");
        if (missing.DataAge > TimeSpan.FromMilliseconds(500) || !missing.IsConnected)
            True(!AiRequestFactory.CreateAllowedNumbers(result).Any(), "Stale incident numbers remained speakable");
        True(LocalTemplateAiProvider.Format(result, "zh-CN").Contains("无法确认"), "Missing-data answer was not explicit");
    }
    var reached = IncidentQuery.Build(snapshot with { TeamIncidentCount = 19 }, "还剩几个叉");
    True(LocalTemplateAiProvider.Format(reached, "en").Contains("Check race control"), "Over-limit query inferred a penalty type");
}

static async Task TestIncidentSdkFields()
{
    if (!OperatingSystem.IsWindows()) return;
    var name = "Local\\RaceEngineerIncidentFixture" + Guid.NewGuid().ToString("N");
    using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(name, 16384);
    using var view = map.CreateViewAccessor();
    view.Write(0, 2); view.Write(4, 1); view.Write(12, 1);
    var yaml = Encoding.UTF8.GetBytes("WeekendInfo:\n  WeekendOptions:\n    IncidentLimit: 17\n\0");
    view.Write(16, yaml.Length); view.Write(20, 4096); view.WriteArray(4096, yaml, 0, yaml.Length);
    view.Write(24, 2); view.Write(28, 112); view.Write(32, 1); view.Write(36, 128);
    view.Write(48, 10); view.Write(52, 8192);
    var names = new[] { "PlayerCarMyIncidentCount", "PlayerCarTeamIncidentCount" };
    for (var i = 0; i < names.Length; i++)
    {
        var header = 112 + 144 * i;
        view.Write(header, 2); view.Write(header + 4, 20 + i * 12); view.Write(header + 8, 1);
        var bytes = Encoding.ASCII.GetBytes(names[i]); view.WriteArray(header + 16, bytes, 0, bytes.Length);
    }
    view.Write(8212, 9); view.Write(8224, 13);
    await using var source = new IracingSharedMemorySource(name);
    var first = (await source.ReadAsync())!;
    Equal(9, first.PlayerIncidentCount ?? -1); Equal(13, first.TeamIncidentCount ?? -1); Equal(17, first.IncidentLimit ?? -1);
    var sameTick = (await source.ReadAsync())!;
    Equal(first.Timestamp, sameTick.Timestamp);
    view.Write(8212, -1); view.Write(8224, 16); view.Write(48, 11);
    var changed = (await source.ReadAsync())!;
    True(changed.PlayerIncidentCount is null, "Negative incident sentinel was accepted");
    Equal(16, changed.TeamIncidentCount ?? -1);
    view.Write(4, 0);
    True(await source.ReadAsync() is null, "Disconnected fixture produced incident facts");
    view.Write(4, 1); view.Write(24, 0); view.Write(48, 12);
    var reconnected = (await source.ReadAsync())!;
    True(reconnected.TeamIncidentCount is null, "Missing SDK field was converted to zero");
}

static Task TestDriverDisciplineWarnings()
{
    var map = new TrackLandmarkCatalog().Find("spielberg gp", 4283)!;
    var corner = map.Landmarks.First(c => c.EndPercent > c.StartPercent);
    var at = (corner.StartPercent + corner.EndPercent) / 2;
    var origin = DateTimeOffset.UtcNow;
    var tracker = new TrackLimitsTracker();
    var cornerStrategy = new StrategyEngine();
    var elapsed = 0d;
    RaceSnapshot Sample(int lap, double pct, int surface = 3) => new()
    {
        Timestamp = origin.AddSeconds(elapsed += .02), IsConnected = true, DataAge = TimeSpan.Zero,
        TrackCode = "spielberg gp", TrackLengthMeters = 4283, SessionType = "Race", SessionName = "Race",
        Lap = lap, LapDistance = pct, TrackSurface = surface, ActiveDriverUserId = 1
    };
    RaceSnapshot current = Sample(1, 0);
    void Lap(int lap, bool off)
    {
        for (var step = 0; step < 1000; step++)
        {
            var pct = step / 1000d;
            var surface = off && Math.Abs(pct - at) < .002 ? 0 : 3;
            current = Sample(lap, pct, surface);
            tracker.Observe(current);
            cornerStrategy.ObserveCornerSegments(current);
        }
    }
    Lap(1, true); Lap(2, true);
    Equal(0, tracker.Candidates(current, true, false).Count);
    Lap(3, true);
    var warnings = tracker.Candidates(current, true, false);
    Equal(1, warnings.Count);
    True(warnings[0].Message.Contains(corner.DisplayName), "Offtrack warning lost the landmark name");
    var cornerClock = current.Timestamp;
    var cornerReports = new SituationReportEngine(cornerStrategy, () => cornerClock);
    True(cornerReports.BuildAutomatic(current, "en").SelectedItems.Any(item => item.EventType == "repeated_corner_offtrack"),
        "Three-lap offtrack did not enter the automatic radio path");
    cornerClock = cornerClock.AddSeconds(61);
    True(cornerReports.BuildAutomatic(current, "en").SelectedItems.All(item => item.EventType != "repeated_corner_offtrack"),
        "Same offtrack episode repeated after cooldown");
    var strategy = new StrategyEngine();
    // Incident warnings share the existing global radio cooldown and severity deduplication.
    var now = origin;
    var reports = new SituationReportEngine(strategy, () => now);
    var incidents = current with { Timestamp = now, IncidentLimit = 17, TeamIncidentCount = 6 };
    True(IncidentWarnings.Build(incidents, true) is null, "11 remaining should not trigger a warning");
    incidents = incidents with { TeamIncidentCount = 7 };
    True(reports.BuildAutomatic(incidents, "en").SelectedItems.Any(i => i.EventType == "incident_limit_warning"), "Missing 10-point warning");
    now = now.AddSeconds(61);
    incidents = incidents with { Timestamp = now, TeamIncidentCount = 8 };
    True(reports.BuildAutomatic(incidents, "en").SelectedItems.All(i => i.EventType != "incident_limit_warning"), "9 remaining repeated the 10-point warning");
    incidents = incidents with { TeamIncidentCount = 13 };
    True(reports.BuildAutomatic(incidents, "en").SelectedItems.Any(i => i.EventType == "incident_limit_warning"), "Missing 4-point warning");
    now = now.AddSeconds(61);
    incidents = incidents with { Timestamp = now, TeamIncidentCount = 14 };
    True(reports.BuildAutomatic(incidents, "en").SelectedItems.All(i => i.EventType != "incident_limit_warning"), "Same incident severity repeated");
    incidents = incidents with { TeamIncidentCount = 16 };
    True(reports.BuildAutomatic(incidents, "en").SelectedItems.Any(i => i.EventType == "incident_limit_warning"), "1-point warning did not escalate");
    incidents = incidents with { TeamIncidentCount = 17 };
    True(reports.BuildAutomatic(incidents, "en").SelectedItems.Count == 0, "Incident warnings bypassed shared cooldown");
    True(IncidentWarnings.Build(incidents with { TeamIncidentCount = null }, true) is null, "Missing count treated as zero");
    True(IncidentWarnings.Build(incidents with { IncidentLimit = null }, true) is null, "Unknown limit guessed");
    True(IncidentWarnings.Build(incidents with { IncidentLimit = -1 }, true) is null, "Unlimited session produced DQ warning");
    True(IncidentWarnings.Build(incidents with { DataAge = TimeSpan.FromSeconds(1) }, true) is null, "Stale incident warning");
    True(IncidentWarnings.Build(incidents with { TeamIncidentCount = 50 }, true)!.Message.Contains("Check race control"), "Jumping count inferred a penalty type");
    Equal(17, SessionInfoParser.Parse("WeekendInfo:\n  WeekendOptions:\n    IncidentLimit: 17\n").IncidentLimit ?? -1);
    True(SessionInfoParser.Parse("WeekendInfo:\n  WeekendOptions:\n    IncidentLimit: unlimited\n").IncidentLimit is null, "Unlimited parsed as a threshold");
    True(SessionInfoParser.Parse("WeekendInfo:\n  IncidentLimit: 17\n").IncidentLimit is null, "Incident limit was read outside WeekendOptions");

    Lap(4, false); Lap(5, true); Lap(6, true);
    Equal(0, tracker.Candidates(current, true, false).Count);
    Lap(7, true);
    Equal(1, tracker.Candidates(current, true, false).Count);
    tracker.Observe(current with { Timestamp = current.Timestamp.AddMilliseconds(20), OnPitRoad = true });
    Equal(0, tracker.Candidates(current, true, false).Count);
    Lap(8, true); Lap(9, true);
    Equal(0, tracker.Candidates(current, true, false).Count);
    tracker.Observe(current with { Timestamp = current.Timestamp.AddMilliseconds(20), DataAge = TimeSpan.FromSeconds(1) });
    Equal(0, tracker.Candidates(current, true, false).Count);

    var riskTracker = new WetCornerRiskTracker();
    var riskNow = origin;
    const double riskSpeed = 50;
    var approach = corner.StartPercent - riskSpeed * 10 / 4283d;
    if (approach < 0) approach += 1;
    var carStates = new Dictionary<int, int> { [10] = 3, [11] = 3, [12] = 3 };
    RaceSnapshot WetRiskSample(int flags = 0, TrackWetnessState wetness = TrackWetnessState.ModeratelyWet) => new()
    {
        Timestamp = riskNow, IsConnected = true, DataAge = TimeSpan.Zero, TrackCode = "spielberg gp",
        TrackLengthMeters = 4283, SessionType = "Race", SessionName = "Wet risk race", Lap = 5,
        LapDistance = approach, SpeedMs = riskSpeed, TrackSurface = 3, SessionFlags = flags,
        Weather = new(18, 20, .04, wetness, true, 3),
        Opponents = carStates.Select(pair => new OpponentSnapshot(pair.Key, pair.Key, pair.Key, 5, at,
            null, null, false, TrackSurface: pair.Value)).ToArray()
    };
    riskTracker.Observe(WetRiskSample());
    foreach (var carIndex in carStates.Keys.ToArray())
    {
        riskNow = riskNow.AddMilliseconds(100);
        carStates[carIndex] = 0;
        riskTracker.Observe(WetRiskSample());
        if (carIndex != 12)
            Equal(0, riskTracker.Candidates(WetRiskSample(), true, false).Count);
        riskNow = riskNow.AddMilliseconds(100);
        carStates[carIndex] = 3;
        riskTracker.Observe(WetRiskSample());
    }
    var wetRisk = riskTracker.Candidates(WetRiskSample(), true, false);
    True(wetRisk.Count == 1, $"Expected one wet multi-car warning, got {wetRisk.Count}");
    Equal("wet_corner_offtracks", wetRisk[0].EventType);
    True(wetRisk[0].Message.Contains(corner.DisplayName) && wetRisk[0].Message.Contains("Several cars"),
        "Wet multi-car risk warning lost its corner or cautious wording");
    True(riskTracker.Candidates(WetRiskSample(), false, false).Single().Message.Contains("多輛車"),
        "Chinese wet multi-car warning was unavailable");
    True(riskTracker.Candidates(WetRiskSample(flags: RaceSessionFlagRules.Yellow), true, false).Count == 0,
        "Yellow flag did not suppress wet-corner inference");
    True(riskTracker.Candidates(WetRiskSample() with
        {
            SessionType = "Lone Qualify",
            SessionName = "QUALIFY"
        }, true, false).Count == 0,
        "Qualifying produced a wet-corner risk candidate");
    True(riskTracker.Candidates(WetRiskSample() with { DataAge = TimeSpan.FromSeconds(1) }, true, false).Count == 0,
        "Stale wet-corner risk was speakable");
    True(riskTracker.Candidates(WetRiskSample() with { LapDistance = corner.EndPercent + .01 }, true, false).Count == 0,
        "Wet-corner risk was announced a lap too early");
    riskNow = riskNow.AddSeconds(121);
    True(riskTracker.Candidates(WetRiskSample(), true, false).Count == 0, "Expired wet-corner observations remained active");

    var dryTracker = new WetCornerRiskTracker();
    riskNow = origin;
    carStates = new() { [10] = 3, [11] = 3, [12] = 3 };
    dryTracker.Observe(WetRiskSample(wetness: TrackWetnessState.Dry) with
        { Weather = new(18, 20, 0, TrackWetnessState.Dry, false, 3) });
    foreach (var carIndex in carStates.Keys.ToArray())
    {
        riskNow = riskNow.AddMilliseconds(100); carStates[carIndex] = 0;
        dryTracker.Observe(WetRiskSample(wetness: TrackWetnessState.Dry) with
            { Weather = new(18, 20, 0, TrackWetnessState.Dry, false, 3) });
        riskNow = riskNow.AddMilliseconds(100); carStates[carIndex] = 3;
        dryTracker.Observe(WetRiskSample(wetness: TrackWetnessState.Dry) with
            { Weather = new(18, 20, 0, TrackWetnessState.Dry, false, 3) });
    }
    Equal(0, dryTracker.Candidates(WetRiskSample(wetness: TrackWetnessState.Dry) with
        { Weather = new(18, 20, 0, TrackWetnessState.Dry, false, 3) }, true, false).Count);

    var slowTracker = new ForwardHazardTracker();
    riskNow = origin;
    carStates = new() { [20] = 3 };
    slowTracker.Observe(WetRiskSample());
    carStates[20] = 0;
    for (var sample = 0; sample < 12; sample++)
    {
        riskNow = riskNow.AddMilliseconds(250);
        slowTracker.Observe(WetRiskSample());
    }
    var slowRisk = slowTracker.Candidates(WetRiskSample(), true, false);
    True(slowRisk.Any(item => item.EventType == "forward_incident" && item.Message.Contains("Incident ahead")),
        "Sustained slow off-track car did not produce an immediate incident warning");
    True(slowTracker.Candidates(WetRiskSample(), false, false).Any(item => item.Message.Contains("事故車")),
        "Chinese forward-incident warning was unavailable");
    carStates[20] = 3;
    riskNow = riskNow.AddMilliseconds(250);
    var recoveredSample = WetRiskSample() with
    {
        Opponents = [new OpponentSnapshot(20, 20, 20, 5, at + .001, null, null, false, TrackSurface: 3)]
    };
    slowTracker.Observe(recoveredSample);
    True(slowTracker.Candidates(WetRiskSample(), true, false).All(item => item.EventType != "forward_incident"),
        "A slow car that resumed moving remained hazardous");

    var dryAllClassTracker = new ForwardHazardTracker();
    riskNow = origin;
    var dryAllClass = WetRiskSample(wetness: TrackWetnessState.Dry) with
    {
        Weather = new(18, 20, 0, TrackWetnessState.Dry, false, 3),
        PlayerClassId = 10,
        Opponents = [new OpponentSnapshot(30, 30, 30, 5, at, null, null, false, ClassId: 99, TrackSurface: 3)]
    };
    dryAllClassTracker.Observe(dryAllClass);
    for (var sample = 0; sample < 12; sample++)
    {
        riskNow = riskNow.AddMilliseconds(250);
        dryAllClass = dryAllClass with { Timestamp = riskNow };
        dryAllClassTracker.Observe(dryAllClass);
    }
    True(dryAllClassTracker.Candidates(dryAllClass, true, false).Any(item =>
            item.EventType == "forward_incident" && item.Facts.GetValueOrDefault("opponent_car_index") is 30),
        "Dry stopped car from another class was not reported");
    True(dryAllClassTracker.Candidates(dryAllClass with { SessionFlags = RaceSessionFlagRules.Yellow }, true, false)
            .Any(item => item.EventType == "forward_incident"),
        "A specific stopped-car hazard was incorrectly suppressed by yellow flags");
    True(dryAllClassTracker.Candidates(dryAllClass with { LapDistance = at + .01 }, true, false)
            .All(item => item.EventType != "forward_incident"),
        "A stopped car behind the player was announced as a forward hazard");

    var qualifyingTracker = new ForwardHazardTracker();
    riskNow = origin;
    var qualifying = dryAllClass with
        { Timestamp = riskNow, SessionType = "Lone Qualify", SessionName = "QUALIFY" };
    qualifyingTracker.Observe(qualifying);
    for (var sample = 0; sample < 12; sample++)
    {
        riskNow = riskNow.AddMilliseconds(250);
        qualifying = qualifying with { Timestamp = riskNow };
        qualifyingTracker.Observe(qualifying);
    }
    True(qualifyingTracker.Candidates(qualifying, true, false).Count == 0,
        "Qualifying produced a forward-incident candidate from frozen opponent state");

    var unmappedTracker = new ForwardHazardTracker();
    riskNow = origin;
    var unmapped = dryAllClass with { Timestamp = riskNow, TrackCode = "unmapped-fixture", SessionName = "Unmapped race" };
    unmappedTracker.Observe(unmapped);
    for (var sample = 0; sample < 12; sample++)
    {
        riskNow = riskNow.AddMilliseconds(250);
        unmapped = unmapped with { Timestamp = riskNow };
        unmappedTracker.Observe(unmapped);
    }
    var unmappedRisk = unmappedTracker.Candidates(unmapped, true, false).Single(item => item.EventType == "forward_incident");
    True(unmappedRisk.Message == "Incident ahead — a car is stopped on track. Take care." && unmappedRisk.Facts.GetValueOrDefault("corner_id") is null,
        "Unmapped-track stopped car did not use the safe generic warning");

    var forwardHazardStrategy = new StrategyEngine();
    riskNow = origin;
    var forwardHazardSample = dryAllClass with
        { Timestamp = riskNow, SessionName = "All-class forward hazard race", SessionFlags = 0 };
    forwardHazardStrategy.ObserveCornerSegments(forwardHazardSample);
    for (var sample = 0; sample < 12; sample++)
    {
        riskNow = riskNow.AddMilliseconds(250);
        forwardHazardSample = forwardHazardSample with { Timestamp = riskNow };
        forwardHazardStrategy.ObserveCornerSegments(forwardHazardSample);
    }
    var forwardHazardReports = new SituationReportEngine(forwardHazardStrategy, () => riskNow);
    True(forwardHazardReports.BuildAutomatic(forwardHazardSample, "en").SelectedItems
            .Any(item => item.EventType == "forward_incident"),
        "All-class forward hazard did not enter automatic radio");

    var riskStrategy = new StrategyEngine();
    riskNow = origin;
    carStates = new() { [10] = 3, [11] = 3, [12] = 3 };
    riskStrategy.ObserveCornerSegments(WetRiskSample());
    foreach (var carIndex in carStates.Keys.ToArray())
    {
        riskNow = riskNow.AddMilliseconds(100); carStates[carIndex] = 0; riskStrategy.ObserveCornerSegments(WetRiskSample());
        riskNow = riskNow.AddMilliseconds(100); carStates[carIndex] = 3; riskStrategy.ObserveCornerSegments(WetRiskSample());
    }
    var riskClock = riskNow;
    var riskReports = new SituationReportEngine(riskStrategy, () => riskClock);
    var automaticRisk = riskReports.BuildAutomatic(WetRiskSample(), "en");
    True(automaticRisk.SelectedItems.Any(item => item.EventType == "wet_corner_offtracks"),
        "Wet-corner risk did not enter automatic radio");
    riskClock = riskClock.AddSeconds(61);
    True(riskReports.BuildAutomatic(WetRiskSample(), "en").SelectedItems.All(item => item.EventType != "wet_corner_offtracks"),
        "Unchanged wet-corner risk repeated after cooldown");
    return Task.CompletedTask;
}

static async Task TestReportFollowUp()
{
    var now = DateTimeOffset.UtcNow;
    var snapshot = LiveFuzzySnapshot(8, 37, 96.4, 3, -2) with { Timestamp = now, DataAge = TimeSpan.Zero };
    var item = new SituationReportItem("rear_pressure", "traffic", 90, .9, 2, "The car behind is closing.",
        new Dictionary<string, object?> { ["opponent_car_index"] = 6 });
    var report = new SituationReport(item.Message, "mid_race", [item], [item], []);
    var context = new ReportFollowUpContext();
    context.Present(report, snapshot, now);
    Equal(6, context.Resolve("他差在哪里？", snapshot, now)?.CarIndex ?? -1);
    True(context.Resolve("Where is he gaining?", snapshot, now)?.Question.Contains("彎道") == true, "English location follow-up lost its metric");
    True(context.Resolve("前車快多少？", snapshot, now) is null, "Explicit subject was replaced by report context");
    True(context.Resolve("他差在哪里？", snapshot, now.AddSeconds(31)) is null, "Expired report remained referencable");
    context.Present(report, snapshot, now);
    True(context.Resolve("他差在哪里？", snapshot with { SessionName = "another session" }, now) is null, "Report crossed sessions");
    context.Present(report, snapshot, now);
    True(context.Resolve("他差在哪里？", snapshot with { Lap = 11 }, now) is null, "Report crossed the lap limit");
    context.Present(report with { SelectedItems = [item, item] }, snapshot, now);
    True(context.Resolve("他差在哪里？", snapshot, now) is null, "Multi-event report guessed a subject");

    var strategy = new StrategyEngine();
    strategy.Observe(snapshot);
    var local = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(),
        new LocalTemplateAiProvider(new LocalIntentRouter()), () => snapshot, () => now);
    await local.AskAsync("How much fuel remains?", snapshot, false, "en");
    var before = local.BuildVoiceQuery("before", snapshot, "en").ConversationContext!;
    local.RecordPresentedReport(report, snapshot);
    True(before.SequenceEqual(local.BuildVoiceQuery("after", snapshot, "en").ConversationContext!), "Report modified PTT topic history");
    var reply = await local.AskAsync("他差在哪里？", snapshot, false, "en");
    Equal(EngineerIntent.CornersBehind, reply.Decision.Intent);
    True(!reply.Answer.Contains("did not understand"), "Report follow-up fell through to Unknown");

    local.RecordPresentedReport(report, snapshot);
    snapshot = snapshot with { Opponents = snapshot.Opponents.Where(car => car.CarIndex != 6).ToArray() };
    Equal("report_follow_up_unavailable", (await local.AskAsync("Where is he gaining?", snapshot, false, "en")).ToolResult.ToolName);
    snapshot = LiveFuzzySnapshot(8, 37, 96.4, 3, -2) with { Timestamp = now, DataAge = TimeSpan.Zero };
    local.RecordPresentedReport(report, snapshot);
    snapshot = snapshot with { DataAge = TimeSpan.FromSeconds(1) };
    Equal("report_follow_up_unavailable", (await local.AskAsync("他差在哪里？", snapshot, false, "en")).ToolResult.ToolName);

    snapshot = snapshot with { DataAge = TimeSpan.Zero };
    var provider = new FakeProvider("ignored", new(EngineerIntent.CornersBehind, null, [],
        "Corner comparison data is not ready yet.", .8, "Fake", SelectedTools: ["corners_behind"]));
    var model = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider, () => snapshot, () => now);
    model.RecordPresentedReport(report, snapshot);
    await model.AskAsync("Where is he gaining?", snapshot, true, "en");
    True(provider.LastPlanRequest?.AvailableTools.ContainsKey("corners_behind") == true, "Model did not receive the resolved rear comparison tool");
}

static async Task TestPttContext()
{
    var strategy = SeedEngine();
    var router = new LocalIntentRouter();
    var provider = new FakeProvider("Stay on dry tyres and monitor grip.");
    var orchestrator = new RaceEngineerOrchestrator(strategy, router, provider);
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        SessionName = "Race 1",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackName = "Spa",
        LapsRemaining = 30,
        CurrentTireCompoundType = "Dry",
        Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2)
    };

    var weather = await orchestrator.AskAsync("Is it raining?", snapshot, false, "en");
    Equal(EngineerIntent.Weather, weather.Decision.Intent);
    var followUp = await orchestrator.AskAsync("What should I do now?", snapshot, false, "en");
    Equal(EngineerIntent.TyreRecommendation, followUp.Decision.Intent);
    Equal("ptt-context", followUp.Decision.Source);
    Equal("get_tyre_recommendation", followUp.ToolResult.ToolName);

    var beforeReport = orchestrator.BuildVoiceQuery("context-before-report", snapshot, "en").ConversationContext ?? [];
    True(beforeReport.Count == 2 && beforeReport.Last().Topic == "tyres",
        "PTT context must contain the recent weather follow-up topic");
    var report = new SituationReportEngine(strategy).Build(snapshot, "en");
    await orchestrator.PhraseSituationReportAsync(report, snapshot, true, "en");
    var afterReport = orchestrator.BuildVoiceQuery("context-after-report", snapshot, "en").ConversationContext ?? [];
    True(beforeReport.SequenceEqual(afterReport), "Button Report must not modify PTT conversation context");

    var explicitFuel = await orchestrator.AskAsync("How much fuel remains?", snapshot, false, "en");
    Equal(EngineerIntent.FuelStatus, explicitFuel.Decision.Intent);
    await orchestrator.AskAsync("cancel", snapshot, false, "en");
    True((orchestrator.BuildVoiceQuery("context-after-cancel", snapshot, "en").ConversationContext ?? []).Count == 0,
        "Cancel must clear PTT context");

    await orchestrator.AskAsync("Is it raining?", snapshot, false, "en");
    var newSession = snapshot with { SessionName = "Race 2", Lap = 1 };
    True((orchestrator.BuildVoiceQuery("context-new-session", newSession, "en").ConversationContext ?? []).Count == 0,
        "A new session must clear PTT context");
}

static async Task<int> RunLiveActionFollowUp()
{
    var settings = JsonSerializer.Deserialize<EngineerSettings>(await File.ReadAllTextAsync(".local-data/settings.json"))!;
    settings.ApiKey = Environment.GetEnvironmentVariable("RACE_ENGINEER_POE_API_KEY") ??
        (await File.ReadAllTextAsync("apikey.txt")).Trim();
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    var provider = new OpenAiCompatibleProvider(http, settings);
    var outputs = new List<object>();
    foreach (var language in new[] { "zh-HK", "en" })
    foreach (var rear in new[] { false, true })
    {
        var snapshot = Snapshot(6, 37, 96.4) with
        {
            Timestamp = DateTimeOffset.UtcNow, PlayerClassId = 10, PlayerClassName = "GT3",
            LapDistance = .5,
            Opponents = [new(1, 2, 2, 6, .52, 2.4, 96.05, false, "GT3", 10),
                new(2, 4, 4, 6, .48, -2.0, 96.1, false, "GT3", 10)]
        };
        var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), provider, () => snapshot);
        var exchanges = new List<ModelExchangeTrace>();
        orchestrator.ModelExchangeLogged += exchanges.Add;
        await orchestrator.AskAsync(rear ? "Report the car behind" : "Report the car ahead", snapshot, false, language);
        var question = language == "en" ? "What can I do?" : "我能做什麼？";
        var reply = await orchestrator.AskAsync(question, snapshot, true, language);
        Console.WriteLine($"{language} {(rear ? "behind" : "ahead")} | {reply.Answer} | {reply.ModelFailure ?? "provider answer accepted"}");
        outputs.Add(new { language, rear, question, reply.Answer, reply.ModelFailure, exchanges });
        True(!reply.Answer.Contains("I am your", StringComparison.OrdinalIgnoreCase), "Identity reply escaped");
    }
    await File.WriteAllTextAsync(".local-data/action-followup-live.json", JsonSerializer.Serialize(outputs));
    return 0;
}

static async Task TestDriverFeedbackDialogue()
{
    var now = DateTimeOffset.UtcNow;
    var snapshot = Snapshot(6, 37, 96.4) with { Timestamp = now, SessionId = 111 };
    var dialogue = new DriverFeedbackDialogue();
    var first = dialogue.Resolve("后轮很挣扎", snapshot, now, "zh-CN", null)!;
    Equal("driver_report", first.Result.Fields["source"]!.ToString()!);
    Equal("rear", first.Result.Fields["area"]!.ToString()!);
    True(first.Result.Fields["cause"] is null, "Driver feedback became a diagnosis");
    Equal("acknowledge", first.Result.Fields["response_purpose"]!.ToString()!);
    Equal("收到。", first.Fallback);
    var repeat = dialogue.Resolve("后轮很挣扎", snapshot, now.AddSeconds(1), "zh-CN", null)!;
    True(!repeat.Fallback.Contains('？'), "Repeated complaint asked the same question again");
    var exit = dialogue.Resolve("出弯", snapshot, now.AddSeconds(2), "zh-CN", null)!;
    Equal("exit", exit.Result.Fields["phase"]!.ToString()!);
    Equal("rear", exit.Result.Fields["area"]!.ToString()!);
    Equal("收到。", exit.Fallback);
    var betterQuestion = dialogue.Resolve("现在好一点了吗", snapshot, now.AddSeconds(3), "zh-CN", null)!;
    Equal("not_confirmed", betterQuestion.Result.Fields["change"]!.ToString()!);
    True(!betterQuestion.Fallback.Contains('？'), "Improvement answer asked a follow-up");
    var better = dialogue.Resolve("好一点了", snapshot, now.AddSeconds(4), "zh-CN", null)!;
    Equal("better", better.Result.Fields["change"]!.ToString()!);
    Equal("收到。", better.Fallback);
    True(dialogue.Resolve("目前油量多少", snapshot, now.AddSeconds(5), "zh-CN", null) is null, "Feedback swallowed fuel question");
    True(dialogue.Resolve("出弯", snapshot, now.AddSeconds(6), "zh-CN", null) is null, "Old feedback survived a topic change");
    foreach (var phrase in new[] { "The rear feels loose", "My rear tyres are struggling", "车尾一直滑", "前轮抓地不好", "The car is understeering" })
    {
        dialogue.Reset();
        True(dialogue.Resolve(phrase, snapshot, now, "en", null) is not null, $"Feedback missed: {phrase}");
    }
    foreach (var phrase in new[] { "前车后轮打滑", "The car ahead is sliding", "What is my brake bias?", "准备换雨胎", "要不要换雨胎", "Can you prepare wet tyres?" })
        True(dialogue.Resolve(phrase, snapshot, now, "en", null) is null, $"Unrelated request captured: {phrase}");
    dialogue.Reset();
    dialogue.Resolve("The rear feels loose", snapshot, now, "en", null);
    True(dialogue.Resolve("exit", snapshot, now.AddSeconds(46), "en", null) is null, "Expired symptom was reused");
    foreach (var tyre in new[] { "换雨胎", "Change to wet tyres", "Set dry tyres for the next stop" })
    {
        dialogue.Resolve("The rear feels loose", snapshot, now, "en", null);
        True(dialogue.Resolve(tyre, snapshot, now.AddSeconds(1), "en", null) is null, "Manual-settings boundary swallowed tyre preparation");
    }
    dialogue.Resolve("后轮打滑", snapshot, now, "zh-CN", null);
    True(dialogue.Resolve("出弯", snapshot with { Lap = 9 }, now.AddSeconds(1), "zh-CN", null) is null, "Feedback survived too many laps");
    dialogue.Reset();
    for (var i = 0; i < 50; i++) dialogue.Resolve(i % 2 == 0 ? "后轮打滑" : "前轮推头", snapshot, now.AddSeconds(i), "zh-CN", null);
    Equal(20, dialogue.Reports.Count);
    var memory = new RaceIntelligenceStore();
    memory.Observe(snapshot);
    memory.DriverFeedback.Resolve("后轮打滑", snapshot, now, "zh-CN", null);
    memory.Observe(snapshot with { SessionId = 222, Timestamp = now.AddSeconds(1) });
    Equal(0, memory.DriverFeedback.Reports.Count);
    var valid = new FakeProvider("Copy, the rear feels loose. Is it on entry or exit?");
    var strategy = new StrategyEngine();
    var flow = new RaceEngineerOrchestrator(strategy, new(), valid, () => snapshot, () => now);
    var reply = await flow.AskAsync("The rear feels loose", snapshot, true, "en");
    Equal(EngineerIntent.DriverFeedback, reply.Decision.Intent);
    Equal(0, valid.FormatCallCount);
    Equal(0, valid.PlanCallCount);
    Equal("Copy that.", reply.Answer);
    True(!reply.UsedCloudModel, "A short acknowledgement waited for a provider");
    foreach (var unsafeAnswer in new[] { "Your rear tyres are overheating. Is it on entry or exit?", "The rear is worn. Pit now!", "The rear is 50 degrees. Is it entry or exit?", "The rear feels loose. Adjust brake bias.", "The front feels loose. Is it entry or exit?" })
    {
        var unsafeFlow = new RaceEngineerOrchestrator(new(), new(), new FakeProvider(unsafeAnswer), () => snapshot, () => now);
        var rejected = await unsafeFlow.AskAsync("The rear feels loose", snapshot, true, "en");
        True(!rejected.UsedCloudModel && rejected.Answer == "Copy that." && rejected.ModelFailure is null, "Feedback used unsolicited provider wording: " + unsafeAnswer);
    }
    foreach (var (lang, initial, adjust) in new[] {
        ("zh-CN", "brake bias目前是多少？", "帮我往后调一点"),
        ("en", "What is my brake bias?", "Can you adjust it for me?"),
        ("zh-CN", "尾翼设置是多少？", "帮我调低一点"),
        ("en", "What is my rear wing setting?", "Lower it for me") })
    {
        var unused = new FakeProvider("must not run");
        var settingSnapshot = snapshot with { VehicleSettings = new() { BrakeBiasPercent = 54.2, BrakeBiasSource = "live", RearWingValue = 7.5, RearWingUnit = "degrees", RearWingSource = "setup" } };
        var settingFlow = new RaceEngineerOrchestrator(new(), new(), unused, () => settingSnapshot, () => now);
        await settingFlow.AskAsync(initial, settingSnapshot, false, lang);
        var refused = await settingFlow.AskAsync(adjust, settingSnapshot, true, lang);
        Equal("unsupported_vehicle_control", refused.ToolResult.ToolName);
        Equal(0, unused.PlanCallCount + unused.FormatCallCount);
        True(refused.Answer.Contains(lang == "en" ? "manually" : "手动"), "Control request did not explain manual adjustment");
    }
    var offline = new RaceEngineerOrchestrator(new(), new(), new LocalTemplateAiProvider(new()), () => snapshot, () => now);
    var noTelemetry = snapshot with { IsConnected = false, DataAge = TimeSpan.FromSeconds(20) };
    var subjective = await offline.AskAsync("后轮很挣扎", noTelemetry, false, "zh-CN");
    Equal("driver_feedback", subjective.ToolResult.ToolName);
    Equal("收到。", subjective.Answer);
}

static async Task TestDriverActionFollowUp()
{
    var router = new LocalIntentRouter();
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        SessionName = "Race 1", SessionType = "Race", TrackName = "Spa"
    };
    var identity = new IntentDecision(EngineerIntent.EngineerIdentity, null, .95, "local-semantic");
    foreach (var question in new[] { "我能做什么", "我可以做什麼？", "那我现在该怎么做？", "What can I do?", "What should we do now?" })
    {
        True(!router.ShouldConsultSemantic(question, router.Detect(question)),
            "A contextual driver-action question reached standalone semantic classification");
        Equal(EngineerIntent.Unknown, router.ResolveSemantic(question, router.Detect(question), identity).Intent);
        var provider = new FakeProvider("unused", new AiQueryPlan(EngineerIntent.EngineerIdentity, null, [],
            "I am your AI race engineer.", .95, "Fake", SelectedTools: ["identity"]));
        var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), router, provider, () => snapshot);
        await orchestrator.AskAsync("Report the car ahead", snapshot, false, "en");
        var reply = await orchestrator.AskAsync(question, snapshot, true, "en", resolvedDecision: identity);
        Equal(EngineerIntent.RelativePaceAhead, reply.Decision.Intent);
        Equal("RelativePaceAhead", provider.LastPlanRequest?.LocalIntentHint ?? "");
        True(provider.LastPlanRequest?.AvailableTools.Keys.ToHashSet().SetEquals(
            ["relative_pace_ahead", "corners_ahead", "pace_race"]) == true,
            "Action follow-up must expose fresh pace and corner evidence for the same subject");
        True(!reply.Answer.Contains("I am your", StringComparison.OrdinalIgnoreCase),
            "A model identity answer escaped the contextual tool boundary");
        True(reply.Answer.Contains("can't recommend", StringComparison.Ordinal),
            "A rejected answer must explain the advice limitation, not repeat relative-pace facts");
    }
    foreach (var language in new[] { "en", "zh-HK" })
    foreach (var rear in new[] { false, true })
    foreach (var factOnly in new[] { false, true })
    {
        var intent = rear ? EngineerIntent.RelativePaceBehind : EngineerIntent.RelativePaceAhead;
        var key = rear ? "relative_pace_behind" : "relative_pace_ahead";
        var response = factOnly
            ? language == "en" ? "The car ahead is faster per lap." : "前車每圈比較快。"
            : language == "en" ? "I can't recommend a specific adjustment yet; reliable corner comparisons are missing."
                : "還無法建議具體調整，缺少可靠的彎道比較資料。";
        var provider = new FakeProvider("unused", new AiQueryPlan(intent, null, [], response, .8, "Fake", SelectedTools: [key]));
        var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), router, provider, () => snapshot);
        await orchestrator.AskAsync(rear ? "Report the car behind" : "Report the car ahead", snapshot, false, language);
        var reply = await orchestrator.AskAsync(language == "en" ? "What can I do?" : "我能做什麼？", snapshot, true, language);
        Equal(intent, reply.Decision.Intent);
        Equal(1, provider.PlanCallCount);
        Equal(0, provider.FormatCallCount);
        if (factOnly)
        {
            True(reply.Answer != response, "Numerically valid but fact-only reply must not escape");
            True(reply.ModelFailure?.Contains("driver action request", StringComparison.Ordinal) == true,
                "Purpose rejection must be visible in diagnostics");
        }
        else Equal(response, reply.Answer);
    }
    var noContextProvider = new FakeProvider("unused");
    var noContext = new RaceEngineerOrchestrator(SeedEngine(), router, noContextProvider);
    var clarification = await noContext.AskAsync("我能做什么？", snapshot, true, "zh-HK", resolvedDecision: identity);
    Equal("context_required", clarification.ToolResult.ToolName);
    Equal(0, noContextProvider.PlanCallCount);
    True(clarification.Answer.Contains("你想了解", StringComparison.Ordinal), "Missing context was not clarified in the app language");
    Equal(EngineerIntent.EngineerIdentity, router.Detect("你能做什么？").Intent);
    Equal(EngineerIntent.EngineerIdentity, router.Detect("What can you do?").Intent);
}

static async Task TestModelExchangeLogging()
{
    var strategy = SeedEngine();
    var router = new LocalIntentRouter();
    var provider = new FakeProvider("Hold current pace.", new(
        EngineerIntent.ClassFieldQuery, null, [new(5, ["driver_name", "last_lap"])],
        "The class leader has the quickest recorded last lap.", .9, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(strategy, router, provider);
    var traces = new List<ModelExchangeTrace>();
    orchestrator.ModelExchangeLogged += traces.Add;
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackName = "Spa",
        RawSessionInfo = "must-never-appear-in-model-log"
    };

    snapshot = snapshot with
    {
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Opponents = [new(5, 1, 1, 6, .4, 4.2, 95.5, false, "GT3", 10)]
    };
    await orchestrator.AskAsync("What did the leader run?", snapshot, true, "en");
    var pttTrace = traces.Single(trace => trace.InteractionMode == "ptt_question" && trace.Stage == "query_and_answer");
    Equal("success", pttTrace.Outcome);
    True(pttTrace.RequestJson.Contains("What did the leader run?", StringComparison.Ordinal) &&
         !pttTrace.RequestJson.Contains("must-never-appear-in-model-log", StringComparison.Ordinal),
        "PTT log must contain the safe AI DTO without raw SessionInfo");
    True(pttTrace.ResponseText?.Contains("UsedCars", StringComparison.Ordinal) == true &&
         !pttTrace.ResponseText.Contains("QueryKind", StringComparison.Ordinal),
        "PTT log must use the compact schema 1.2 response");

    traces.Clear();
    var reportSnapshot = snapshot with
    {
        LapsRemaining = 30,
        Opponents = [new(9, 7, 5, 6, .4, -1.2, 95.5, false, "GT3")]
    };
    var loggedItem = new SituationReportItem("rear_pressure", "traffic", 90, .9, 1,
        "Car behind is 1.2 seconds back and 0.90 seconds faster per lap.",
        new Dictionary<string, object?>
        {
            ["gap_seconds"] = 1.2,
            ["relative_pace_seconds_per_lap"] = -0.9,
            ["relative_pace_reliable"] = true,
            ["opponent_relation"] = "behind_and_closing"
        });
    var report = new SituationReport(loggedItem.Message, "mid_race", [loggedItem], [loggedItem], []);
    await orchestrator.PhraseSituationReportAsync(report, reportSnapshot, true, "en");
    True(traces.Any(trace => trace.InteractionMode == "button_report" &&
                            trace.RequestJson.Contains("button_report", StringComparison.Ordinal)),
        "Button Report model exchange must be visible in the request log");

    traces.Clear();
    var stable = report with { SelectedItems = [], Answer = "Situation stable. Continue the current plan." };
    await orchestrator.PhraseSituationReportAsync(stable, reportSnapshot, true, "en");
    True(traces.Count == 0, "A local stable report must not create a fake outbound-model log entry");
}

static Task TestOpponent()
{
    var e = new StrategyEngine();
    var s = Snapshot(3, 45, 96.2) with { Opponents = [new(2, 3, 2, 3, .4, 4.2, 95.9, false, "GT3"), new(3, 5, 4, 3, .3, -2.8, 96.6, false, "GT3")] };
    var r = e.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), s);
    Equal(2, Convert.ToInt32(r.Fields["car_index"]));

    var pit = s with
    {
        OnPitRoad = true,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        OverallPosition = 5,
        ClassPosition = 3,
        Opponents =
        [
            new(7, 4, 1, 3, .5, null, 94.8, false, "LMP2", 20, "7", "Prototype"),
            new(12, 3, 2, 3, .5, null, 95.9, false, "GT3", 10, "12", "GT Driver"),
            new(14, 6, 4, 3, .5, null, 96.4, false, "GT3", 10, "14", "GT Behind")
        ]
    };
    var pitAhead = e.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), pit);
    Equal(12, Convert.ToInt32(pitAhead.Fields["car_index"]));
    Equal("class_position", pitAhead.Fields["selection_basis"]?.ToString() ?? "");
    True(pitAhead.Fields["gap_seconds"] is null, "Pit fallback must not invent a live gap");
    True(pitAhead.Fields["relative_pace_seconds_per_lap"] is null, "Pit fallback must not compare a pit lap with an opponent lap");
    True(LocalTemplateAiProvider.Format(pitAhead, "en").Contains("Class P2's last lap", StringComparison.Ordinal),
        "Pit fallback did not provide the selected car's valid last lap");

    var unknownClassPit = pit with
    {
        PlayerClassId = null,
        PlayerClassName = "Unknown",
        OverallPosition = 5
    };
    var overallAhead = e.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), unknownClassPit);
    Equal(7, Convert.ToInt32(overallAhead.Fields["car_index"]));
    Equal("overall_position", overallAhead.Fields["selection_basis"]?.ToString() ?? "");
    True(overallAhead.Fields["same_class"] is false,
        "An overall-position fallback with unknown class must not claim a same-class match");

    var contradictorySigns = s with
    {
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Opponents =
        [
            s.Opponents[0] with { CarIndex = 21, CarNumber = "21", GapSeconds = 1.0, RelativeProgress = -.01, ClassId = 10 },
            s.Opponents[0] with { CarIndex = 4, CarNumber = "04", GapSeconds = 2.0, RelativeProgress = .02, ClassId = 10 }
        ]
    };
    var physicallyAhead = e.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), contradictorySigns);
    Equal(4, Convert.ToInt32(physicallyAhead.Fields["car_index"]));
    Equal("04", physicallyAhead.Fields["car_number"]?.ToString() ?? "");
    return Task.CompletedTask;
}

static Task TestOpponentGaps()
{
    var officialRaceGap = OpponentGapCalculator.Calculate(
        12, .40, 190, 12, .41, 196, 480, playerRaceTimeBehindLeader: 125.0,
        opponentRaceTimeBehindLeader: 123.0);
    True(Math.Abs((officialRaceGap.GapSeconds ?? 0) - 2.0) < .001,
        "The official F2 interval must override the inaccurate six-second track-time estimate");
    Equal("race_time_behind_leader", officialRaceGap.GapSource);

    var acrossLine = OpponentGapCalculator.Calculate(10, .98, 95, 11, .02, 2, 100);
    True(acrossLine.GapSeconds is > 0 and < 10, $"Across-line gap should be ahead, got {acrossLine.GapSeconds}");
    Equal(1, acrossLine.LapDifference);
    var lappedBehind = OpponentGapCalculator.Calculate(10, .50, 50, 9, .50, 50, 100);
    True(lappedBehind.GapSeconds is < -99 and > -101, $"Lapped gap incorrect: {lappedBehind.GapSeconds}");
    var contradictory = OpponentGapCalculator.Calculate(10, .79, 40, 10, .78, 44, null);
    True(contradictory.GapSeconds is null,
        "A gap whose sign contradicts LapDistPct progress must be treated as unavailable");
    var implausibleWrapped = OpponentGapCalculator.Calculate(10, .79, 40, 10, .78, 44, 480);
    True(implausibleWrapped.GapSeconds is null,
        "A same-lap sign correction must not turn a small contradiction into a near-full-lap gap");
    return Task.CompletedTask;
}

static Task TestMulticlassOpponent()
{
    var e = new StrategyEngine();
    var s = Snapshot(3, 45, 96.2) with
    {
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Opponents =
        [
            new(2, 2, 1, 3, .4, 1.0, 95.5, false, "LMP2", 20),
            new(3, 3, 2, 3, .45, 3.0, 95.9, false, "GT3", 10)
        ]
    };
    var r = e.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), s);
    Equal(3, Convert.ToInt32(r.Fields["car_index"]));
    True(r.Fields["same_class"] is true, "Selected opponent must be same class");
    return Task.CompletedTask;
}

static Task TestSessionInfo()
{
    const string yaml = """
WeekendInfo:
  TrackName: spa
  TrackDisplayName: Circuit de Spa-Francorchamps
  TrackConfigName: Grand Prix Pits
  TrackLength: 7.004 km
  SessionID: 123
  SubSessionID: 456
SplitTimeInfo:
  Sectors:
  - SectorNum: 0
    SectorStartPct: 0.000000
  - SectorNum: 1
    SectorStartPct: 0.333333
  - SectorNum: 2
    SectorStartPct: 0.666667
SessionInfo:
  Sessions:
  - SessionNum: 0
    SessionName: RACE
    SessionType: Race
    SessionLaps: 100
    SessionTime: 8640.0000 sec
    ResultsPositions:
    - Position: 1
      CarIdx: 4
DriverInfo:
  DriverCarIdx: 7
  DriverUserID: 10001
  DriverTires:
  - TireIndex: 0
    TireCompoundType: Dry
  - TireIndex: 1
    TireCompoundType: Wet
  Drivers:
  - CarIdx: 7
    UserName: Test Driver
    UserID: 10001
    TeamID: 741
    TeamName: Test Team
    CarNumber: "047"
    CarClassID: 10
    CarClassShortName: GT3
    CarScreenNameShort: Porsche 911 GT3 R
  - CarIdx: 9
    UserName: Other Driver
    CarClassID: 20
    CarClassShortName: LMP2
""";
    var parsed = SessionInfoParser.Parse(yaml);
    Equal("Circuit de Spa-Francorchamps", parsed.TrackDisplayName);
    Equal(7, parsed.PlayerCarIndex ?? -1);
    Equal("GT3", parsed.Driver(7)?.ClassName ?? "");
    Equal("047", parsed.Driver(7)?.CarNumber ?? "");
    Equal("Porsche 911 GT3 R", parsed.Driver(7)?.CarName ?? "");
    Equal(10001, parsed.Driver(7)?.UserId ?? -1);
    Equal(741, parsed.Driver(7)?.TeamId ?? -1);
    Equal(10001, parsed.ActiveDriverUserId ?? -1);
    Equal("Race", parsed.Session(0)?.SessionType ?? "");
    Equal(100, parsed.Session(0)?.SessionLaps ?? -1);
    Equal("Dry", parsed.TireCompound(0)?.CompoundType ?? "");
    Equal("Wet", parsed.TireCompound(1)?.CompoundType ?? "");
    Equal(3, parsed.SectorStartPercentages.Count);
    True(Math.Abs((parsed.TrackLengthMeters ?? 0) - 7004) < .01, "Track length was not parsed in meters");
    True(Math.Abs(parsed.SectorStartPercentages[2] - .666667) < .000001, "Final sector boundary was not parsed");
    return Task.CompletedTask;
}

static async Task TestVehicleSettings()
{
    const string yaml = "CarSetup:\n  Chassis:\n    InCarDials:\n      BrakePressureBias: 53.5%\n    Rear:\n      RearWingAngle: 7.5 deg\n  TiresAero:\n    AeroBalanceCalc:\n      RearWingAngle: 99 deg\n";
    var setup = SessionInfoParser.Parse(yaml).VehicleSettings;
    Equal(53.5d, setup.BrakeBiasPercent!.Value);
    Equal(7.5d, setup.RearWingValue!.Value);
    Equal("degrees", setup.RearWingUnit!);
    var slots = SessionInfoParser.Parse(yaml.Replace("RearWingAngle: 7.5 deg", "WingSetting: 8")).VehicleSettings;
    Equal(8d, slots.RearWingValue!.Value);
    Equal("setting", slots.RearWingUnit!);
    True(SessionInfoParser.Parse("CarSetup:\n  TiresAero:\n    AeroBalanceCalc:\n      RearWingAngle: 99 deg\n").VehicleSettings.RearWingValue is null,
        "Calculator-only wing value was accepted as installed setup");
    True(SessionInfoParser.Parse(yaml.Replace("53.5%", "bad")).VehicleSettings.BrakeBiasPercent is null,
        "Malformed brake bias became a value");
    var live = VehicleSettingsReader.WithLiveValues(setup, 54.2, null);
    Equal(54.2d, live.BrakeBiasPercent!.Value);
    Equal(7.5d, live.RearWingValue!.Value);
    var liveWing = VehicleSettingsReader.WithLiveValues(setup, 54.2, 9);
    Equal("setting", liveWing.RearWingUnit!);
    True(VehicleSettingsReader.WithLiveValues(setup, double.NaN, double.PositiveInfinity).BrakeBiasPercent is null,
        "Invalid live value exposed a stale setup fallback");
    var snapshot = Snapshot(6, 37, 96.2) with { VehicleSettings = live };
    var router = new LocalIntentRouter();
    var strategy = new StrategyEngine();
    var orchestrator = new RaceEngineerOrchestrator(strategy, router, new LocalTemplateAiProvider(router));
    foreach (var phrase in new[] { "现在刹车比是多少？", "目前煞車偏比是多少？", "What is our brake bias?", "brake balance 多少？" })
    {
        Equal(EngineerIntent.BrakeBias, router.Detect(phrase).Intent);
        var reply = await orchestrator.AskAsync(phrase, snapshot, false, "zh-HK");
        True(reply.Answer.Contains("54.2%") || reply.Answer.Contains("54.2%".Replace('%', '％')),
            "Brake bias missing from PTT answer");
        Console.WriteLine($"SETTINGS DEMO | {phrase} | {reply.Answer}");
    }
    foreach (var phrase in new[] { "尾翼角度是多少？", "What is the rear wing setting?" })
    {
        Equal(EngineerIntent.RearWing, router.Detect(phrase).Intent);
        var reply = await orchestrator.AskAsync(phrase, snapshot, false, "zh-HK");
        True(reply.Answer.Contains("7.5 度"), "Setup wing angle missing from PTT answer");
        Console.WriteLine($"SETTINGS DEMO | {phrase} | {reply.Answer}");
    }
    foreach (var intent in new[] { EngineerIntent.BrakeBias, EngineerIntent.RearWing })
    {
        var result = strategy.Execute(new(intent, null, 1, "test"), snapshot);
        True(new AiNumberValidator().Validate(LocalTemplateAiProvider.Format(result, "en"),
            AiRequestFactory.CreateAllowedNumbers(result)).IsValid, "Settings template rejected by numeric validation");
        foreach (var invalid in new[] { snapshot with { IsConnected = false }, snapshot with { DataAge = TimeSpan.FromSeconds(1) },
            snapshot with { VehicleSettings = new() } })
        {
            var unavailable = strategy.Execute(new(intent, null, 1, "test"), invalid);
            Equal(0, AiRequestFactory.CreateAllowedNumbers(unavailable).Count);
            True(LocalTemplateAiProvider.Format(unavailable, "en").Contains("unavailable"), "Missing setting was invented");
        }
    }
    var slotResult = VehicleSettingsReader.Analyze(snapshot with { VehicleSettings = slots }, EngineerIntent.RearWing);
    var both = await orchestrator.AskAsync("刹车比和尾翼角度是多少？", snapshot, false, "zh-HK");
    True(both.Answer.Contains("54.2%") && both.Answer.Contains("7.5 度"), "Combined offline query omitted a requested setting");
    Console.WriteLine($"SETTINGS DEMO | 刹车比和尾翼角度是多少？ | {both.Answer}");
    var biasResult = VehicleSettingsReader.Analyze(snapshot, EngineerIntent.BrakeBias);
    True(!VehicleSettingsReader.IsAnswerConsistent("Hold current pace.", biasResult), "Settings answer omitted the value");
    True(!VehicleSettingsReader.IsAnswerConsistent("Brake bias is 54.2 degrees.", biasResult), "Brake bias percent became degrees");
    True(!VehicleSettingsReader.IsAnswerConsistent("Setup rear wing angle is 8 degrees.", slotResult),
        "Wing slot was allowed to become degrees");
    True(LocalTemplateAiProvider.Format(slotResult, "en").Contains("angle is unavailable"), "Slot template implied an angle");
    var accepted = new FakeProvider("unused", new(EngineerIntent.BrakeBias, null, [], "Current brake bias is 54.2%.", .9, "Fake", SelectedTools: ["brake_bias"]));
    var modelOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, accepted, () => snapshot);
    var modelReply = await modelOrchestrator.AskAsync("What is our brake bias?", snapshot, true, "en");
    Equal("Current brake bias is 54.2%.", modelReply.Answer);
    True(accepted.LastPlanRequest!.AvailableTools.Count == 1 && accepted.LastPlanRequest.AvailableTools.ContainsKey("brake_bias"),
        "Brake bias tool not sent to AI");
    True(accepted.LastPlanRequest.AllowedIntents.Contains("BrakeBias"), "BrakeBias not allowed by schema");
    var compoundProvider = new FakeProvider("unused", new(EngineerIntent.BrakeBias, null, [],
        "Current brake bias is 54.2%. Setup rear wing angle is 7.5 degrees.", .9, "Fake", SelectedTools: ["brake_bias", "rear_wing"]));
    var compoundOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, compoundProvider, () => snapshot);
    var compound = await compoundOrchestrator.AskAsync("What are the brake bias and rear wing angle?", snapshot, true, "en");
    True(compound.ModelFailure is null && compound.Answer.Contains("7.5 degrees"), "Compound model query rejected valid settings");
    True(compoundProvider.LastPlanRequest!.RequiredTools.Contains("brake_bias") &&
        compoundProvider.LastPlanRequest.RequiredTools.Contains("rear_wing"), "Compound query did not require both tools");
    var incorrectWing = new FakeProvider("unused", new(EngineerIntent.RearWing, null, [], "Setup rear wing angle is 8 degrees.", .9, "Fake", SelectedTools: ["rear_wing"]));
    var slotSnapshot = snapshot with { VehicleSettings = slots };
    var wingOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, incorrectWing, () => slotSnapshot);
    var rejected = await wingOrchestrator.AskAsync("What is the rear wing angle?", slotSnapshot, true, "en");
    True(rejected.ModelFailure is not null && rejected.Answer.Contains("angle is unavailable"), "AI invented degrees for a wing slot");
    True(modelOrchestrator.BuildVoiceQuery("settings-demo", snapshot, "en").Tools.ContainsKey("brake_bias"),
        "Voice query catalogue omitted settings");
    if (!OperatingSystem.IsWindows()) return;
    var name = "Local\\RaceEngineerSettingsFixture" + Guid.NewGuid().ToString("N");
    using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(name, 16384);
    using var view = map.CreateViewAccessor();
    view.Write(0, 2); view.Write(4, 1); view.Write(12, 1);
    var yamlBytes = Encoding.UTF8.GetBytes(yaml + "\0");
    view.Write(16, yamlBytes.Length); view.Write(20, 4096); view.WriteArray(4096, yamlBytes, 0, yamlBytes.Length);
    view.Write(24, 2); view.Write(28, 112); view.Write(32, 1); view.Write(36, 128);
    view.Write(48, 10); view.Write(52, 8192);
    var names = new[] { "dcBrakeBias", "dcWingRear" };
    for (var i = 0; i < names.Length; i++)
    {
        var header = 112 + 144 * i;
        view.Write(header, 4); view.Write(header + 4, 20 + i * 4); view.Write(header + 8, 1);
        var bytes = Encoding.ASCII.GetBytes(names[i]); view.WriteArray(header + 16, bytes, 0, bytes.Length);
    }
    view.Write(8212, 54.25f); view.Write(8216, 9f);
    await using var source = new IracingSharedMemorySource(name);
    var first = (await source.ReadAsync())!;
    Equal(54.25d, first.VehicleSettings.BrakeBiasPercent!.Value);
    Equal(9d, first.VehicleSettings.RearWingValue!.Value);
    Equal("setting", first.VehicleSettings.RearWingUnit!);
    Equal(first.Timestamp, (await source.ReadAsync())!.Timestamp);
    view.Write(8212, 55.5f); view.Write(48, 11);
    Equal(55.5d, (await source.ReadAsync())!.VehicleSettings.BrakeBiasPercent!.Value);
    var empty = Encoding.UTF8.GetBytes("WeekendInfo:\n  TrackName: test\n\0");
    view.WriteArray(4096, empty, 0, empty.Length); view.Write(16, empty.Length);
    view.Write(12, 2); view.Write(24, 0); view.Write(48, 12);
    var changed = (await source.ReadAsync())!;
    True(changed.VehicleSettings.BrakeBiasPercent is null && changed.VehicleSettings.RearWingValue is null,
        "Old setup leaked into a new session with missing settings");
}

static Task TestPitBenchmark()
{
    var recorder = new PitBenchmarkRecorder();
    recorder.Observe(BenchmarkSnapshot(1, .65, 60));
    recorder.Observe(BenchmarkSnapshot(1, .68, 63));
    recorder.Observe(BenchmarkSnapshot(2, .32, 90));
    var baselineUpdate = recorder.Observe(BenchmarkSnapshot(2, .35, 93));
    Equal("baseline_ready", baselineUpdate?.Code ?? "");
    True(recorder.BestBaselineSeconds is > 29 and < 31, $"Unexpected benchmark baseline {recorder.BestBaselineSeconds}");

    var started = recorder.Start(BenchmarkSnapshot(2, .35, 93));
    True(started.Accepted, $"Benchmark should arm, got {started.Code}");
    recorder.Observe(BenchmarkSnapshot(2, .65, 150));
    recorder.Observe(BenchmarkSnapshot(2, .68, 153));
    recorder.Observe(BenchmarkSnapshot(2, .80, 165, true, 10));
    recorder.Observe(BenchmarkSnapshot(3, .10, 200, true, 50));
    recorder.Observe(BenchmarkSnapshot(3, .20, 210, false, 50));
    recorder.Observe(BenchmarkSnapshot(3, .32, 220, false, 49.9));
    var completed = recorder.Observe(BenchmarkSnapshot(3, .35, 223, false, 49.8));
    Equal("completed", completed?.Code ?? "");
    True(completed?.Record?.TimeLoss is > 39 and < 41, $"Unexpected pit loss {completed?.Record?.TimeLoss}");
    Equal(40, completed?.Record?.FuelLitres ?? -1);
    Equal("Spa [Grand Prix]", completed?.Record?.TrackName ?? "");

    var rejected = new PitBenchmarkRecorder().Start(BenchmarkSnapshot(1, .2, 20) with { SessionType = "Race", SessionName = "Race" });
    Equal("practice_only", rejected.Code);

    var records = new[]
    {
        completed!.Record!,
        completed.Record! with { FuelLitres = 70, TimeLoss = 51 },
        completed.Record! with { CarName = "Other GT3", FuelLitres = 40, TimeLoss = 45 }
    };
    var selected = PitBenchmarkSelector.FindBest(records, BenchmarkSnapshot(4, .5, 300), 65);
    Equal(70, selected?.FuelLitres ?? -1);

    var store = new MemoryPitBenchmarkStore();
    var manager = new PitBenchmarkManager(store);
    manager.Observe(BenchmarkSnapshot(1, .65, 60));
    manager.Observe(BenchmarkSnapshot(1, .68, 63));
    manager.Observe(BenchmarkSnapshot(2, .32, 90));
    manager.Observe(BenchmarkSnapshot(2, .35, 93));
    True(manager.Start(BenchmarkSnapshot(2, .35, 93)).Accepted, "Managed benchmark did not arm");
    manager.Observe(BenchmarkSnapshot(2, .65, 150));
    manager.Observe(BenchmarkSnapshot(2, .68, 153));
    manager.Observe(BenchmarkSnapshot(2, .80, 165, true, 10));
    manager.Observe(BenchmarkSnapshot(3, .10, 200, true, 50));
    manager.Observe(BenchmarkSnapshot(3, .20, 210, false, 50));
    manager.Observe(BenchmarkSnapshot(3, .32, 220, false, 49.9));
    manager.Observe(BenchmarkSnapshot(3, .35, 223, false, 49.8));
    Equal(1, store.Records.Count);
    True(manager.LastSaveSucceeded, "Managed benchmark was not persisted");
    return Task.CompletedTask;
}

static RaceSnapshot BenchmarkSnapshot(int lap, double lapDistance, double sessionTime, bool onPitRoad = false, double fuel = 20) => new()
{
    Timestamp = DateTimeOffset.UtcNow,
    DataAge = TimeSpan.Zero,
    IsConnected = true,
    IsSimulated = false,
    SessionName = "Open Practice",
    SessionType = "Practice",
    SessionPhase = "Racing",
    TrackName = "Spa",
    TrackConfigName = "Grand Prix",
    SubSessionId = 123,
    PlayerClassId = 10,
    PlayerClassName = "GT3",
    PlayerCarName = "Porsche 911 GT3 R",
    SectorStartPercentages = [0, .333333, .666667],
    SessionTimeSeconds = sessionTime,
    Lap = lap,
    LapDistance = lapDistance,
    FuelLiters = fuel,
    LastLapSeconds = 90,
    OnPitRoad = onPitRoad,
    Weather = new(null, null, null, TrackWetnessState.Dry, false, null)
};

static Task TestAiRequest()
{
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        SessionType = "Race", SessionPhase = "Racing", TrackName = "Spa", TrackConfigName = "Grand Prix",
        SessionTimeRemainingSeconds = 3600, LapsRemaining = 25, PlayerClassName = "GT3", DataAge = TimeSpan.FromMilliseconds(80)
    };
    var decision = new IntentDecision(EngineerIntent.PaceTarget, PaceMode.Race, 1, "test");
    var result = SeedEngine().Execute(decision, snapshot);
    var request = AiRequestFactory.Create("目標圈速？", decision, result, snapshot, "zh-HK");
    Equal(ContractVersions.ToolRequest, request.SchemaVersion);
    Equal("Racing", request.RaceContext.SessionPhase);
    True(request.AllowedNumbers.Any(x => x.Id == "target_lap_seconds"), "Target lap missing from allowed numbers");
    var targetLap = request.AllowedNumbers.Single(x => x.Id == "target_lap_seconds");
    True(targetLap.Display.Contains(':'), "Lap time display must use minutes");
    True(targetLap.AcceptedForms.Any(x => x.Contains(':')), "Formatted lap time is missing");
    True(targetLap.AcceptedForms.All(x => x.Contains(':') || x.Contains(" min ", StringComparison.Ordinal) || x.Contains(" 分 ", StringComparison.Ordinal)),
        "A total-seconds lap time leaked into the accepted forms");
    var fuelResult = SeedEngine().Execute(new(EngineerIntent.FuelStatus, null, 1, "test"),
        snapshot with { FuelLiters = 26.897731564375 });
    var fuelLiters = AiRequestFactory.CreateAllowedNumbers(fuelResult).Single(x => x.Id == "fuel_liters");
    Equal("26.9", fuelLiters.Display);
    True(fuelLiters.AcceptedForms.ToHashSet().SetEquals(["26.9", "二十六點九"]),
        "Raw high-precision fuel value leaked into the spoken accepted forms");
    True(request.AllowedNumbers.All(x => x.Id != "car_index"), "Internal car index must not be speakable");
    return Task.CompletedTask;
}

static Task TestVoiceQueryContract()
{
    var router = new LocalIntentRouter();
    var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), router, new LocalTemplateAiProvider(router));
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        SessionType = "Race", SessionPhase = "Racing", TrackName = "Spa", PlayerClassName = "GT3",
        RawSessionInfo = "must-not-leave-game-pc", DataAge = TimeSpan.FromMilliseconds(75)
    };
    var contract = orchestrator.BuildVoiceQuery("race-test-0001", snapshot, "en");
    Equal(ContractVersions.VoiceTelemetry, contract.SchemaVersion);
    Equal("en", contract.Language);
    True(contract.Tools.ContainsKey("fuel") && contract.Tools.ContainsKey("car_ahead") && contract.Tools.ContainsKey("weather") &&
         contract.Tools.ContainsKey("wind") && contract.Tools.ContainsKey("corners_ahead") && contract.Tools.ContainsKey("corners_behind") &&
         contract.Tools.ContainsKey("tyres") && contract.Tools.ContainsKey("tyre_pace") && contract.Tools.ContainsKey("tyre_switch") &&
         contract.Tools.ContainsKey("session_remaining") && contract.Tools.ContainsKey("stint_status"),
        "Precomputed tools missing");
    True(!contract.Tools.ContainsKey("should_defend"),
        "The retired defensive-decision tool must not be exposed to the Voice Server or model provider");
    var json = JsonSerializer.Serialize(contract, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    True(!json.Contains("must-not-leave-game-pc", StringComparison.Ordinal), "Raw SessionInfo leaked into Voice Server request");
    return Task.CompletedTask;
}

static Task TestVoiceServerEndpointPolicy()
{
    Equal("http://127.0.0.1:8765/v1/race-engineer/query",
        VoiceServerEndpointPolicy.CreateQueryEndpoint("http://127.0.0.1:8765", false).ToString());
    Equal("https://192.168.1.20:8765/v1/race-engineer/query",
        VoiceServerEndpointPolicy.CreateQueryEndpoint("https://192.168.1.20:8765", false).ToString());
    Equal("http://192.168.1.20:8765/v1/race-engineer/query",
        VoiceServerEndpointPolicy.CreateQueryEndpoint("http://192.168.1.20:8765", true).ToString());
    var rejected = false;
    try { VoiceServerEndpointPolicy.CreateQueryEndpoint("http://192.168.1.20:8765", false); }
    catch (InvalidOperationException) { rejected = true; }
    True(rejected, "Remote plaintext Voice Server was accepted without explicit development opt-in");
    return Task.CompletedTask;
}

static Task TestNumberValidation()
{
    var allowed = new[] { new AllowedNumber("gap_seconds", 2.8, "seconds", "2.8", ["2.8"]) };
    var validator = new AiNumberValidator();
    True(validator.Validate("前車距離 2.8 秒。", allowed).IsValid, "Allowed gap rejected");
    var invalid = validator.Validate("前車距離 2.8 秒，預計 7 圈追上。", allowed);
    True(!invalid.IsValid && invalid.RejectedNumbers.Contains("7"), "Invented number was accepted");
    True(!validator.Validate("預計七圈追上。", allowed).IsValid, "Written Chinese number was accepted");
    True(!validator.Validate("Catch in seven laps.", allowed).IsValid, "Written English number was accepted");
    var weatherAllowed = new[]
    {
        new AllowedNumber("air_temp_c", 24.1, "celsius", "24.1", ["24.1"]),
        new AllowedNumber("track_temp_c", 31.6, "celsius", "31.6", ["31.6"]),
        new AllowedNumber("wind_speed_ms", 2.1, "meters_per_second", "2.1", ["2.1"])
    };
    True(validator.Validate(
            "Air temperature is 24.1 degrees, track temperature is 31.6 degrees, and wind speed is 2.1 meters per second.",
            weatherAllowed).IsValid,
        "The rate unit 'per second' was mistaken for ordinal position 2");
    True(!validator.Validate("You are running second.", Array.Empty<AllowedNumber>()).IsValid,
        "A genuine ungrounded ordinal 'second' was accepted");
    True(validator.Validate("We lost 2.8 second in that sector.", allowed).IsValid,
        "The singular duration unit 'second' was mistaken for ordinal position 2");
    True(!validator.Validate("We lost 3.7 second in that sector.", allowed).IsValid,
        "Removing the singular duration unit masked an unsupported numeric value");
    var wholeSecond = AiRequestFactory.CreateAllowedNumbers(new ToolResult("test",
        new Dictionary<string, object?> { ["gap_seconds"] = 1d }, [], DateTimeOffset.UtcNow, 1, []));
    True(validator.Validate("Gap is 1 second.", wholeSecond).IsValid,
        "An exact whole-second value required an unnatural decimal suffix");
    var directional = new ToolResult(
        "get_car_ahead",
        new Dictionary<string, object?> { ["relative_pace_seconds_per_lap"] = -0.095, ["lap_difference"] = 0 },
        [], DateTimeOffset.UtcNow, 1, []);
    var directionalAllowed = AiRequestFactory.CreateAllowedNumbers(directional);
    True(validator.Validate("Car ahead is 0.095 seconds faster per lap.", directionalAllowed).IsValid,
        "Absolute directional pace value was rejected");
    True(!validator.Validate("Car ahead is 0.777 seconds faster per lap.", directionalAllowed).IsValid,
        "Allowed zero masked an invented decimal");
    var lapResult = new ToolResult(
        "query_class_cars",
        new Dictionary<string, object?> { ["car_1_class_position"] = 1, ["car_1_last_lap_seconds"] = 96.2 },
        [], DateTimeOffset.UtcNow, 1, []);
    var lapAllowed = AiRequestFactory.CreateAllowedNumbers(lapResult);
    True(validator.Validate("P1 did a 1:36.200 on the last lap.", lapAllowed).IsValid,
        "A grounded minute-format lap time was rejected");
    True(!validator.Validate("P1 did a 96.2 seconds on the last lap.", lapAllowed).IsValid,
        "A total-seconds lap time was accepted");
    var carNumberResult = new ToolResult(
        "query_class_cars",
        new Dictionary<string, object?> { ["car_1_car_number"] = "007" },
        [], DateTimeOffset.UtcNow, 1, []);
    True(validator.Validate("#007", AiRequestFactory.CreateAllowedNumbers(carNumberResult)).IsValid,
        "A selected car number was rejected as an unsupported number");
    True(validator.Validate("Car zero zero seven", AiRequestFactory.CreateAllowedNumbers(carNumberResult)).IsValid,
        "A safely grounded spoken leading-zero car number was rejected");
    var adjacentCarNumberResult = new ToolResult(
        "get_car_ahead",
        new Dictionary<string, object?> { ["car_number"] = "28" },
        [], DateTimeOffset.UtcNow, 1, []);
    True(validator.Validate("Car 28 is ahead.", AiRequestFactory.CreateAllowedNumbers(adjacentCarNumberResult)).IsValid,
        "An adjacent car number was rejected as an unsupported number");
    var spokenIdentifierResult = new ToolResult(
        "query_class_cars",
        new Dictionary<string, object?> { ["car_1_car_number"] = "12" },
        [], DateTimeOffset.UtcNow, 1, []);
    True(validator.Validate("Car twelve", AiRequestFactory.CreateAllowedNumbers(spokenIdentifierResult)).IsValid,
        "A safely grounded spoken car number was rejected");
    var compoundIdentifierResult = new ToolResult(
        "get_relative_pace_behind",
        new Dictionary<string, object?> { ["opponent_car_number"] = "24" },
        [], DateTimeOffset.UtcNow, 1, []);
    True(validator.Validate("Car twenty-four", AiRequestFactory.CreateAllowedNumbers(compoundIdentifierResult)).IsValid,
        "A hyphenated spoken car number was rejected");
    var decisionHorizonResult = new ToolResult(
        "decide_can_stay_out",
        new Dictionary<string, object?> { ["decision_horizon_laps"] = 1 },
        [], DateTimeOffset.UtcNow, 1, []);
    True(validator.Validate("Stay out one more lap", AiRequestFactory.CreateAllowedNumbers(decisionHorizonResult)).IsValid,
        "The grounded one-lap decision horizon was rejected");
    var remainingResult = new ToolResult(
        "get_session_remaining",
        new Dictionary<string, object?> { ["session_laps_remaining"] = 73 },
        [], DateTimeOffset.UtcNow, 1, []);
    var remainingAllowed = AiRequestFactory.CreateAllowedNumbers(remainingResult);
    True(validator.Validate("73 laps remain", remainingAllowed).IsValid,
        "Grounded remaining laps were rejected");
    True(!validator.Validate("seventy-three laps remain", remainingAllowed).IsValid,
        "Spelled-out remaining laps bypassed the Arabic-digit contract");
    return Task.CompletedTask;
}

static async Task TestDriverNameNumberValidation()
{
    var validator = new AiNumberValidator();
    var result = new ToolResult("get_car_behind", new Dictionary<string, object?>
    {
        ["car_index"] = 5, ["car_number"] = "5", ["driver_name"] = "Demo Driver 05",
        ["gap_seconds"] = 5.8, ["relative_pace_seconds_per_lap"] = .08
    }, [], DateTimeOffset.UtcNow, .9, []);
    var numbers = AiRequestFactory.CreateAllowedNumbers(result);
    var names = AiRequestFactory.CreateAllowedDriverNames(AiRequestFactory.ToAiToolResult(result));
    const string originalAnswer = "後車差距 5.8 秒，Demo Driver 05 每圈慢 0.080 秒。";
    True(validator.Validate(originalAnswer, numbers, names).IsValid,
        "The exact bilingual-test answer still rejected the selected driver's name");
    True(!validator.Validate(originalAnswer, numbers).IsValid,
        "Driver-name permission leaked into the default numeric allow-list");
    True(validator.Validate("後車Demo Driver 05每圈慢 0.080 秒。", numbers, names).IsValid,
        "Chinese text adjoining a trusted name prevented exact name recognition");
    foreach (var invalid in new[]
    {
        "Demo Driver 07 is 5.8 seconds behind.",
        "Driver 05 is 5.8 seconds behind.",
        "Demo Driver 050 is 5.8 seconds behind.",
        "Demo Driver 05 is 99.9 seconds behind.",
        "Demo Driver 05 is 5.8 seconds behind and needs 05 liters.",
        "Demo Driver 03 is 5.8 seconds behind."
    })
        True(!validator.Validate(invalid, numbers, names).IsValid,
            "An incorrect name or unsupported race number was accepted: " + invalid);
    True(!validator.Validate("05 seconds behind.", numbers, ["05"]).IsValid,
        "A numeric-only identity bypassed number validation");
    var relativeTool = new AiToolResult("get_relative_pace_behind", new Dictionary<string, object?>
    {
        ["opponent_driver_name"] = "Demo Driver 05", ["opponent_gain_seconds_per_lap"] = -.08,
        ["current_gap_seconds"] = 5.8
    }, .9, []);
    True(validator.Validate("Demo Driver 05 is 0.080 seconds slower per lap.",
        AiRequestFactory.CreateAllowedNumbers(new(relativeTool.ToolName, relativeTool.Fields, [], result.Timestamp, .9, [])),
        AiRequestFactory.CreateAllowedDriverNames(relativeTool)).IsValid,
        "The selected relative-pace tool's prefixed identity field was ignored");

    await using var source = new SimulatedTelemetrySource();
    var snapshot = (await source.ReadAsync())!;
    async Task<EngineerReply> Ask(string answer)
    {
        var provider = new FakeProvider("unused", new AiQueryPlan(EngineerIntent.CarBehind, null, [],
            answer, .9, "Fake", SelectedTools: ["car_behind"]));
        var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider,
            () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
        return await orchestrator.AskAsync("後車車手名字是什麼？", snapshot, true, "zh-HK");
    }
    const string namedGap = "後車 Demo Driver 05 落後 5.8 秒。";
    var accepted = await Ask(namedGap);
    Equal(namedGap, accepted.Answer);
    True(accepted.ModelFailure is null, "The selected name still triggered model fallback");
    var wrongIdentity = await Ask("後車 Demo Driver 03 落後 5.8 秒。");
    True(wrongIdentity.ModelFailure?.Contains("unsupported numbers") == true,
        "An unselected front-car name was accepted in the rear-car answer");
    var wrongGap = await Ask("後車 Demo Driver 05 落後 999.9 秒。");
    True(wrongGap.ModelFailure?.Contains("999.9") == true,
        "Recognizing a valid driver name disabled race-number validation");

    var sse = string.Join("\n\n",
        "data: " + JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = namedGap }, finish_reason = (string?)null } } }),
        "data: " + JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = " 正在使用乾胎。" }, finish_reason = (string?)null } } }),
        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}", "data: [DONE]") + "\n\n";
    using var streamingHttp = new HttpClient(new StreamingResponseHandler(sse));
    var streamingProvider = new OpenAiCompatibleProvider(streamingHttp,
        new EngineerSettings { Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test" });
    var streamingFlow = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), streamingProvider,
        () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
    var prefixes = new List<string>();
    var streamed = await streamingFlow.AskAsync("後車車手名字是什麼？", snapshot, true, "zh-HK",
        streamedSentenceReady: sentence => prefixes.Add(sentence.Text));
    True(prefixes.Any(text => text.Contains("Demo Driver 05")), "The streamed prefix still rejected a selected driver's name");
    True(streamed.ModelFailure is null && streamed.Answer.Contains("Demo Driver 05"),
        "Final validation disagreed with the streamed identity validation");
    prefixes.Clear();
    var generic = await streamingFlow.AskAsync("後車落後多少秒？", snapshot, true, "zh-HK",
        streamedSentenceReady: sentence => prefixes.Add(sentence.Text));
    Equal(0, prefixes.Count);
    True(generic.ModelFailure?.Contains("unsolicited adjacent-car") == true && !generic.Answer.Contains("Demo Driver"),
        "A generic rear-car question volunteered the driver's name");
    var localTool = AiRequestFactory.ToAiToolResult(result);
    True(!AdjacentCarNamingPolicy.Allows("What is the gap to the car behind?", "Car 5 is behind.", [localTool]),
        "A generic English question volunteered a car number");
    True(AdjacentCarNamingPolicy.Allows("Who is the driver behind?", "Demo Driver 05 is behind.", [localTool]),
        "An explicit identity question could not name its driver");
    True(AdjacentCarNamingPolicy.Allows("What is the car number behind?", "Car 5 is behind.", [localTool]),
        "An explicit car-number question could not identify the car");
    True(AdjacentCarNamingPolicy.Allows("後車比前車誰更快？", "後車每圈比前車快。", [localTool]),
        "A generic comparison was incorrectly required to name a driver");
}

static async Task TestInventedNumberFallback()
{
    var router = new LocalIntentRouter();
    var provider = new FakeProvider("must-not-be-used", new(
        EngineerIntent.CarAhead, null, [], "前車距離 999 秒。", .9, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, provider);
    var snapshot = Snapshot(3, 45, 96.2) with { Opponents = [new(2, 3, 2, 3, .4, 4.2, 95.9, false, "GT3")] };
    var reply = await orchestrator.AskAsync("前車距離？", snapshot, true, "zh-HK");
    True(!reply.Answer.Contains("999", StringComparison.Ordinal), "Invented number reached the driver");
    True(reply.UsedCloudModel, "Model-enabled PTT did not make its single model call");
    Equal(1, provider.PlanCallCount);
    Equal(0, provider.FormatCallCount);
}

static async Task TestSentSnapshotNumberValidation()
{
    var captured = Snapshot(6, 37.13785426579167, 96.4) with { Timestamp = DateTimeOffset.UtcNow };
    var latest = captured with { FuelLiters = 37.0, Timestamp = DateTimeOffset.UtcNow };
    var provider = new FakeProvider("unused", new(
        EngineerIntent.FuelStatus, null, [], "You have 37.1 liters remaining.", .8, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), provider, () => latest);
    var reply = await orchestrator.AskAsync("How about the fuel?", captured, true, "en");
    Equal("You have 37.1 liters remaining.", reply.Answer);
    True(reply.ModelFailure is null, "A number actually sent to the provider was rejected after live fuel drifted");
}

static async Task TestRetiredFuelSaveAdvice()
{
    var snapshot = Snapshot(6, 26.9, 96.4) with { Timestamp = DateTimeOffset.UtcNow };
    var provider = new FakeProvider("unused", new(
        EngineerIntent.FuelStatus, null, [], "Affirmative, start saving fuel now.", .8, "Fake", SelectedTools: ["fuel"]));
    var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), provider, () => snapshot);
    var reply = await orchestrator.AskAsync("Need to save fuel?", snapshot, true, "en");
    Equal(EngineerIntent.FuelStatus, reply.Decision.Intent);
    Equal("get_fuel_status", reply.ToolResult.ToolName);
    True(reply.Answer.StartsWith("Fuel is", StringComparison.OrdinalIgnoreCase),
        "A retired fuel-saving recommendation escaped the local fuel-status fallback");
    True(reply.ModelFailure?.Contains("contradicted", StringComparison.OrdinalIgnoreCase) == true,
        "The unsupported fuel-saving recommendation was not recorded as a contradiction");
}

static async Task TestEnglishRequest()
{
    var router = new LocalIntentRouter();
    var provider = new FakeProvider("must-not-be-used", new(
        EngineerIntent.PaceTarget, PaceMode.Race, [], "Hold current pace.", .9, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), router, provider);
    var reply = await orchestrator.AskAsync("target pace?", Snapshot(6, 37, 96.4), true, "en");
    True(reply.UsedCloudModel, "Model-enabled known PTT did not call the model");
    Equal("Hold current pace.", reply.Answer);
    Equal(1, provider.PlanCallCount);
    Equal(0, provider.FormatCallCount);
    True(provider.LastPlanRequest?.AvailableTools.Count == 1 &&
         provider.LastPlanRequest.AvailableTools.ContainsKey("pace_race"),
        "A locally resolved question should send only its relevant tool to Poe");
    True(provider.LastPlanRequest!.AllowedNumbers.TryGetValue("pace_race", out var paceNumbers) && paceNumbers.Count > 0,
        "A query-plan request must include the accepted numeric forms for its selected tool");
    Equal(0, provider.LastPlanRequest!.SameClassCars.Count);
    Equal(0, provider.LastPlanRequest.AllowedMetrics.Count);
}

static async Task TestCompoundMultiToolQuery()
{
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        Weather = new(20.4, 31.2, 0, TrackWetnessState.Dry, false, 2.1),
        CurrentTireCompoundType = "Dry"
    };
    const string acceptedAnswer = "Track temperature is 31.2 degrees and the dry tyres remain appropriate.";
    var plan = new AiQueryPlan(
        EngineerIntent.TyreRecommendation, null, [], acceptedAnswer, .88, "Fake",
        SelectedTools: ["weather", "tyres"]);
    var provider = new FakeProvider("unused", plan);
    var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider, () => snapshot);

    var reply = await orchestrator.AskAsync("What is the track weather and tyre situation?", snapshot, true, "en");

    Equal(acceptedAnswer, reply.Answer);
    Equal(1, provider.PlanCallCount);
    True(provider.LastPlanRequest?.LocalIntentHint is null,
        "A compound question was incorrectly locked to one local intent");
    True(provider.LastPlanRequest!.AvailableTools.Count > 1,
        "A compound question did not expose the locally precomputed tool catalogue");
    Equal(ContractVersions.QueryPlan, provider.LastPlanRequest.SchemaVersion);
    True(provider.LastPlanRequest.AllowedIntents.Contains("TyreRecommendation", StringComparer.Ordinal) &&
         provider.LastPlanRequest.AllowedIntents.Contains("Weather", StringComparer.Ordinal),
        "A compound request did not expose its exact allowed intent names");
    True(provider.LastPlanRequest.RequiredTools.SequenceEqual(["weather", "tyres"], StringComparer.OrdinalIgnoreCase),
        "A compound request did not expose both explicitly requested tool dimensions");

    var unsafePlan = plan with
    {
        Answer = "Track is dry and fuel is 37.0 liters.",
        SelectedTools = ["weather", "tyres"]
    };
    var unsafeProvider = new FakeProvider("unused", unsafePlan);
    var unsafeOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), unsafeProvider, () => snapshot);
    var rejected = await unsafeOrchestrator.AskAsync("What is the track weather and tyre situation?", snapshot, true, "en");
    True(!rejected.Answer.Contains("37.0", StringComparison.Ordinal),
        "A number from an unselected tool reached the driver");
    True(rejected.ModelFailure?.Contains("unsupported numbers", StringComparison.OrdinalIgnoreCase) == true,
        "The unselected-tool number rejection was not recorded");

    var missingPrimaryProvider = new FakeProvider("unused", plan with
    {
        Answer = "Track conditions are available.",
        SelectedTools = ["weather"]
    });
    var missingPrimaryOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        missingPrimaryProvider, () => snapshot);
    var missingPrimary = await missingPrimaryOrchestrator.AskAsync(
        "What is the track weather and tyre situation?", snapshot, true, "en");
    True(missingPrimary.ModelFailure?.Contains("required local tools: tyres", StringComparison.OrdinalIgnoreCase) == true,
        "A compound plan that omitted its primary intent tool was accepted");

    var mostlyDry = snapshot with
    {
        Weather = new(20.4, 31.2, .02, TrackWetnessState.MostlyDry, true, 2.1)
    };
    var reversedTyreProvider = new FakeProvider("unused", new AiQueryPlan(
        EngineerIntent.TyreRecommendation, null, [],
        "Box for wets now. Rain is falling.", .9, "Fake", SelectedTools: ["tyres"]));
    var reversedTyreOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        reversedTyreProvider, () => mostlyDry);
    var reversedTyre = await reversedTyreOrchestrator.AskAsync(
        "Should I continue on dry tyres?", mostlyDry, true, "en");
    True(!reversedTyre.Answer.Contains("Box for wets", StringComparison.OrdinalIgnoreCase),
        "A wet-tyre call contradicted the authoritative dry recommendation");
    True(reversedTyre.ModelFailure?.Contains("contradicted", StringComparison.OrdinalIgnoreCase) == true,
        "The reversed tyre recommendation was not recorded");

    var inventedToolProvider = new FakeProvider("unused", plan with
    {
        Answer = "This untrusted response must not be used.",
        SelectedTools = ["weather", "tyres", "rain_calculator"]
    });
    var inventedToolOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        inventedToolProvider, () => snapshot);
    var inventedTool = await inventedToolOrchestrator.AskAsync(
        "What is the track weather and tyre situation?", snapshot, true, "en");
    True(inventedTool.Answer != "This untrusted response must not be used.",
        "A response containing an invented tool key was accepted");
    True(inventedTool.ModelFailure?.Contains("unsupported local tools", StringComparison.OrdinalIgnoreCase) == true,
        "The invented provider tool key was not recorded");

    var wrongLanguageProvider = new FakeProvider("unused", plan with
    {
        Answer = "目前建議繼續使用乾胎。",
        SelectedTools = ["weather", "tyres"]
    });
    var wrongLanguageOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        wrongLanguageProvider, () => snapshot);
    var wrongLanguage = await wrongLanguageOrchestrator.AskAsync(
        "What is the track weather and tyre situation?", snapshot, true, "en");
    True(wrongLanguage.Answer != "目前建議繼續使用乾胎。",
        "Chinese model wording reached English TTS mode");
    True(wrongLanguage.ModelFailure?.Contains("expected English", StringComparison.OrdinalIgnoreCase) == true,
        "The model language mismatch was not recorded");

    var adjacentClassFieldProvider = new FakeProvider("unused", new AiQueryPlan(
        EngineerIntent.ClassFieldQuery, null, [new(2, ["class_position", "gap_to_player", "last_lap"])],
        "P3 is ahead.", .9, "Fake"));
    var adjacentClassFieldOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        adjacentClassFieldProvider, () => snapshot);
    var adjacentFallback = await adjacentClassFieldOrchestrator.AskAsync(
        "What is the car ahead gap and relative pace?", snapshot, true, "en");
    True(adjacentFallback.Decision.Intent != EngineerIntent.ClassFieldQuery,
        "A generic adjacent-car question incorrectly accepted ClassFieldQuery");
    True(adjacentFallback.ModelFailure?.Contains("generic adjacent-car", StringComparison.OrdinalIgnoreCase) == true,
        "The invalid adjacent-car ClassFieldQuery was not recorded");

    var relativePaceSnapshot = snapshot with
    {
        ClassPosition = 3,
        OverallPosition = 6,
        Opponents = [new(2, 5, 2, 6, .4, 3.1, 96.267, false, "GT3")]
    };
    var signedPaceProvider = new FakeProvider("unused", new AiQueryPlan(
        EngineerIntent.CarAhead, null, [],
        "Car ahead is 3.1 seconds away and relative pace is -0.133 seconds per lap.", .9, "Fake",
        SelectedTools: ["car_ahead"]));
    var signedPaceOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        signedPaceProvider, () => relativePaceSnapshot);
    var signedPace = await signedPaceOrchestrator.AskAsync(
        "What pace is the car ahead running?", relativePaceSnapshot, true, "en");
    True(!signedPace.Answer.Contains("-0.133", StringComparison.Ordinal),
        "A signed internal relative-pace value reached the driver");
    True(signedPace.Answer.Contains("0.13 seconds faster", StringComparison.OrdinalIgnoreCase),
        "Signed relative pace did not fall back to absolute-value directional wording");
    True(signedPace.ModelFailure?.Contains("contradicted", StringComparison.OrdinalIgnoreCase) == true,
        "The signed relative-pace rejection was not recorded");

    var simpleProvider = new FakeProvider("unused", new AiQueryPlan(
        EngineerIntent.FuelStatus, null, [], "Fuel status available.", .8, "Fake",
        SelectedTools: ["fuel"]));
    var simpleOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), simpleProvider, () => snapshot);
    await simpleOrchestrator.AskAsync("How much fuel is remaining?", snapshot, true, "en");
    True(simpleProvider.LastPlanRequest?.AvailableTools.Count == 1 &&
         simpleProvider.LastPlanRequest.AvailableTools.ContainsKey("fuel"),
        "A simple remaining-fuel question was incorrectly expanded into a compound plan");

    var wrongCatchIntentProvider = new FakeProvider("unused", new AiQueryPlan(
        EngineerIntent.CarAhead, null, [], "Car ahead data available.", .8, "Fake",
        SelectedTools: ["car_ahead"]));
    var wrongCatchIntentOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        wrongCatchIntentProvider, () => relativePaceSnapshot);
    var catchability = await wrongCatchIntentOrchestrator.AskAsync(
        "照這節奏前面那台能摸到嗎？", relativePaceSnapshot, true, "en");
    Equal(EngineerIntent.RelativePaceAhead, catchability.Decision.Intent);
    Equal("RelativePaceAhead", wrongCatchIntentProvider.LastPlanRequest?.LocalIntentHint ?? "");
    True(wrongCatchIntentProvider.LastPlanRequest?.AvailableTools.Count == 1 &&
         wrongCatchIntentProvider.LastPlanRequest.AvailableTools.ContainsKey("relative_pace_ahead"),
        "An explicit catchability question did not lock planning to the relative-pace-ahead tool");
}

static async Task TestRadioReplyLanguage()
{
    var snapshot = Snapshot(6, 37, 96.4);
    var tool = new ToolResult("get_car_ahead", new Dictionary<string, object?>
    {
        ["gap_seconds"] = 2.8, ["relative_pace_seconds_per_lap"] = -.3, ["tyre_compound_type"] = "Dry"
    }, [], snapshot.Timestamp, .9, []);
    foreach (var language in new[] { "en", "zh-HK", "zh-CN" })
    foreach (var path in new[] { "direct", "structured", "report" })
    {
        var chinese = language != "en";
        // Deliberately oppose the input and provider settings to the requested answer language.
        var question = chinese ? "Where is the car ahead?" : "前車在哪裡？";
        var answer = chinese ? "前車領先。" : "The car is ahead.";
        var content = path == "structured"
            ? JsonSerializer.Serialize(new { intent = "CarAhead", selectedTools = new[] { "car_ahead" },
                usedCars = Array.Empty<object>(), answer, confidence = .9 })
            : answer;
        var handler = new StaticResponseHandler(JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content }, finish_reason = "stop" } }
        }));
        using var http = new HttpClient(handler);
        var provider = new OpenAiCompatibleProvider(http, new EngineerSettings
        {
            Provider = "Test", Model = "test", BaseUrl = "http://localhost/v1", Language = chinese ? "en" : "zh-HK"
        });
        if (path == "report")
            await provider.FormatAnswerAsync(AiRequestFactory.Create(question,
                new IntentDecision(EngineerIntent.SituationReport, null, 1, "test"), tool, snapshot, language));
        else
            await provider.PlanQueryAsync(AiRequestFactory.CreateQueryPlan(question, snapshot, language,
                new Dictionary<string, AiToolResult> { ["car_ahead"] = AiRequestFactory.ToAiToolResult(tool) },
                localIntentHint: path == "direct" ? EngineerIntent.CarAhead : null));
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        var prompt = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        True(prompt.Contains(RadioReplyStyle.ForLanguage(language), StringComparison.Ordinal),
            $"{path} did not apply the shared {language} reply policy");
        True(prompt.Contains("not pit-lane access or an official service deadline", StringComparison.Ordinal) &&
             prompt.Contains(chinese ? "按剩余燃油估算" : "Based on fuel range", StringComparison.Ordinal),
            $"{path} omitted the {language} fuel-based pit timing policy");
        True(!prompt.Contains("short English radio answer", StringComparison.Ordinal),
            "A fixed-English instruction survived in the structured route");
        using var dto = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Equal(chinese ? "zh-CN" : "en", dto.RootElement.GetProperty("language").GetString()!);
        Equal(1, handler.RequestCount);
    }

    var pitTiming = tool with { ToolName = "get_pit_window", Fields = new Dictionary<string, object?>
        { ["latest_lap"] = 12, ["box_now"] = false } };
    True(LocalTemplateAiProvider.Format(pitTiming, "en").Contains("Based on fuel range") &&
         LocalTemplateAiProvider.Format(pitTiming, "zh-HK").Contains("按剩餘燃油估算"),
        "Bilingual offline pit timing omitted its fuel basis");
    var chineseAhead = LocalTemplateAiProvider.Format(tool, "zh-HK");
    True(chineseAhead.Contains("前車領先 2.8 秒") && chineseAhead.Contains("乾胎") && chineseAhead.Contains("比你快"),
        "Chinese front-car radio lost identity, gap direction or tyre localization");
    True(!chineseAhead.Contains("Dry") && !chineseAhead.Contains("Wet"), "Raw tyre labels leaked into Chinese radio");
    var unknownPace = tool with { Fields = new Dictionary<string, object?>
        { ["gap_seconds"] = 2.8, ["relative_pace_seconds_per_lap"] = null } };
    True(LocalTemplateAiProvider.Format(unknownPace, "zh-HK").Contains("不能判斷誰更快"),
        "Missing pace was not explained naturally");
    var provisional = tool with { ToolName = "get_pace_target", Confidence = 0,
        Fields = new Dictionary<string, object?> { ["target_lap_seconds"] = 96.4 } };
    True(LocalTemplateAiProvider.Format(provisional, "zh-HK").Contains("暫作目標參考"),
        "A provisional Chinese pace target lost its uncertainty");
    var classSnapshot = ClassFieldSnapshot() with
    {
        Opponents = ClassFieldSnapshot().Opponents.Select(car => car with { TireCompoundType = "Wet" }).ToArray()
    };
    var classResult = ClassFieldQueryService.Execute(new(EngineerIntent.ClassFieldQuery, null,
        [new(5, ["class_position", "tyre_compound"])], null, .9, "test"), classSnapshot);
    True(LocalTemplateAiProvider.Format(classResult, "zh-HK").Contains("雨胎"),
        "Chinese class-field reply did not localize wet tyres");
}

static async Task TestSingleCallClassFieldQuery()
{
    var router = new LocalIntentRouter();
    var plan = new AiQueryPlan(
        EngineerIntent.ClassFieldQuery, null,
        [new(5, ["driver_name", "last_lap"]), new(4, ["driver_name", "last_lap"])],
        "Steve Reis ran 2:02.908. Alex Saunders ran 1:59.256 and was 3.652 seconds faster.",
        .91, "Fake");
    var provider = new FakeProvider("must-not-be-used", plan);
    RaceSnapshot? latest = null;
    var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, provider, () => latest);
    var captured = ClassFieldSnapshot();
    latest = captured with { Timestamp = DateTimeOffset.UtcNow };

    var reply = await orchestrator.AskAsync("第一名和第十二名上一圈誰比較快？", captured, true, "en");
    Equal(1, provider.PlanCallCount);
    Equal(0, provider.FormatCallCount);
    True(reply.UsedCloudModel, "The query plan should report model use");
    Equal(plan.Answer!, reply.Answer);
    True(provider.LastPlanRequest?.SameClassCars.Count == 3, "Player and both same-class cars must be sent in the compact field");
    True(provider.LastPlanRequest!.SameClassCars.All(car => car.ClassName == "GT3"), "A different-class car leaked into the compact field");
    Equal(0, provider.LastPlanRequest.AvailableTools.Count);
    Equal(ContractVersions.QueryPlan, provider.LastPlanRequest.SchemaVersion);
    var requestJson = JsonSerializer.Serialize(provider.LastPlanRequest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    True(!requestJson.Contains("queryKind", StringComparison.OrdinalIgnoreCase) &&
         !requestJson.Contains("allowedQueryKinds", StringComparison.OrdinalIgnoreCase),
        "The removed query-kind contract leaked into schema 1.2");
}

static async Task TestRefuelAmountAuthority()
{
    var snapshot = Snapshot(6, 37, 96.4) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        LapsRemaining = 73,
        FuelPercent = 37.0 / 110.0
    };
    var provider = new FakeProvider("unused", new(
        EngineerIntent.RefuelAmount, null, [], "Box this lap. Add 110.0 liters.", .8, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), provider, () => snapshot);
    var reply = await orchestrator.AskAsync("How much fuel should we add at the next stop?", snapshot, true, "en");
    Equal(EngineerIntent.RefuelAmount, reply.Decision.Intent);
    Equal("get_refuel_amount", reply.ToolResult.ToolName);
    True(!reply.Answer.Contains("Box this lap", StringComparison.OrdinalIgnoreCase),
        "A refuel amount query incorrectly authorized an immediate pit call");
    True(reply.Answer.Contains("next stop", StringComparison.OrdinalIgnoreCase),
        "The invalid model answer did not fall back to the local refuel template");
    True(reply.ModelFailure?.Contains("contradicted", StringComparison.OrdinalIgnoreCase) == true,
        "The incorrect refuel recommendation was not recorded as a contradiction");

    var wrongIntentProvider = new FakeProvider("unused", new(
        EngineerIntent.FuelStatus, null, [], "Fuel status available.", .8, "Fake", SelectedTools: ["fuel"]));
    var guarded = new RaceEngineerOrchestrator(SeedEngine(), new LocalIntentRouter(), wrongIntentProvider, () => snapshot);
    var fuzzyReply = await guarded.AskAsync("What fuel number are we putting in when I box?", snapshot, true, "en");
    Equal(EngineerIntent.RefuelAmount, fuzzyReply.Decision.Intent);
    Equal("get_refuel_amount", fuzzyReply.ToolResult.ToolName);
    Equal("RefuelAmount", wrongIntentProvider.LastPlanRequest?.LocalIntentHint ?? "");
    True(wrongIntentProvider.LastPlanRequest?.RequiredTools.SequenceEqual(["refuel_amount"]) == true,
        "A single refuel-amount question was incorrectly expanded into a compound tool request");
}

static async Task TestSemanticIntentHint()
{
    const string question = "Which nearby car is likely to stop soon?";
    var router = new LocalIntentRouter();
    Equal(EngineerIntent.Unknown, router.Detect(question).Intent);
    var provider = new FakeProvider("must-not-be-used", new(
        EngineerIntent.PitWindow, null, [], "Pit timing is still being collected.", .86, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, provider);

    var reply = await orchestrator.AskAsync(question, Snapshot(6, 37, 96.4), true, "en",
        resolvedDecision: new(EngineerIntent.PitWindow, null, .86, "local-semantic"));

    Equal(EngineerIntent.PitWindow, reply.Decision.Intent);
    Equal("PitWindow", provider.LastPlanRequest?.LocalIntentHint ?? "");
    Equal(1, provider.PlanCallCount);
    Equal(0, provider.FormatCallCount);
    Equal("Pit timing is still being collected.", reply.Answer);
    True(reply.UsedCloudModel && reply.ModelFailure is null,
        "The accepted E5 intent did not retain natural provider wording");
    True(provider.LastPlanRequest?.AvailableTools.Keys.SequenceEqual(["pit_window"]) == true,
        "The accepted E5 intent did not lock the requested tool");
}

static async Task TestUnknownRequestRetainsClassField()
{
    var snapshot = ClassFieldSnapshot();
    var provider = new FakeProvider("must-not-be-used", new(
        EngineerIntent.Unknown, null, [], null, 0, "Fake"));
    var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider, () => snapshot);

    await orchestrator.AskAsync("Tell me something unrelated", snapshot, true, "en");

    Equal(1, provider.PlanCallCount);
    Equal(3, provider.LastPlanRequest!.SameClassCars.Count);
    True(provider.LastPlanRequest.AllowedMetrics.Count > 0,
        "An unknown question should retain the allowed class-field metrics");
    True(provider.LastPlanRequest.AvailableTools.Count > 1,
        "An unknown question should retain the local tool catalogue");
}

static async Task TestClassFieldSafetyGuards()
{
    var snapshot = ClassFieldSnapshot();
    var invalidDirectPlan = new AiQueryPlan(
        EngineerIntent.ClassFieldQuery, null, [new(5, ["class_position", "last_lap"])],
        "The leader ran 9:99.999.", .9, "Fake");
    var invalidProvider = new FakeProvider("must-not-be-used", invalidDirectPlan);
    var invalidOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), invalidProvider, () => snapshot);
    var invalidReply = await invalidOrchestrator.AskAsync("第一名上一圈多少？", snapshot, true, "en");
    True(!invalidReply.Answer.Contains("9:99.999", StringComparison.Ordinal), "An unsupported model number bypassed validation");
    True(invalidReply.ModelFailure?.Contains("unsupported numbers", StringComparison.OrdinalIgnoreCase) == true,
        "Rejected direct answer did not report its numeric validation failure");

    var stale = snapshot with { Timestamp = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2), DataAge = TimeSpan.FromSeconds(2) };
    var stalePlan = invalidDirectPlan with { Answer = "The leader ran 2:02.908." };
    var staleResult = ClassFieldQueryService.Execute(stalePlan, stale);
    var staleAnswer = LocalTemplateAiProvider.Format(staleResult, "en");
    True(staleAnswer.Contains("stale", StringComparison.OrdinalIgnoreCase), "Stale telemetry did not use the safe response");
    True(!staleAnswer.Contains("2:02", StringComparison.Ordinal), "A stale precise lap time reached the answer");

    var comparisonSnapshot = LiveFuzzySnapshot(42, 28.2, 96.107, 2.9, -2.4) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        DataAge = TimeSpan.Zero
    };
    var gapPlan = new AiQueryPlan(
        EngineerIntent.ClassFieldQuery, null,
        [new(5, ["class_position", "gap_to_player"]), new(4, ["class_position", "gap_to_player"])],
        null, .9, "test");
    var gapResult = ClassFieldQueryService.Execute(gapPlan, comparisonSnapshot);
    Equal(-8.0, Convert.ToDouble(gapResult.Fields["car_2_gap_to_car_1_seconds"]));
    var gapAnswer = LocalTemplateAiProvider.Format(gapResult, "en");
    True(gapAnswer.Contains("P12 is 8.0 seconds behind P1", StringComparison.OrdinalIgnoreCase),
        "The local P1-to-P12 comparison used player-relative gap direction");
    await Task.CompletedTask;
}

static async Task TestSelectedCarGap()
{
    var source = ClassFieldSnapshot();
    var first = source.Opponents[0] with { ClassPosition = 1, Position = 1, GapSeconds = 6.6, LapDifference = 0 };
    var second = source.Opponents[1] with { ClassPosition = 2, Position = 2, GapSeconds = 4.2, LapDifference = 0 };
    var snapshot = source with
    {
        Timestamp = DateTimeOffset.UtcNow,
        Opponents = [first, second]
    };
    var wrongProviderPlan = new AiQueryPlan(
        EngineerIntent.ClassFieldQuery, null,
        [new(second.CarIndex, ["class_position", "gap_to_player", "driver_name"])],
        "Demo Driver 02 is second at 4.2 seconds back.", .9, "Fake");
    var provider = new FakeProvider("unused", wrongProviderPlan);
    var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider, () => snapshot);

    var reply = await orchestrator.AskAsync("第一和第二目前的差距是多少？", snapshot, true, "en");

    Equal(EngineerIntent.ClassFieldQuery, reply.Decision.Intent);
    Equal("query_class_cars", reply.ToolResult.ToolName);
    True(provider.LastPlanRequest?.AllowedMetrics.Contains("gap_between_selected_cars") == true,
        "The model contract did not advertise the local pair-gap metric");
    True(Math.Abs(Convert.ToDouble(reply.ToolResult.Fields["gap_between_selected_cars_seconds"]) - 2.4) < .0001,
        "The selected-car gap was not calculated from both local car snapshots");
    True(reply.Answer.Contains("P2 is 2.4 seconds behind P1", StringComparison.OrdinalIgnoreCase),
        "The local pair-gap answer did not override the provider's player-relative interpretation");
    True(!reply.Answer.Contains("Demo Driver", StringComparison.OrdinalIgnoreCase),
        "The provider's incorrect answer was used instead of the local pair-gap template");
    True(reply.ModelFailure is null,
        "An intentionally local pair-gap answer was incorrectly recorded as a provider failure");

    var pPositionsProvider = new FakeProvider("unused", wrongProviderPlan);
    var pPositionsOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
        pPositionsProvider, () => snapshot);
    var pPositionsReply = await pPositionsOrchestrator.AskAsync("What's the gap between P1 and P2?", snapshot, true, "en");
    True(pPositionsReply.Answer.Contains("P2 is 2.4 seconds behind P1", StringComparison.OrdinalIgnoreCase),
        "The explicit P1/P2 wording did not use the local pair-gap path");

    // Reproduce the live sequence: a P3 front-car question followed by an explicit P1/P2 gap.
    var third = first with { CarIndex = 8, ClassPosition = 3, Position = 3, GapSeconds = 2.9 };
    foreach (var (question, language) in new[]
    {
        ("第一和第二相差多少？", "zh-HK"),
        ("What's the gap between P1 and P2?", "en")
    })
    {
        var contextualSnapshot = snapshot with { Timestamp = DateTimeOffset.UtcNow, Opponents = [first, second, third] };
        var contextualProvider = new FakeProvider("unused", wrongProviderPlan);
        var contextualOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
            contextualProvider, () => contextualSnapshot);
        await contextualOrchestrator.AskAsync("前車現在是什麼 pace？", contextualSnapshot, false, language);
        contextualSnapshot = contextualSnapshot with { Timestamp = DateTimeOffset.UtcNow };
        var contextualReply = await contextualOrchestrator.AskAsync(question, contextualSnapshot, true, language);
        True(contextualProvider.LastPlanRequest?.ConversationContext?.Any(turn => turn.TargetCarIndex == third.CarIndex) == true,
            "The regression fixture did not retain the previous P3 context");
        Equal(2, Convert.ToInt32(contextualReply.ToolResult.Fields["selected_count"]));
        True(!contextualReply.ToolResult.Fields.ContainsKey("car_3_index"),
            "An explicit P1/P2 gap inherited a third car from the prior question");
        True(contextualReply.Answer.Contains("2.4", StringComparison.Ordinal) &&
             contextualReply.Answer.Contains("P1", StringComparison.Ordinal) && contextualReply.Answer.Contains("P2", StringComparison.Ordinal),
            "The explicit pair did not answer the two-car gap after a front-car question");
        True(!contextualReply.Answer.Contains("資料已找到", StringComparison.Ordinal),
            "A two-car gap request fell back to the generic data-found response");

        // A genuine one-target comparison must still inherit its other target from context.
        contextualSnapshot = contextualSnapshot with { Timestamp = DateTimeOffset.UtcNow };
        await contextualOrchestrator.AskAsync("前車現在是什麼 pace？", contextualSnapshot, false, language);
        contextualSnapshot = contextualSnapshot with { Timestamp = DateTimeOffset.UtcNow };
        var followUp = await contextualOrchestrator.AskAsync("那第二名呢，跟他比差多少？", contextualSnapshot, true, language);
        Equal(2, Convert.ToInt32(followUp.ToolResult.Fields["selected_count"]));
        Equal(third.CarIndex, Convert.ToInt32(followUp.ToolResult.Fields["car_1_index"]));
        Equal(second.CarIndex, Convert.ToInt32(followUp.ToolResult.Fields["car_2_index"]));
    }

    var lappedSnapshot = snapshot with
    {
        Timestamp = DateTimeOffset.UtcNow,
        Opponents = [first, second with { LapDifference = -1 }]
    };
    var localPairPlan = new AiQueryPlan(EngineerIntent.ClassFieldQuery, null,
        [new(first.CarIndex, ["class_position", "gap_between_selected_cars"]),
         new(second.CarIndex, ["class_position", "gap_between_selected_cars"])],
        null, .9, "test");
    var lappedResult = ClassFieldQueryService.Execute(localPairPlan, lappedSnapshot);
    True(!lappedResult.Fields.ContainsKey("gap_between_selected_cars_seconds"),
        "A seconds gap was invented for cars on different laps");
    True(LocalTemplateAiProvider.Format(lappedResult, "en").Contains("not on the same lap", StringComparison.OrdinalIgnoreCase),
        "The different-lap pair did not return the safe unavailable answer");
    foreach (var count in new[] { 1, 3 })
    foreach (var language in new[] { "zh-HK", "en" })
    {
        var malformedPair = new ToolResult("query_class_cars", new Dictionary<string, object?>
        {
            ["selected_count"] = count,
            ["requested_metrics"] = new[] { "class_position", "gap_between_selected_cars" },
            ["car_1_class_position"] = 3
        }, [], snapshot.Timestamp, .9, []);
        var unavailable = LocalTemplateAiProvider.Format(malformedPair, language);
        True(unavailable.Contains(language == "en" ? "exactly two cars" : "無法提供差距", StringComparison.Ordinal),
            "A malformed pair-gap result pretended to answer the requested comparison");
    }
}

static async Task TestSemanticFirstRouting()
{
    const string question = "How many litres do we need at the next pit stop?";
    var snapshot = ClassFieldSnapshot();
    var plan = new AiQueryPlan(EngineerIntent.RefuelAmount, null, [], null, .9, "Fake", SelectedTools: ["refuel_amount"]);
    var provider = new FakeProvider("unused", plan);
    var flow = new RaceInteractionCoordinator(() => snapshot with { Timestamp = DateTimeOffset.UtcNow }, provider: provider);
    var rule = flow.DetectLocalIntent(question);
    Equal(EngineerIntent.PitWindow, rule.Intent);
    True(flow.ShouldConsultSemanticIntent(question, rule), "An incorrect PitWindow rule bypassed E5");
    var high = flow.ResolveSemanticIntent(question, rule,
        [new(EngineerIntent.RefuelAmount, .94), new(EngineerIntent.PitWindow, .84)], true);
    Equal(EngineerIntent.RefuelAmount, high.Intent);
    var corrected = await flow.AnswerDriverQuestionAsync(question, snapshot, true, "en", resolvedDecision: high);
    Equal("get_refuel_amount", corrected.ToolResult.ToolName);
    Equal(1, provider.PlanCallCount);
    Equal("RefuelAmount", provider.LastPlanRequest?.LocalIntentHint ?? "");

    foreach (var candidates in new IReadOnlyList<SemanticIntentCandidate>[]
    {
        [new(EngineerIntent.RefuelAmount, .86), new(EngineerIntent.PitWindow, .85)],
        [new(EngineerIntent.RefuelAmount, .70), new(EngineerIntent.PitWindow, .60)],
        [], [new(EngineerIntent.RefuelAmount, double.NaN)], [new(EngineerIntent.RefuelAmount, .99)]
    })
    {
        var fallbackProvider = new FakeProvider("unused", plan);
        var fallback = new RaceInteractionCoordinator(() => snapshot with { Timestamp = DateTimeOffset.UtcNow }, provider: fallbackProvider);
        var low = fallback.ResolveSemanticIntent(question, rule, candidates, true);
        Equal(EngineerIntent.Unknown, low.Intent);
        await fallback.AnswerDriverQuestionAsync(question, snapshot, true, "en", resolvedDecision: low);
        True(fallbackProvider.LastPlanRequest?.LocalIntentHint is null, "A low-confidence E5 decision reused the incorrect rule hint");
        True(fallbackProvider.LastPlanRequest!.AvailableTools.ContainsKey("refuel_amount") &&
             fallbackProvider.LastPlanRequest.AvailableTools.ContainsKey("pit_window"),
            "Poe did not receive alternatives after E5 rejected the local decision");
        Equal(1, fallbackProvider.PlanCallCount);
    }
    Equal(EngineerIntent.Unknown, flow.ResolveSemanticIntent(question, rule,
        [new(EngineerIntent.RefuelAmount, .99), new(EngineerIntent.PitWindow, .50)], false).Intent);
    Equal(EngineerIntent.Unknown, flow.ResolveSemanticIntent("What is the gap to the car behind?",
        flow.DetectLocalIntent("What is the gap to the car behind?"),
        [new(EngineerIntent.CarAhead, .931), new(EngineerIntent.CarBehind, .907)], true).Intent);
    Equal(EngineerIntent.Unknown, flow.FinalizeIntentDecision(question, rule).Intent);
    Equal(EngineerIntent.PitWindow, flow.FinalizeIntentDecision(question, rule, useModelForWording: false).Intent);
    var unavailableProvider = new FakeProvider("unused", plan);
    var unavailable = new RaceInteractionCoordinator(() => snapshot with { Timestamp = DateTimeOffset.UtcNow }, provider: unavailableProvider);
    await unavailable.AnswerDriverQuestionAsync(question, snapshot, true, "en");
    True(unavailableProvider.LastPlanRequest!.AvailableTools.Count > 1,
        "Missing E5 silently fell back to a single hard rule");
    foreach (var command in new[] { "cancel", "取消", "repeat", "重複" })
        True(!flow.ShouldConsultSemanticIntent(command, flow.DetectLocalIntent(command)), "A control command entered E5");
    foreach (var text in new[] { "現在刹車比是多少？", "What is the rear wing angle?", "Who is pitting soon?", "目前油量多少？", "前車呢？" })
        True(flow.ShouldConsultSemanticIntent(text, flow.DetectLocalIntent(text)), "An ordinary question bypassed E5: " + text);
    var pushRule = flow.DetectLocalIntent("Give me a push pace target.");
    var push = flow.ResolveSemanticIntent("Give me a push pace target.", pushRule,
        [new(EngineerIntent.PaceTarget, .96), new(EngineerIntent.CarAhead, .80)], true);
    Equal(PaceMode.Push, push.PaceMode!.Value);
}

static async Task TestSemanticPriorityAndWording()
{
    foreach (var language in new[] { "en", "zh-HK" })
    foreach (var state in new[] { "fresh", "missing", "stale", "disconnected" })
    {
        const string question = "How much fuel remains?";
        var snapshot = ClassFieldSnapshot() with
        {
            Timestamp = DateTimeOffset.UtcNow,
            DataAge = state == "stale" ? TimeSpan.FromSeconds(3) : TimeSpan.Zero,
            IsConnected = state != "disconnected",
            FuelLiters = state == "missing" ? null : 28.2
        };
        var provider = new FakeProvider("unused",
            new AiQueryPlan(EngineerIntent.FuelStatus, null, [], null, .9, "Fake", SelectedTools: ["fuel"]));
        var flow = new RaceInteractionCoordinator(() => snapshot, provider: provider);
        var decision = flow.ResolveSemanticIntent(question, flow.DetectLocalIntent(question),
            [new(EngineerIntent.FuelStatus, .99), new(EngineerIntent.EngineerIdentity, .50)], true);
        var reply = await flow.AnswerDriverQuestionAsync(question, snapshot, true, language, resolvedDecision: decision);
        Equal("get_fuel_status", reply.ToolResult.ToolName);
        Equal(1, provider.PlanCallCount);
        Equal("FuelStatus", provider.LastPlanRequest?.LocalIntentHint ?? "");
        True(!string.IsNullOrWhiteSpace(reply.Answer), "E5/provider path had no answer");
        if (state != "fresh")
            True(!reply.Answer.Contains("28.2", StringComparison.Ordinal), "Missing/stale/disconnected fuel was spoken");
    }

    const string compound = "Is it raining and should we use wets?";
    const string wording = "Track conditions remain under observation.";
    var current = ClassFieldSnapshot() with { Timestamp = DateTimeOffset.UtcNow };
    var acceptedPlan = new AiQueryPlan(EngineerIntent.Weather, null, [], wording, .9, "Fake",
        SelectedTools: ["weather", "tyres"]);
    foreach (var reverseIntent in new[] { false, true })
    {
        var provider = new FakeProvider("unused", reverseIntent
            ? acceptedPlan with { Intent = EngineerIntent.TyreRecommendation }
            : acceptedPlan);
        var flow = new RaceInteractionCoordinator(() => current, provider: provider);
        // Simulate the keyword rule choosing tyres while E5 confidently chooses weather.
        var decision = flow.ResolveSemanticIntent(compound,
            new(EngineerIntent.TyreRecommendation, null, .9, "local-rule"),
            [new(EngineerIntent.Weather, .99), new(EngineerIntent.TyreRecommendation, .70)], true);
        var reply = await flow.AnswerDriverQuestionAsync(compound, current, true, "en", resolvedDecision: decision);
        Equal(EngineerIntent.Weather, reply.Decision.Intent);
        Equal("Weather", provider.LastPlanRequest?.LocalIntentHint ?? "");
        Equal(1, provider.PlanCallCount);
        True(provider.LastPlanRequest!.RequiredTools.Contains("weather") &&
             provider.LastPlanRequest.RequiredTools.Contains("tyres"), "Compound query lost a requested tool");
        if (reverseIntent)
            True(reply.ModelFailure?.Contains("accepted E5 intent") == true, "Provider overrode the accepted E5 primary intent");
        else
        {
            Equal(wording, reply.Answer);
            True(reply.UsedCloudModel && reply.ModelFailure is null, "Poe wording was disabled after E5 classification");

            var json = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content =
                JsonSerializer.Serialize(new { intent = "Weather", selectedTools = new[] { "weather", "tyres" },
                    usedCars = Array.Empty<object>(), answer = wording, confidence = .9 }) } } } });
            using var http = new HttpClient(new StaticResponseHandler(json));
            var compatible = new OpenAiCompatibleProvider(http,
                new EngineerSettings { Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test" });
            var parsed = await compatible.PlanQueryAsync(provider.LastPlanRequest);
            Equal(EngineerIntent.Weather, parsed.Intent);
            Equal(wording, parsed.Answer ?? "");
            True(parsed.SelectedTools?.SequenceEqual(["weather", "tyres"]) == true,
                "Multi-tool E5 hint incorrectly used the single-tool plain-text response path");
        }
    }
}

static async Task TestPlayerPositionGap()
{
    var source = ClassFieldSnapshot();
    var leader = source.Opponents[0] with { GapSeconds = 6.6, LapDifference = 0 };
    var second = leader with { CarIndex = 7, ClassPosition = 2, Position = 2, GapSeconds = 4.2 };
    var third = leader with { CarIndex = 8, ClassPosition = 3, Position = 3, GapSeconds = 2.9 };
    var twelfth = source.Opponents[1] with { GapSeconds = 1.8, LapDifference = 0 };
    var wrongPlan = new AiQueryPlan(EngineerIntent.ClassFieldQuery, null,
        [new(second.CarIndex, ["class_position", "gap_to_player"]), new(source.PlayerCarIndex, ["class_position"])],
        "你與第一名的差距是4.2秒。", .95, "Fake");
    foreach (var (question, position) in new[]
    {
        ("我和第一差多少？", 1), ("我和第一名差多少？", 1), ("我和第1名差距是多少？", 1),
        ("我與第一相差多少？", 1), ("我们跟第一差多少？", 1), ("我和P1差多少？", 1),
        ("我和第二差多少？", 2), ("我和第十二差多少？", 12), ("我和第12位差多少？", 12),
        ("What's my gap to the leader?", 1), ("What is our gap to P1?", 1), ("How far are we behind the class leader?", 1)
    })
    foreach (var language in new[] { "zh-HK", "en" })
    {
        True(ClassFieldQueryService.TryGetPlayerGapClassPosition(question, out var parsed) && parsed == position,
            "A player/position gap reference was not recognized: " + question);
        var snapshot = source with { Timestamp = DateTimeOffset.UtcNow, Opponents = [leader, second, third, twelfth] };
        var provider = new FakeProvider("unused", wrongPlan);
        var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider, () => snapshot);
        await orchestrator.AskAsync("前車現在是什麼 pace？", snapshot, false, language);
        snapshot = snapshot with { Timestamp = DateTimeOffset.UtcNow };
        var reply = await orchestrator.AskAsync(question, snapshot, true, language);
        Equal(EngineerIntent.ClassFieldQuery, reply.Decision.Intent);
        Equal("query_class_cars", reply.ToolResult.ToolName);
        Equal(1, Convert.ToInt32(reply.ToolResult.Fields["selected_count"]));
        Equal(position, Convert.ToInt32(reply.ToolResult.Fields["car_1_class_position"]));
        True(reply.ModelFailure is null, "An explicit player/rank query was rejected: " + reply.ModelFailure);
        True(!reply.Answer.Contains("資料已找到", StringComparison.Ordinal) &&
             reply.Answer.Contains(language == "en" ? "seconds ahead of you" : "領先你", StringComparison.Ordinal),
            "A recognized player/rank query did not answer its gap");
    }

    foreach (var language in new[] { "zh-HK", "en" })
    {
        var missing = source with { Timestamp = DateTimeOffset.UtcNow, Opponents = [second, third] };
        var provider = new FakeProvider("unused", wrongPlan);
        var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider, () => missing);
        await orchestrator.AskAsync("前車現在是什麼 pace？", missing, false, language);
        missing = missing with { Timestamp = DateTimeOffset.UtcNow };
        var reply = await orchestrator.AskAsync("我和第一差多少？", missing, true, language);
        Equal(EngineerIntent.ClassFieldQuery, reply.Decision.Intent);
        Equal(0, Convert.ToInt32(reply.ToolResult.Fields["selected_count"]));
        True(reply.Answer.Contains("P1", StringComparison.Ordinal) &&
             reply.Answer.Contains(language == "en" ? "unavailable" : "缺少", StringComparison.Ordinal),
            "Missing P1 was mistaken for an unrecognized question");
        True(!reply.Answer.Contains("4.2", StringComparison.Ordinal), "P2 was substituted for missing P1");
        True(reply.ModelFailure is null, "The expected missing-target response was marked as a selection failure");

        var stale = missing with { Timestamp = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2), DataAge = TimeSpan.FromSeconds(2) };
        var staleAnswer = LocalTemplateAiProvider.Format(ClassFieldQueryService.ExecutePlayerGap(1, stale, DateTimeOffset.UtcNow), language);
        True(staleAnswer.Contains(language == "en" ? "stale" : "過期", StringComparison.Ordinal),
            "Player/rank gap bypassed the stale telemetry guard");
        var ownPosition = source with { Timestamp = DateTimeOffset.UtcNow, ClassPosition = 1, Opponents = [second] };
        True(LocalTemplateAiProvider.Format(ClassFieldQueryService.ExecutePlayerGap(1, ownPosition, DateTimeOffset.UtcNow), language)
                .Contains(language == "en" ? "You are class P1" : "你目前就是組別 P1", StringComparison.Ordinal),
            "A player who is P1 received an unrelated gap");
        var noGap = source with { Timestamp = DateTimeOffset.UtcNow, Opponents = [leader with { GapSeconds = null }] };
        True(LocalTemplateAiProvider.Format(ClassFieldQueryService.ExecutePlayerGap(1, noGap, DateTimeOffset.UtcNow), language)
                .Contains(language == "en" ? "unavailable" : "無法取得", StringComparison.Ordinal),
            "A missing gap became a zero or generic data-found answer");
        var lapped = source with { Timestamp = DateTimeOffset.UtcNow, Opponents = [leader with { LapDifference = 1 }] };
        var lappedAnswer = LocalTemplateAiProvider.Format(ClassFieldQueryService.ExecutePlayerGap(1, lapped, DateTimeOffset.UtcNow), language);
        True(lappedAnswer.Contains(language == "en" ? "1 laps" : "1 圈", StringComparison.Ordinal) &&
             !lappedAnswer.Contains("6.6", StringComparison.Ordinal), "A lap difference became a precise seconds gap");
        var offlineSnapshot = source with { Timestamp = DateTimeOffset.UtcNow, Opponents = [leader] };
        var offline = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), new LocalTemplateAiProvider(new LocalIntentRouter()), () => offlineSnapshot);
        var offlineReply = await offline.AskAsync("我和第一差多少？", offlineSnapshot, false, language);
        Equal(EngineerIntent.ClassFieldQuery, offlineReply.Decision.Intent);
        True(offlineReply.Answer.Contains("6.6", StringComparison.Ordinal), "The local fallback could not answer an explicit ranked-car gap");
    }
    foreach (var unrelated in new[] { "我和第一圈差多少？", "我和第一個彎差多少？", "我第一次進站要加多少油？", "前車差多少？" })
        True(!ClassFieldQueryService.TryGetPlayerGapClassPosition(unrelated, out _),
            "A non-position question was misinterpreted as a ranked-car gap: " + unrelated);
}

static RaceSnapshot ClassFieldSnapshot() => Snapshot(3, 20, 124) with
{
    Timestamp = DateTimeOffset.UtcNow,
    SessionName = "Race",
    SessionType = "Race",
    TrackName = "Barcelona",
    PlayerCarIndex = 0,
    PlayerClassId = 10,
    PlayerClassName = "GT3",
    ClassPosition = 25,
    OverallPosition = 25,
    Opponents =
    [
        new(5, 1, 1, 7, .4, 6.5, 122.9077, false, "GT3", 10, "5", "Steve Reis", 4),
        new(4, 12, 12, 6, .3, 2.4, 119.2558, false, "GT3", 10, "4", "Alex Saunders", 3),
        new(30, 2, 1, 7, .2, 1.0, 110.0, false, "LMP2", 20, "30", "Prototype Driver", 4)
    ]
};

static Task TestUnknownWeather()
{
    var engine = new StrategyEngine();
    var unknown = engine.Execute(new(EngineerIntent.Weather, null, 1, "test"), Snapshot(3, 45, 96.2));
    True(unknown.Fields["is_wet"] is null, "Missing wetness telemetry must remain unknown");
    True(unknown.Warnings.Count > 0, "Unknown weather requires a warning");

    var dry = engine.Execute(new(EngineerIntent.Weather, null, 1, "test"), Snapshot(3, 45, 96.2) with
    {
        Weather = new(24, 31, 0, TrackWetnessState.Dry, false, 2)
    });
    Equal(false, (bool)dry.Fields["is_wet"]!);
    Equal(false, (bool)dry.Fields["is_raining_on_track"]!);
    Equal(false, (bool)dry.Fields["rain_tyres_permitted"]!);
    Equal("dry", dry.Fields["track_wetness"]?.ToString() ?? "");

    var wet = engine.Execute(new(EngineerIntent.Weather, null, 1, "test"), Snapshot(3, 45, 96.2) with
    {
        Weather = new(24, 31, 0, TrackWetnessState.VeryLightlyWet, false, 2)
    });
    Equal(true, (bool)wet.Fields["is_wet"]!);
    Equal(false, (bool)wet.Fields["is_raining_on_track"]!);
    Equal("rain_stopped_but_track_still_wet", wet.Fields["weather_scenario"]?.ToString() ?? "");
    Equal("very_lightly_wet", wet.Fields["track_wetness"]?.ToString() ?? "");

    var startingRain = engine.Execute(new(EngineerIntent.Weather, null, 1, "test"), Snapshot(3, 45, 96.2) with
    {
        Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2)
    });
    Equal(true, (bool)startingRain.Fields["is_raining_on_track"]!);
    Equal(false, (bool)startingRain.Fields["is_wet"]!);
    Equal(true, (bool)startingRain.Fields["rain_tyres_permitted"]!);
    foreach (var source in new[] { startingRain, engine.Execute(new(EngineerIntent.TyreRecommendation, null, 1, "test"),
                 Snapshot(3, 45, 96.2) with { Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2) }) })
    {
        var modelFields = AiRequestFactory.ToAiToolResult(source).Fields;
        True(!modelFields.ContainsKey("declared_wet") && !modelFields.ContainsKey("rain_tyres_permitted"),
            "Wet-tyre permission leaked into model wording inputs");
    }
    Equal("light", startingRain.Fields["rain_intensity"]?.ToString() ?? "");
    Equal(.02, Convert.ToDouble(startingRain.Fields["precipitation_raw"]));
    True(AiRequestFactory.CreateAllowedNumbers(startingRain).All(number => number.Id != "precipitation_raw"),
        "Raw precipitation must never be speakable");
    Equal("raining_but_track_still_dry", startingRain.Fields["weather_scenario"]?.ToString() ?? "");

    var wetTyres = engine.Execute(new(EngineerIntent.TyreRecommendation, null, 1, "test"), Snapshot(3, 45, 96.2) with
    {
        Weather = new(24, 31, 0, TrackWetnessState.LightlyWet, false, 2),
        CurrentTireCompoundId = 0,
        PitTireCompoundId = 1,
        CurrentTireCompoundType = "Dry",
        PitTireCompoundType = "Wet",
        AvailableTireCompounds = new Dictionary<int, string> { [0] = "Dry", [1] = "Wet" }
    });
    Equal("get_tyre_recommendation", wetTyres.ToolName);
    Equal("wet", wetTyres.Fields["recommended_tyre_type"]?.ToString() ?? "");
    Equal("Dry", wetTyres.Fields["current_tyre_compound_type"]?.ToString() ?? "");
    Equal("Wet", wetTyres.Fields["selected_pit_tyre_compound_type"]?.ToString() ?? "");
    Equal(true, (bool)wetTyres.Fields["should_change"]!);
    return Task.CompletedTask;
}

static async Task TestProviderCompatibilityAndFallback()
{
    var snapshot = Snapshot(3, 45, 96.2) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        Opponents = [new(2, 3, 2, 3, .4, 4.2, 95.9, false, "GT3")]
    };
    var router = new LocalIntentRouter();
    Equal(EngineerIntent.CarAhead, router.Detect("What pace is the car ahead running?").Intent);

    var emptyProvider = new FakeProvider("must-not-be-used", new(
        EngineerIntent.Unknown, null, [], null, 0, "Fake"));
    var fallbackOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, emptyProvider, () => snapshot);
    var fallback = await fallbackOrchestrator.AskAsync("What pace is the car ahead running?", snapshot, true, "en");
    Equal(EngineerIntent.CarAhead, fallback.Decision.Intent);
    Equal("get_car_ahead", fallback.ToolResult.ToolName);
    True(fallback.Answer.StartsWith("Car ahead", StringComparison.Ordinal), "Unknown provider plan did not use the local car-ahead template");
    True(fallback.ModelFailure?.Contains("local intent fallback", StringComparison.OrdinalIgnoreCase) == true,
        "Unknown provider plan did not record the local fallback");
    Equal("CarAhead", emptyProvider.LastPlanRequest?.LocalIntentHint ?? "");

    const string providerContent = "```json\n{\"Intent\":\"get_car_ahead\",\"PaceMode\":\"Race\",\"SelectedTools\":[\"car_ahead\",\"relative_pace_ahead\"],\"UsedCars\":[],\"Answer\":\"Copy.\",\"Confidence\":0.9}\n```";
    var envelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = providerContent }, finish_reason = "stop" } }
    });
    var responseHandler = new StaticResponseHandler(envelope);
    using var http = new HttpClient(responseHandler);
    var provider = new OpenAiCompatibleProvider(http, new EngineerSettings
    {
        Provider = "Test",
        BaseUrl = "http://localhost/v1",
        Model = "test"
    });
    var request = AiRequestFactory.CreateQueryPlan(
        "What pace is the car ahead running?",
        snapshot,
        "en",
        new Dictionary<string, AiToolResult>());
    var parsed = await provider.PlanQueryAsync(request);
    Equal(EngineerIntent.CarAhead, parsed.Intent);
    Equal(PaceMode.Race, parsed.PaceMode ?? PaceMode.Push);
    Equal("Copy.", parsed.Answer ?? "");
    True(parsed.SelectedTools?.SequenceEqual(["car_ahead", "relative_pace_ahead"], StringComparer.OrdinalIgnoreCase) == true,
        "Provider selectedTools were not parsed from the query plan");
    Equal(providerContent, parsed.RawResponse ?? "");
    True(parsed.ParseWarning is null, "Compatible tool-name intent alias should not produce a parse warning");
    using var providerRequest = JsonDocument.Parse(responseHandler.LastRequestBody ?? "{}");
    Equal(1024, providerRequest.RootElement.GetProperty("max_tokens").GetInt32());
    var querySystemPrompt = providerRequest.RootElement.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";
    True(querySystemPrompt.Contains("allowedIntents", StringComparison.Ordinal) &&
         querySystemPrompt.Contains("Weather rather than WeatherQuery", StringComparison.Ordinal),
        "The provider prompt did not require exact request-scoped intent names");

    const string weatherAliasContent = "{\"intent\":\"WeatherQuery\",\"paceMode\":null,\"selectedTools\":[\"weather\"],\"usedCars\":[],\"answer\":\"Track state available.\",\"confidence\":0.8}";
    var weatherAliasEnvelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = weatherAliasContent }, finish_reason = "stop" } }
    });
    using var weatherAliasHttp = new HttpClient(new StaticResponseHandler(weatherAliasEnvelope));
    var weatherAliasProvider = new OpenAiCompatibleProvider(weatherAliasHttp, new EngineerSettings
    {
        Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test"
    });
    Equal(EngineerIntent.Weather, (await weatherAliasProvider.PlanQueryAsync(request)).Intent);

    const string pitAliasContent = "{\"intent\":\"PitWindowQuery\",\"paceMode\":null,\"usedCars\":[],\"answer\":\"Pit timing unavailable.\",\"confidence\":0.8}";
    var pitAliasEnvelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = pitAliasContent }, finish_reason = "stop" } }
    });
    using var pitAliasHttp = new HttpClient(new StaticResponseHandler(pitAliasEnvelope));
    var pitAliasProvider = new OpenAiCompatibleProvider(pitAliasHttp, new EngineerSettings
    {
        Provider = "Test",
        BaseUrl = "http://localhost/v1",
        Model = "test"
    });
    var pitAliasPlan = await pitAliasProvider.PlanQueryAsync(request);
    Equal(EngineerIntent.PitWindow, pitAliasPlan.Intent);

    const string identityAliasContent = "{\"intent\":\"EngineerIdentityQuery\",\"paceMode\":null,\"usedCars\":[],\"answer\":\"Copy.\",\"confidence\":0.8}";
    var identityAliasEnvelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = identityAliasContent }, finish_reason = "stop" } }
    });
    using var identityAliasHttp = new HttpClient(new StaticResponseHandler(identityAliasEnvelope));
    var identityAliasProvider = new OpenAiCompatibleProvider(identityAliasHttp, new EngineerSettings
    {
        Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test"
    });
    Equal(EngineerIntent.EngineerIdentity, (await identityAliasProvider.PlanQueryAsync(request)).Intent);

    const string paceAliasContent = "{\"intent\":\"PacePush\",\"paceMode\":\"Push\",\"usedCars\":[],\"answer\":\"Push.\",\"confidence\":0.8}";
    var paceAliasEnvelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = paceAliasContent }, finish_reason = "stop" } }
    });
    using var paceAliasHttp = new HttpClient(new StaticResponseHandler(paceAliasEnvelope));
    var paceAliasProvider = new OpenAiCompatibleProvider(paceAliasHttp, new EngineerSettings
    {
        Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test"
    });
    var paceAliasPlan = await paceAliasProvider.PlanQueryAsync(request);
    Equal(EngineerIntent.PaceTarget, paceAliasPlan.Intent);
    Equal(PaceMode.Push, paceAliasPlan.PaceMode ?? PaceMode.Race);

    const string objectMetricsContent = "{\"intent\":\"ClassFieldQuery\",\"paceMode\":null,\"usedCars\":[{\"carIndex\":2,\"metrics\":{\"car_number\":\"10\",\"class_position\":2,\"lap_difference\":1}}],\"answer\":\"#10 is P2.\",\"confidence\":0.9}";
    var objectMetricsEnvelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = objectMetricsContent }, finish_reason = "stop" } }
    });
    using var objectMetricsHttp = new HttpClient(new StaticResponseHandler(objectMetricsEnvelope));
    var objectMetricsProvider = new OpenAiCompatibleProvider(objectMetricsHttp, new EngineerSettings
    {
        Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test"
    });
    var objectMetricsPlan = await objectMetricsProvider.PlanQueryAsync(request);
    True(objectMetricsPlan.UsedCars.Single().Metrics.Contains("car_number", StringComparer.OrdinalIgnoreCase) &&
         objectMetricsPlan.UsedCars.Single().Metrics.Contains("lap_difference", StringComparer.OrdinalIgnoreCase),
        "Poe metric:value compatibility did not retain the locally validated metric names");

    const string directContent = "Car ahead is 2.8 seconds away.";
    var directEnvelope = JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content = directContent }, finish_reason = "stop" } },
        usage = new { prompt_tokens = 200, completion_tokens = 12 }
    });
    var directHandler = new StaticResponseHandler(directEnvelope);
    using var directHttp = new HttpClient(directHandler);
    var directProvider = new OpenAiCompatibleProvider(directHttp, new EngineerSettings
    {
        Provider = "Test",
        BaseUrl = "http://localhost/v1",
        Model = "test"
    });
    var directTool = new AiToolResult("get_car_ahead",
        new Dictionary<string, object?> { ["gap_seconds"] = 2.8 }, .9, []);
    var directRequest = AiRequestFactory.CreateQueryPlan("Where is the car ahead?", snapshot, "en",
        new Dictionary<string, AiToolResult> { ["car_ahead"] = directTool }, localIntentHint: EngineerIntent.CarAhead);
    var directPlan = await directProvider.PlanQueryAsync(directRequest);
    Equal(EngineerIntent.CarAhead, directPlan.Intent);
    Equal(directContent, directPlan.Answer ?? "");
    Equal(12, directPlan.CompletionTokens ?? 0);
    using var directProviderRequest = JsonDocument.Parse(directHandler.LastRequestBody ?? "{}");
    var directSystemPrompt = directProviderRequest.RootElement.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";
    True(directSystemPrompt.Contains("no JSON", StringComparison.OrdinalIgnoreCase),
        "A locally resolved question should request only the spoken answer");

    var wordingHandler = new StaticResponseHandler(directEnvelope);
    using var wordingHttp = new HttpClient(wordingHandler);
    var wordingProvider = new OpenAiCompatibleProvider(wordingHttp, new EngineerSettings
    {
        Provider = "Test",
        BaseUrl = "http://localhost/v1",
        Model = "test"
    });
    var wordingResult = new ToolResult("get_car_ahead",
        new Dictionary<string, object?> { ["gap_seconds"] = 2.8 }, [], snapshot.Timestamp, .9, []);
    var wordingRequest = AiRequestFactory.Create("Where is the car ahead?",
        new IntentDecision(EngineerIntent.CarAhead, null, 1, "test"), wordingResult, snapshot, "en");
    await wordingProvider.FormatAnswerAsync(wordingRequest);
    using var wordingProviderRequest = JsonDocument.Parse(wordingHandler.LastRequestBody ?? "{}");
    Equal(1024, wordingProviderRequest.RootElement.GetProperty("max_tokens").GetInt32());
    Equal(.25, wordingProviderRequest.RootElement.GetProperty("temperature").GetDouble());
    var wordingSystemPrompt = wordingProviderRequest.RootElement.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";
    True(!wordingSystemPrompt.Contains("Car #02 ahead is expected", StringComparison.Ordinal),
        "A fixed automatic-report English sentence leaked into the wording prompt");

    const string streamedAnswer = "Car ahead is 2.8 seconds away. Hold current pace.";
    var sse = string.Join("\n\n",
        "data: {\"choices\":[{\"delta\":{\"content\":\"Car ahead is 2.8 seconds away.\"},\"finish_reason\":null}]}",
        "data: {\"choices\":[{\"delta\":{\"content\":\" Hold current pace.\"},\"finish_reason\":null}]}",
        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}",
        "data: [DONE]") + "\n\n";
    var streamingHandler = new StreamingResponseHandler(sse);
    using var streamingHttp = new HttpClient(streamingHandler);
    var streamingProvider = new OpenAiCompatibleProvider(streamingHttp, new EngineerSettings
    {
        Provider = "Test",
        BaseUrl = "http://localhost/v1",
        Model = "test"
    });
    AiStreamSentence? streamedSentence = null;
    var streamedPlan = await streamingProvider.PlanQueryStreamingAsync(
        directRequest,
        sentence =>
        {
            streamedSentence = sentence;
            return ValueTask.CompletedTask;
        });
    Equal(streamedAnswer, streamedPlan.Answer ?? "");
    Equal("Car ahead is 2.8 seconds away.", streamedSentence?.Text ?? "");
    True(streamedSentence?.HasMore == true, "The first complete streamed sentence was not published before completion");
    True(streamedPlan.FirstTokenMilliseconds is not null && streamedPlan.FirstSentenceMilliseconds is not null,
        "Streaming timing markers were not captured");
    using var streamingRequest = JsonDocument.Parse(streamingHandler.LastRequestBody ?? "{}");
    True(streamingRequest.RootElement.GetProperty("stream").GetBoolean(), "Poe streaming request did not set stream=true");

    var jsonStreamingHandler = new StaticResponseHandler(directEnvelope);
    using var jsonStreamingHttp = new HttpClient(jsonStreamingHandler);
    var jsonStreamingProvider = new OpenAiCompatibleProvider(jsonStreamingHttp, new EngineerSettings
    {
        Provider = "Test",
        BaseUrl = "http://localhost/v1",
        Model = "test"
    });
    var unexpectedStreamCallback = 0;
    var jsonStreamingPlan = await jsonStreamingProvider.PlanQueryStreamingAsync(
        directRequest,
        _ => { unexpectedStreamCallback++; return ValueTask.CompletedTask; });
    Equal(directContent, jsonStreamingPlan.Answer ?? "");
    Equal(0, unexpectedStreamCallback);

    var unsafeRepairProvider = new FakeProvider("unused", new(
        EngineerIntent.Repairs, null, [], "Repair telemetry is unavailable. Box this lap.", .8, "Fake"));
    var repairSnapshot = snapshot with { Repairs = new(null, null, null), Timestamp = DateTimeOffset.UtcNow };
    var repairOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, unsafeRepairProvider, () => repairSnapshot);
    var repairReply = await repairOrchestrator.AskAsync("damage", repairSnapshot, true, "en");
    True(!repairReply.Answer.Contains("Box this lap", StringComparison.OrdinalIgnoreCase),
        "Missing repair telemetry incorrectly authorized an immediate pit call");
    True(repairReply.Answer.Contains("unavailable", StringComparison.OrdinalIgnoreCase),
        "Missing repair telemetry did not use the safe local fallback");
}

static async Task TestSpeechTextSegments()
{
    foreach (var (text, first) in new[]
    {
        ("后车正在接近。它主要在最后一个计时段比你快。", "后车正在接近。"),
        ("赛道开始变湿！进弯时注意路面抓地力变化。", "赛道开始变湿！"),
        ("要准备换雨胎吗？请确认是否需要准备。", "要准备换雨胎吗？"),
        ("前车上一圈1:36.050。你上一圈是1:36.183。", "前车上一圈1:36.050。"),
        ("前车每圈快0.36秒；差距目前为2.4秒，先保持节奏。", "前车每圈快0.36秒；"),
        ("你的ABS触发偏多。主要出现在Turn 3的刹车区。", "你的ABS触发偏多。")
    })
    {
        var chunks = SpeechTextSegments.SplitForPlayback(text);
        Equal(2, chunks.Count);
        Equal(first, chunks[0]);
        Equal(text, string.Concat(chunks));
        True(chunks.All(chunk => !string.IsNullOrWhiteSpace(chunk)), "Empty TTS chunk");
    }
    const string longClause = "前车在最后一个计时段持续比你快，主要差距集中在连续弯出口，目前先保持自己的节奏。";
    Equal(2, SpeechTextSegments.SplitForPlayback(longClause).Count);
    foreach (var text in new[] { "", "后车差距2.4秒。", "后车快0.36秒，差距2.4秒。", "前车上一圈1:36.050", "ABS active at Turn 3.", "这是没有标点但仍然需要完整保留不能任意从中间拆开的中文回答" })
    {
        var chunks = SpeechTextSegments.SplitForPlayback(text);
        Equal(1, chunks.Count);
        Equal(text, chunks[0]);
    }
    foreach (var final in new[] { false, true })
    {
        Equal("前车上一圈1:36.050。", SpeechTextSegments.FirstCompleteSentence("前车上一圈1:36.050。你的上一圈慢一些。", final) ?? "");
        Equal("The gap is 2.4 seconds.", SpeechTextSegments.FirstCompleteSentence("The gap is 2.4 seconds. Hold pace.", final) ?? "");
        Equal("Use e.g. ABS data.", SpeechTextSegments.FirstCompleteSentence("Use e.g. ABS data. Hold pace.", final) ?? "");
        Equal("Ask Dr. Smith.", SpeechTextSegments.FirstCompleteSentence("Ask Dr. Smith. Hold pace.", final) ?? "");
    }
    True(SpeechTextSegments.FirstCompleteSentence("前车上一圈1:36.", false) is null, "A partial lap time became a streamed sentence");
    True(SpeechTextSegments.FirstCompleteSentence("Gap is 2.", false) is null, "An incomplete decimal became a sentence");
    var english = SpeechTextSegments.SplitForPlayback("Car ahead is 2.8 seconds away. Hold the current pace and keep it clean.");
    Equal(2, english.Count);
    Equal("Car ahead is 2.8 seconds away.", english[0]);
    // Exercise the real SSE reader with a punctuation-only token and no Chinese spaces.
    foreach (var deltas in new[]
    {
        new[] { "前车上一圈1:36.", "050", "。", "你的上一圈慢一些。" },
        new[] { "前车上一圈1:36.050。你的", "上一圈慢一些。" }
    })
    {
        var sse = string.Join("\n\n", deltas.Select(delta => "data: " + JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { content = delta }, finish_reason = (string?)null } }
        }))) + "\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
        using var http = new HttpClient(new StreamingResponseHandler(sse));
        var provider = new OpenAiCompatibleProvider(http, new EngineerSettings { Provider = "Test", BaseUrl = "http://localhost/v1", Model = "test" });
        var request = AiRequestFactory.CreateQueryPlan("前车圈速多少？", Snapshot(3, 45, 96.2), "zh-CN",
            new Dictionary<string, AiToolResult> { ["car_ahead"] = new("get_car_ahead", new Dictionary<string, object?>(), .9, []) },
            localIntentHint: EngineerIntent.CarAhead);
        var prefixes = new List<AiStreamSentence>();
        var result = await provider.PlanQueryStreamingAsync(request, sentence => { prefixes.Add(sentence); return ValueTask.CompletedTask; });
        Equal(1, prefixes.Count);
        Equal("前车上一圈1:36.050。", prefixes[0].Text);
        True(prefixes[0].HasMore, "Chinese first sentence was delayed until stream completion");
        Equal(string.Concat(deltas), result.Answer ?? "");
    }
}

static async Task TestStreamingSentenceSafety()
{
    var snapshot = Snapshot(3, 45, 96.2) with { Timestamp = DateTimeOffset.UtcNow };
    var router = new LocalIntentRouter();

    var invalidProvider = new StreamingFakeProvider("Fuel is 999.0 liters. Hold current pace.");
    var invalidOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, invalidProvider, () => snapshot);
    var invalidStreamCount = 0;
    var invalidReply = await invalidOrchestrator.AskAsync(
        "How much fuel is left?", snapshot, true, "en",
        streamedSentenceReady: _ => invalidStreamCount++);
    Equal(0, invalidStreamCount);
    True(!invalidReply.Answer.Contains("999.0", StringComparison.Ordinal),
        "An invented streamed number reached the spoken answer");

    var validProvider = new StreamingFakeProvider("Fuel is 45.0 liters. Hold current pace.");
    var validOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, validProvider, () => snapshot);
    AiStreamSentence? accepted = null;
    await validOrchestrator.AskAsync(
        "How much fuel is left?", snapshot, true, "en",
        streamedSentenceReady: sentence => accepted = sentence);
    True(validProvider.StreamingPlanCalls == 1,
        $"Streaming planning was not used; calls={validProvider.StreamingPlanCalls}");
    var streamedAllowed = validProvider.LastPlanRequest?.AllowedNumbers.Values.SelectMany(x => x).ToArray() ?? [];
    var directValidation = new AiNumberValidator().Validate("Fuel is 45.0 liters.", streamedAllowed);
    True(directValidation.IsValid,
        $"Valid streamed fuel number was rejected: {string.Join(", ", directValidation.RejectedNumbers)}; allowed={string.Join(" | ", streamedAllowed.Select(x => $"{x.Id}:{x.Display}"))}");
    Equal("Fuel is 45.0 liters.", accepted?.Text ?? "");
    True(accepted?.HasMore == true, "A valid first sentence was not released for early audio");

    var pitReport = new SituationReport(
        "Car #2 ahead and car #4 behind are expected to pit soon.",
        "mid_race",
        [new SituationReportItem(
            "same_class_pit_window",
            "pit",
            98,
            .9,
            1,
            "Car #2 ahead and car #4 behind are expected to pit soon.",
            new Dictionary<string, object?>
            {
                ["pit_candidate_1_car_number"] = "2",
                ["pit_candidate_1_direction"] = "ahead",
                ["pit_candidate_2_car_number"] = "4",
                ["pit_candidate_2_direction"] = "behind"
            })],
        [],
        []);
    var incompletePrefixProvider = new StreamingFakeProvider(
        "Car #2 ahead is expected to pit soon. Car #4 behind is expected to pit soon.");
    var reportOrchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router,
        incompletePrefixProvider, () => snapshot);
    var incompletePrefixCount = 0;
    var reportWording = await reportOrchestrator.PhraseSituationReportAsync(
        pitReport, snapshot, true, "en", interactionMode: "automatic_report_demo",
        streamedSentenceReady: _ => incompletePrefixCount++);
    True(reportWording.UsedCloudModel, "The complete multi-car report should remain valid");
    Equal(0, incompletePrefixCount);
}

static Task TestAutomaticPitReport()
{
    var now = new DateTimeOffset(2026, 8, 4, 12, 0, 0, TimeSpan.Zero);
    var strategy = new StrategyEngine();
    var engine = new SituationReportEngine(strategy, () => now);
    var seed = PitPatternSnapshot(4, false) with { Timestamp = now };
    strategy.Observe(seed);

    var earlyPitStrategy = new StrategyEngine();
    var earlyPitReports = new SituationReportEngine(earlyPitStrategy, () => now);
    var earlyPitSeed = PitPatternSnapshot(1, false) with { Timestamp = now };
    earlyPitStrategy.Observe(earlyPitSeed);
    var earlyPitEntry = PitPatternSnapshot(1, true) with { Timestamp = now.AddSeconds(1) };
    var earlyPitAutomatic = earlyPitReports.BuildAutomatic(earlyPitEntry, "en");
    True(earlyPitAutomatic.SelectedItems.All(item => item.EventType != "same_class_pit_window"),
        "Lap 1-2 pit activity triggered an automatic undercut report");
    foreach (var entryLap in new[] { 5, 25, 45 })
    {
        strategy.Observe(PitPatternSnapshot(entryLap, true) with { Timestamp = now.AddSeconds(entryLap) });
        strategy.Observe(PitPatternSnapshot(entryLap + 1, false) with { Timestamp = now.AddSeconds(entryLap + 1) });
    }

    var approaching = PitPatternSnapshot(63, false) with { Timestamp = now.AddMinutes(4) };
    var first = engine.BuildAutomatic(approaching, "en");
    True(first.SelectedItems.Count == 1 && first.SelectedItems[0].EventType == "same_class_pit_window",
        "Automatic report should announce a reliable same-class pit window");
    True(first.Answer.Contains("expected to pit", StringComparison.OrdinalIgnoreCase),
        "Automatic pit-window message should be local and actionable");
    True(!first.Answer.Contains("same-class", StringComparison.OrdinalIgnoreCase) &&
         !first.Answer.Contains("same class", StringComparison.OrdinalIgnoreCase),
        "Automatic pit-window radio wording should avoid internal class terminology");
    True(first.Answer.Contains("Car #02 ahead", StringComparison.Ordinal) &&
         first.Answer.Contains("Car #04 behind", StringComparison.Ordinal) &&
         first.Answer.Contains("within the next 2 laps", StringComparison.Ordinal) &&
         !first.Answer.Contains("#01", StringComparison.Ordinal) &&
         !first.Answer.Contains("65", StringComparison.Ordinal),
        "Automatic pit-window message should prioritize the nearest car ahead and behind");
    True(first.SelectedItems[0].Facts.ContainsKey("pit_candidate_1_car_number") &&
         first.SelectedItems[0].Facts.ContainsKey("pit_candidate_1_class_position"),
        "Automatic pit-window facts should include monitored car identity fields");

    var fuelStrategy = new StrategyEngine();
    RaceSnapshot FuelSnapshot(int lap, double fuel) => Snapshot(lap, fuel, 96.2) with
    {
        Timestamp = now.AddSeconds(lap),
        DataAge = TimeSpan.Zero,
        SessionName = "Fuel Critical Auto Demo",
        SessionType = "Race",
        SessionPhase = "Racing",
        LapsRemaining = 20,
        FuelPercent = fuel / 110d
    };
    fuelStrategy.Observe(FuelSnapshot(1, 14.0));
    fuelStrategy.Observe(FuelSnapshot(2, 11.4));
    fuelStrategy.Observe(FuelSnapshot(3, 8.8));
    fuelStrategy.Observe(FuelSnapshot(4, 6.2));
    fuelStrategy.Observe(FuelSnapshot(5, 3.6));
    var fuelCriticalSnapshot = FuelSnapshot(6, 1.4);
    var fuelCritical = new SituationReportEngine(fuelStrategy, () => now)
        .BuildAutomatic(fuelCriticalSnapshot, "en");
    True(fuelCritical.SelectedItems.Count == 1 && fuelCritical.SelectedItems[0].EventType == "fuel_critical",
        "Critical fuel must trigger an automatic box-this-lap report");
    True(fuelCritical.Answer.Contains("Box this lap", StringComparison.OrdinalIgnoreCase),
        "Critical-fuel demo did not provide the required pit instruction");

    var manual = engine.Build(approaching, "en");
    True(manual.SelectedItems.Any(item => item.EventType == "same_class_pit_window"),
        "Automatic cooldown must not suppress a separate F10 report");
    StrategyEngine SeedPitStrategy()
    {
        var seeded = new StrategyEngine();
        seeded.Observe(seed);
        foreach (var entryLap in new[] { 5, 25, 45 })
        {
            seeded.Observe(PitPatternSnapshot(entryLap, true) with { Timestamp = now.AddSeconds(entryLap) });
            seeded.Observe(PitPatternSnapshot(entryLap + 1, false) with { Timestamp = now.AddSeconds(entryLap + 1) });
        }
        return seeded;
    }
    var practiceReport = new SituationReportEngine(SeedPitStrategy(), () => now)
        .BuildAutomatic(approaching with { SessionType = "Practice", SessionName = "Open Practice" }, "en");
    True(practiceReport.SelectedItems.Count == 0,
        "Practice must not emit race-strategy automatic reports");
    var qualifyingReport = new SituationReportEngine(SeedPitStrategy(), () => now)
        .BuildAutomatic(approaching with { SessionType = "Qualify", SessionName = "Lone Qualify" }, "en");
    True(qualifyingReport.SelectedItems.Count == 0,
        "Qualifying must not emit opponent pit-window automatic reports");
    var repeated = engine.BuildAutomatic(approaching, "en");
    True(repeated.SelectedItems.Count == 0, "Automatic pit-window event must be suppressed during cooldown");
    now = now.AddSeconds(121);
    var afterCooldown = engine.BuildAutomatic(approaching, "en");
    True(afterCooldown.SelectedItems.Count == 0,
        "An unchanged automatic event must remain suppressed after the shared cooldown expires");

    var actualEntry = PitPatternSnapshot(64, true) with { Timestamp = now.AddSeconds(1) };
    var observed = engine.BuildAutomatic(actualEntry, "en");
    True(observed.SelectedItems.Count == 1 && observed.SelectedItems[0].Message.Contains("entered pit road", StringComparison.OrdinalIgnoreCase),
        "A newly observed same-class pit entry should be an automatic high-priority event");

    var startTrafficEngine = new SituationReportEngine(new StrategyEngine(), () => now);
    var startTraffic = Snapshot(2, 45, 96.4) with
    {
        Timestamp = now,
        SessionType = "Race",
        SessionPhase = "Racing",
        LapsRemaining = 30,
        PlayerClassName = "GT3",
        ClassPosition = 3,
        Opponents = [new(8, 7, 4, 2, .4, -1.2, 95.5, false, "GT3")]
    };
    var automaticTraffic = startTrafficEngine.BuildAutomatic(startTraffic, "en");
    True(automaticTraffic.SelectedItems.All(item => item.EventType != "rear_pressure"),
        "Automatic reports must not announce rear pressure from one unverified lap-time delta");
    var yellowTraffic = new SituationReportEngine(new StrategyEngine(), () => now)
        .BuildAutomatic(startTraffic with { SessionFlags = 0x0008 }, "en");
    True(yellowTraffic.SelectedItems.Count == 0,
        "Automatic reports must not announce yellow flags or start traffic while a yellow is active");
    var qualifyingTraffic = new SituationReportEngine(new StrategyEngine(), () => now)
        .BuildAutomatic(startTraffic with { SessionType = "Qualify", SessionName = "Lone Qualify" }, "en");
    True(qualifyingTraffic.SelectedItems.Count == 0,
        "Qualifying must not announce race-position traffic strategy");

    var midRaceTraffic = startTraffic with
    {
        Lap = 10,
        Opponents = [startTraffic.Opponents[0] with { Lap = 10 }]
    };
    var automaticMidRaceTraffic = new SituationReportEngine(new StrategyEngine(), () => now)
        .BuildAutomatic(midRaceTraffic, "en");
    True(automaticMidRaceTraffic.SelectedItems.All(item => item.EventType != "rear_pressure"),
        "Mid-race traffic also requires a verified multi-sample trend");

    var weatherStrategy = new StrategyEngine();
    var weatherReports = new SituationReportEngine(weatherStrategy, () => now);
    var dryWeather = Snapshot(10, 45, 96.4) with
    {
        Timestamp = now,
        SessionType = "Race",
        SessionPhase = "Racing",
        LapsRemaining = 40,
        Weather = new(24, 31, 0, TrackWetnessState.Dry, false, 2)
    };
    weatherReports.BuildAutomatic(dryWeather, "en");
    var rainStarted = weatherReports.BuildAutomatic(dryWeather with
    {
        Timestamp = now.AddSeconds(1),
        Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2)
    }, "en");
    True(rainStarted.SelectedItems.Count == 1 && rainStarted.SelectedItems[0].EventType == "rain_state",
        "Rain starting should be eligible for automatic reporting");
    var qualifyingWeatherStrategy = new StrategyEngine();
    var qualifyingWeatherReports = new SituationReportEngine(qualifyingWeatherStrategy, () => now);
    var qualifyingDry = dryWeather with { SessionType = "Qualify", SessionName = "Lone Qualify" };
    qualifyingWeatherReports.BuildAutomatic(qualifyingDry, "en");
    var qualifyingRain = qualifyingWeatherReports.BuildAutomatic(qualifyingDry with
    {
        Timestamp = now.AddSeconds(1),
        Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2)
    }, "en");
    True(qualifyingRain.SelectedItems.Count == 1 && qualifyingRain.SelectedItems[0].EventType == "rain_state",
        "Qualifying should retain high-priority rain-state automatic reports");
    var practiceRain = new SituationReportEngine(new StrategyEngine(), () => now).BuildAutomatic(
        qualifyingDry with
        {
            SessionType = "Practice",
            SessionName = "Open Practice",
            Weather = new(24, 31, .02, TrackWetnessState.MostlyDry, true, 2)
        }, "en");
    True(practiceRain.SelectedItems.Count == 0,
        "Practice must stay silent even when an automatic weather candidate exists");
    now = now.AddSeconds(30);
    var trackTurnedWet = weatherReports.BuildAutomatic(dryWeather with
    {
        Timestamp = now.AddSeconds(2),
        Weather = new(24, 31, .02, TrackWetnessState.VeryLightlyWet, true, 2)
    }, "en");
    True(trackTurnedWet.SelectedItems.Count == 0,
        "A different automatic event state must still respect the shared radio cooldown");
    now = now.AddSeconds(31);
    trackTurnedWet = weatherReports.BuildAutomatic(dryWeather with
    {
        Timestamp = now,
        Weather = new(24, 31, .02, TrackWetnessState.VeryLightlyWet, true, 2)
    }, "en");
    True(trackTurnedWet.SelectedItems.Count == 1 && trackTurnedWet.SelectedItems[0].EventType == "rain_state",
        "A changed weather state should report after the shared cooldown");
    now = now.AddSeconds(61);
    var unchangedWet = weatherReports.BuildAutomatic(dryWeather with
    {
        Timestamp = now.AddSeconds(3),
        Weather = new(24, 31, .02, TrackWetnessState.VeryLightlyWet, true, 2)
    }, "en");
    True(unchangedWet.SelectedItems.Count == 0,
        "Unchanged wet weather must remain suppressed even after the automatic cooldown");

    RaceSnapshot TyreComparisonSnapshot(int lap) => Snapshot(lap, 45, 100) with
    {
        Timestamp = now.AddSeconds(lap),
        SessionName = "Automatic Tyre Crossover",
        SessionType = "Race",
        SessionPhase = "Racing",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        CurrentTireCompoundType = "Dry",
        Weather = new(24, 31, 0, TrackWetnessState.Dry, false, 2),
        Opponents =
        [
            new(5, 2, 2, lap, .4, 1.2, 98.0, false, "GT3", 10, "05", "Wet Driver 05", TireCompoundType: "Wet"),
            new(6, 4, 4, lap, .6, -1.4, 98.4, false, "GT3", 10, "06", "Wet Driver 06", TireCompoundType: "Wet")
        ]
    };
    var crossoverStrategy = new StrategyEngine();
    for (var lap = 10; lap <= 13; lap++) crossoverStrategy.Observe(TyreComparisonSnapshot(lap));
    var crossoverSnapshot = TyreComparisonSnapshot(14);
    var crossover = new SituationReportEngine(crossoverStrategy, () => now)
        .BuildAutomatic(crossoverSnapshot, "en");
    True(crossover.SelectedItems.Count == 1 && crossover.SelectedItems[0].EventType == "tyre_crossover",
        "A verified dry/wet pace crossover should be eligible for automatic reporting");

    static RaceSnapshot SwitchSnapshot(int lap, OpponentSnapshot opponent, double playerLap = 100) => new()
    {
        IsConnected = true,
        SessionName = "Automatic Tyre Switch",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackName = "Spa",
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        PlayerCarIndex = 0,
        Lap = lap,
        LastLapSeconds = playerLap,
        BestLapSeconds = 95,
        CurrentTireCompoundType = "Dry",
        Weather = new(24, 31, .02, TrackWetnessState.VeryLightlyWet, true, 2),
        Opponents = [opponent]
    };
    static OpponentSnapshot SwitchCar(int lap, bool pit, string tyre, double? lastLap) =>
        new(5, 2, 2, lap, .5, 1.2, lastLap, pit, "GT3", 10, "05", "Switch Driver", TireCompoundType: tyre);
    var switchStrategy = new StrategyEngine();
    var switchReports = new SituationReportEngine(switchStrategy, () => now);
    var switchInitial = SwitchSnapshot(10, SwitchCar(10, false, "Dry", null));
    switchReports.BuildAutomatic(switchInitial, "en"); // Records the initial wet-weather report.
    switchStrategy.Observe(SwitchSnapshot(10, SwitchCar(10, true, "Dry", null)));
    now = now.AddSeconds(61);
    var switchObserved = switchReports.BuildAutomatic(
        SwitchSnapshot(10, SwitchCar(10, true, "Wet", null)), "en");
    True(switchObserved.SelectedItems.Count == 1 && switchObserved.SelectedItems[0].EventType == "tyre_switch_pace" &&
         switchObserved.SelectedItems[0].Facts.GetValueOrDefault("comparison_available") is false,
        "The first same-class tyre switch should be announced while its valid lap is pending");
    switchStrategy.Observe(SwitchSnapshot(11, SwitchCar(11, false, "Wet", 120)));
    var switchComparedDuringCooldown = switchReports.BuildAutomatic(
        SwitchSnapshot(12, SwitchCar(12, false, "Wet", 98), 100), "en");
    True(switchComparedDuringCooldown.SelectedItems.Count == 0,
        "A tyre comparison update must respect the shared automatic-report cooldown");
    now = now.AddSeconds(61);
    var switchCompared = switchReports.BuildAutomatic(
        SwitchSnapshot(12, SwitchCar(12, false, "Wet", 98), 100), "en");
    True(switchCompared.SelectedItems.Count == 1 && switchCompared.SelectedItems[0].EventType == "tyre_switch_pace" &&
         switchCompared.SelectedItems[0].Facts.GetValueOrDefault("comparison_available") is true,
        "The first valid switched-tyre lap should unlock a follow-up automatic report");
    return Task.CompletedTask;
}

static async Task TestTopSpeed()
{
    var origin = DateTimeOffset.UtcNow;
    RaceSnapshot At(int frame, double? speed = null) => Snapshot(1 + frame / 60, 30, 96) with
    {
        Timestamp = origin.AddSeconds(frame / 60d), TrackSurface = 3,
        TrackName = "Top speed test", TrackCode = "speed-test", SessionId = 1,
        LapDistance = (frame % 60) / 60d,
        SpeedMs = speed ?? 60 + (frame < 60 ? 10 : 12) * Math.Sin(Math.PI * (frame % 60) / 60d)
    };
    var memory = new RaceIntelligenceStore();
    for (var i = 0; i <= 90; i++) memory.TopSpeeds.Observe(At(i));
    var s = At(90);
    var result = memory.TopSpeeds.Build(s);
    Equal(252d, Convert.ToDouble(result.Fields["previous_top_speed_kph"]));
    Equal(259.2d, Convert.ToDouble(result.Fields["current_top_speed_kph"]));
    Equal(7.2d, Convert.ToDouble(result.Fields["comparison_difference_kph"]));
    Equal(true, (bool)result.Fields["previous_lap_complete"]!);
    Equal("higher", (string)result.Fields["comparison_direction"]!);
    var betweenTicks = new TopSpeedTracker();
    for (var i = 0; i < 16; i++) betweenTicks.Observe(At(i, i == 1 ? 60.4 : 60));
    Equal(217.4d, Convert.ToDouble(betweenTicks.Build(At(15)).Fields["session_top_speed_kph"]));
    var comparison = TopSpeedQuery.Select(result, "Compare this lap's top speed with last lap");
    True(!TopSpeedQuery.IsConsistent("This lap is 7.2 km/h lower.", comparison) &&
         !TopSpeedQuery.IsConsistent("這圈尾速比上一圈更低 7.2 公里／小時。", comparison) &&
         !TopSpeedQuery.IsConsistent("This lap is 7.2 mph higher.", comparison),
        "Reversed top-speed comparisons or unsupported units were accepted");
    foreach (var language in new[] { "en", "zh-HK" })
    foreach (var question in new[] { "What is our top speed?", "上一圈最高尾速多少？", "This lap's top speed?", "這圈尾速比上一圈高多少？" })
    {
        var selected = TopSpeedQuery.Select(result, question);
        var answer = LocalTemplateAiProvider.Format(selected, language);
        True(new AiNumberValidator().Validate(answer, AiRequestFactory.CreateAllowedNumbers(selected)).IsValid,
            "A bilingual top-speed fallback used an unauthorized number");
    }
    foreach (var question in new[] { "最高尾速多少", "上一圈最高时速是多少", "What is our top speed?", "Maximum speed this lap?" })
    {
        Equal(EngineerIntent.TopSpeed, new LocalIntentRouter().Detect(question).Intent);
        True(QueryToolScope.ExplicitTools(question).Contains("top_speed"), "Top-speed scope was not recognized");
    }
    foreach (var question in new[] { "前車最高尾速？", "P1 top speed?", "Kemmel straight top speed?" })
        True(AiRequestFactory.CreateAllowedNumbers(TopSpeedQuery.Select(result, question)).Count == 0,
            "An unsupported opponent/location query inherited player speed");
    foreach (var bad in new[] { s with { IsConnected = false }, s with { DataAge = TimeSpan.FromMilliseconds(501) } })
        True(AiRequestFactory.CreateAllowedNumbers(memory.TopSpeeds.Build(bad)).Count == 0,
            "Disconnected/stale telemetry exposed speakable speed numbers");

    // Invalid samples and an impossible one-tick spike cannot overwrite the peak.
    foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, -1, 200, 140 })
    {
        var spike = new TopSpeedTracker();
        spike.Observe(At(0, 60)); spike.Observe(At(1, invalid));
        Equal(216d, Convert.ToDouble(spike.Build(At(1)).Fields["session_top_speed_kph"]));
    }
    Equal(259.2d, Convert.ToDouble(memory.TopSpeeds.Build(At(91)).Fields["session_top_speed_kph"]));
    memory.TopSpeeds.Observe(At(92, 140) with { OnPitRoad = true });
    memory.TopSpeeds.Observe(At(93, 140) with { TrackSurface = 0 });
    memory.TopSpeeds.Observe(At(94, null) with { SpeedMs = null });
    Equal(259.2d, Convert.ToDouble(memory.TopSpeeds.Build(At(94)).Fields["session_top_speed_kph"]));
    var partial = new TopSpeedTracker();
    partial.Observe(At(30)); partial.Observe(At(60));
    True(partial.RecentLaps.Count == 1 && !partial.RecentLaps[0].Complete, "A partial lap was called complete");
    partial.Observe(At(61) with { SessionId = 2 });
    True(partial.RecentLaps.Count == 0, "Session change retained old lap records");
    partial.Observe(At(0) with { SessionId = 2, Timestamp = origin.AddSeconds(10) });
    True(partial.RecentLaps.Count == 0, "Lap reset retained old lap records");
    var bounded = new TopSpeedTracker();
    for (var i = 0; i < 60 * 55; i++) bounded.Observe(At(i));
    Equal(50, bounded.RecentLaps.Count);
    var skipped = new TopSpeedTracker();
    skipped.Observe(At(0)); skipped.Observe(At(120));
    True(skipped.Build(At(120)).Fields["previous_top_speed_kph"] is null,
        "A skipped lap was substituted with an older peak");
    memory.Reset(); Equal(0, memory.TopSpeeds.RecentLaps.Count);

    // Use the application high-frequency entry point, including a peak between 4 Hz polls.
    var strategy = new StrategyEngine();
    var coordinator = new RaceInteractionCoordinator(() => s, strategy: strategy);
    for (var i = 0; i <= 90; i++) coordinator.ObserveHighFrequency(At(i));
    var offline = await coordinator.AnswerDriverQuestionAsync("上一圈最高尾速多少？", s, false, "zh-HK");
    Equal(EngineerIntent.TopSpeed, offline.Decision.Intent);
    True(offline.Answer.Contains("252.0") && !offline.Answer.Contains("259.2"), "Last-lap query answered the session peak");
    var followup = await coordinator.AnswerDriverQuestionAsync("這圈比上圈快多少？", s, false, "zh-HK");
    Equal(EngineerIntent.TopSpeed, followup.Decision.Intent);
    True(followup.Answer.Contains("7.2") && followup.Answer.Contains("尚未完成"), "Top-speed follow-up lost its topic or unfinished scope");
    var provider = new FakeProvider("unused", new(EngineerIntent.TopSpeed, null, [],
        "Last lap's top speed was 252.0 km/h.", .9, "Fake", SelectedTools: ["top_speed"]));
    var orchestrator = new RaceEngineerOrchestrator(strategy, new(), provider, () => s, () => s.Timestamp);
    var reply = await orchestrator.AskAsync("What was our top speed last lap?", s, true, "en");
    True(reply.Answer.Contains("252.0") && reply.ModelFailure is null, "Model top-speed answer was rejected");
    True(provider.PlanCallCount == 1 && provider.LastPlanRequest!.AllowedIntents.Contains("TopSpeed"),
        "Top speed added a second model call or was missing from the contract");
    True(provider.LastPlanRequest!.AvailableTools["top_speed"].Fields["session_top_speed_kph"] is null,
        "A last-lap request sent an unrelated session peak");
    var wrong = new FakeProvider("unused", new(EngineerIntent.TopSpeed, null, [],
        "Top speed was 999.0 km/h.", .9, "Fake", SelectedTools: ["top_speed"]));
    var rejected = await new RaceEngineerOrchestrator(strategy, new(), wrong, () => s, () => s.Timestamp)
        .AskAsync("What was our top speed last lap?", s, true, "en");
    True(!rejected.Answer.Contains("999") && rejected.ModelFailure is not null, "Invented speed reached the answer");
    Console.WriteLine($"TOP SPEED | {offline.Answer} | {reply.Answer}");
}

static Task TestRaceIntelligenceStore()
{
    var store = new RaceIntelligenceStore();
    var at = DateTimeOffset.UtcNow;
    RaceSnapshot S(int lap, double distance, bool pit, int driver, string name, double lastLap, double fuel) => new()
    {
        Timestamp = at.AddSeconds((lap - 1) * 120 + distance * 100),
        IsConnected = true,
        SessionId = 70,
        SubSessionId = 71,
        SessionName = "Race",
        SessionType = "Race",
        TrackCode = "test",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        PlayerTeamId = 741,
        PlayerTeamName = "Test Team",
        ActiveDriverUserId = driver,
        ActiveDriverName = name,
        Lap = lap,
        LapDistance = distance,
        LastLapSeconds = lastLap,
        FuelLiters = fuel,
        OnPitRoad = pit,
        TrackSurface = 3,
        CurrentTireCompoundType = "Dry",
        Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
    };

    store.Observe(S(1, .1, false, 10001, "Driver A", 95, 50));
    store.Observe(S(2, .1, false, 10001, "Driver A", 95, 47));
    store.Observe(S(2, .8, true, 10001, "Driver A", 95, 47));
    store.Observe(S(2, .9, true, 10002, "Driver B", 95, 70));
    store.Observe(S(2, .95, false, 10002, "Driver B", 95, 70));
    store.Observe(S(3, .1, false, 10002, "Driver B", 97, 67));
    store.Observe(S(4, .1, false, 10002, "Driver B", 95.5, 64));

    var diagnostics = store.Diagnostics();
    Equal(1, store.DriverChanges.Count);
    Equal(10001, store.DriverChanges[0].PreviousDriverUserId);
    Equal(10002, store.DriverChanges[0].NewDriverUserId);
    True(store.CompletedStints(0).Count >= 1, "Pit entry did not close the car stint");
    True(store.PlayerStintStartConfirmedFromPitExit, "Pit exit did not confirm the new stint");
    True(diagnostics.PlayerPaceSamples <= RaceIntelligenceStore.MaxRecentLapsPerCar,
        "Player pace history exceeded its bound");
    True(store.RecentLaps(0).Count <= RaceIntelligenceStore.MaxRecentLapsPerCar,
        "Recent lap history exceeded its bound");

    var weatherStore = new RaceIntelligenceStore();
    for (var sample = 0; sample < 100; sample++)
        weatherStore.Observe(S(10, sample / 100d, false, 10002, "Driver B", 96, 60));
    Equal(RaceIntelligenceStore.MaxWeatherSamples, weatherStore.WeatherHistory.Count);

    var predictionStore = new RaceIntelligenceStore();
    RaceSnapshot? latest = null;
    for (var lap = 1; lap <= 21; lap++)
    {
        for (var sample = 0; sample < 20; sample++)
        {
            var distance = sample / 20d;
            latest = S(lap, distance, false, 10002, "Driver B", 96, 70 - lap) with
            {
                ClassPosition = 3,
                Opponents = [new(7, 4, 4, lap, distance, -Math.Max(.5, 8 - lap * .2),
                    95.7, false, "GT3", 10, "07", "Rival", 0, 0, 0, "Dry", 3,
                    70001, 700, "Rival Team")]
            };
            predictionStore.Observe(latest);
        }
    }
    var estimate = predictionStore.PredictAdjacent(latest!, false);
    Equal(5, estimate.ShortWindowSamples);
    Equal(15, estimate.MediumWindowSamples);
    True(estimate.TrendPersistenceLaps >= 3, "Persistent gap trend was not retained");
    True(Math.Abs(estimate.OpponentGainSecondsPerLap!.Value - .3) < .001,
        "Lap-pace contribution changed during prediction extraction");
    True(Math.Abs(estimate.GapTrendSecondsPerLap!.Value - .2) < .001,
        "Theil-Sen gap trend changed during history consolidation");
    True(Math.Abs(estimate.PredictedGapNextLapSeconds!.Value - 3.565) < .001,
        "The 65/35 gap-and-pace prediction blend changed during consolidation");
    return Task.CompletedTask;
}

static Task TestPredictionLapExclusions()
{
    var origin = DateTimeOffset.UtcNow;
    var tick = 0;
    RaceSnapshot At(int lap, double distance, int flags = 0, bool pit = false, int surface = 3) => new()
    {
        Timestamp = origin.AddMilliseconds(++tick * 100),
        IsConnected = true,
        SessionId = 270,
        SubSessionId = 271,
        SessionName = "Prediction validity race",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackCode = "validity-test",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Lap = lap,
        LapDistance = distance,
        LastLapSeconds = 100,
        FuelLiters = 50 - lap,
        OnPitRoad = pit,
        TrackSurface = surface,
        SessionFlags = flags,
        Opponents = [new(7, 2, 2, lap, distance, 3, 99.5, pit,
            "GT3", 10, "07", "Validity Rival", 0, 0, null, "Dry", surface,
            70007, 707, "Validity Team")],
        Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
    };

    var partial = new RaceIntelligenceStore();
    partial.Observe(At(1, .4));
    partial.Observe(At(2, .1));
    var partialLap = partial.RecentLaps(0).Single();
    True(!partialLap.Valid && partialLap.InvalidatingIssues.HasFlag(LapValidityIssue.PartialObservation),
        "A first lap observed only from mid-lap was accepted by the predictor history");

    var reappearance = new RaceIntelligenceStore();
    reappearance.Observe(At(5, 0));
    reappearance.Observe(At(5, .3) with { Opponents = [] });
    reappearance.Observe(At(5, .6));
    reappearance.Observe(At(6, .01));
    var reappearedLap = reappearance.RecentLaps(7).Single();
    True(!reappearedLap.Valid && reappearedLap.InvalidatingIssues.HasFlag(LapValidityIssue.PartialObservation),
        "An opponent lap with a telemetry disappearance was accepted by the predictor history");

    var yellow = new RaceIntelligenceStore();
    for (var sample = 0; sample < 30; sample++)
        yellow.Observe(At(10, sample / 30d, sample == 12 ? RaceSessionFlagRules.Yellow : 0));
    yellow.Observe(At(11, .01));
    var yellowLap = yellow.RecentLaps(0).Single();
    True(!yellowLap.Valid && yellowLap.InvalidatingIssues.HasFlag(LapValidityIssue.YellowOrCaution),
        "A lap touched by yellow was accepted by the pace history");
    var yellowGap = yellow.RecentGapLaps(7).Single();
    True(!yellowGap.Reliable && yellowGap.Contaminated &&
         yellowGap.InvalidatingIssues.HasFlag(LapValidityIssue.YellowOrCaution),
        "A lap touched by yellow was accepted by the gap-trend history");
    var yellowLive = At(11, .2, RaceSessionFlagRules.Caution);
    yellow.Observe(yellowLive);
    Equal("race_neutralized", yellow.PredictAdjacent(yellowLive, true).Status);

    var pitCycle = new RaceIntelligenceStore();
    for (var sample = 0; sample < 16; sample++) pitCycle.Observe(At(20, sample / 20d));
    pitCycle.Observe(At(20, .82, pit: true, surface: 1));
    pitCycle.Observe(At(21, .02, pit: true, surface: 1));
    pitCycle.Observe(At(21, .35, pit: false, surface: 3));
    pitCycle.Observe(At(22, .01));
    for (var sample = 1; sample < 20; sample++) pitCycle.Observe(At(22, sample / 20d));
    pitCycle.Observe(At(23, .01));
    var pitLaps = pitCycle.RecentLaps(0).ToDictionary(lap => lap.Lap);
    True(!pitLaps[20].Valid && pitLaps[20].InvalidatingIssues.HasFlag(LapValidityIssue.PitEntry),
        "The in-lap was accepted by the pace history");
    True(!pitLaps[21].Valid && pitLaps[21].InvalidatingIssues.HasFlag(LapValidityIssue.PitExit),
        "The out-lap was accepted by the pace history");
    True(pitLaps[22].Valid, "The first complete clean lap after the out-lap was not restored");
    True(pitCycle.RecentGapLaps(7).Where(lap => lap.Lap is 20 or 21).All(lap => !lap.Reliable),
        "Pit transition laps leaked into the gap-trend history");

    var trackEntry = new RaceIntelligenceStore();
    trackEntry.Observe(At(30, .4, surface: -1));
    trackEntry.Observe(At(30, .55, surface: 3));
    trackEntry.Observe(At(31, .01));
    trackEntry.Observe(At(32, .01));
    var entryLaps = trackEntry.RecentLaps(0).ToDictionary(lap => lap.Lap);
    True(!entryLaps[30].Valid && entryLaps[30].InvalidatingIssues.HasFlag(LapValidityIssue.TrackEntry),
        "A partial track-entry lap was accepted by the pace history");
    True(entryLaps[31].Valid, "A complete lap following track entry was not restored");
    return Task.CompletedTask;
}

static Task TestLapGapSummary()
{
    var store = new RaceIntelligenceStore();
    var at = DateTimeOffset.UtcNow;

    RaceSnapshot At(int opponentLap, double distance, double gap, bool onPitRoad = false) => new()
    {
        Timestamp = at.AddSeconds((opponentLap - 1) * 100 + distance * 95),
        IsConnected = true,
        SessionId = 170,
        SubSessionId = 171,
        SessionName = "Gap summary race",
        SessionType = "Race",
        TrackCode = "gap-test",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Lap = opponentLap,
        LapDistance = distance,
        LastLapSeconds = 95,
        FuelLiters = 40,
        TrackSurface = 3,
        Opponents =
        [
            new(7, 2, 2, opponentLap, distance, gap, 95, onPitRoad,
                "GT3", 10, "07", "Gap Rival", 0, 0, 0, "Dry", 3,
                70007, 707, "Gap Team")
        ],
        Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
    };

    for (var sample = 0; sample < 50; sample++)
    {
        var distance = sample / 50d;
        store.Observe(At(1, distance, 4 - distance * 2));
    }
    store.Observe(At(2, .01, 1.98));

    var summary = store.RecentGapLaps(7).Single();
    Equal(1, summary.Lap);
    True(Math.Abs(summary.StartGapSeconds - 4) < .001, "Gap summary start was not retained");
    True(Math.Abs(summary.EndGapSeconds - 2.04) < .001, "Gap summary end was not retained");
    True(Math.Abs(summary.NetClosingSeconds - 1.96) < .001,
        "Positive closing amount was calculated incorrectly");
    Equal(50, summary.ValidSamples);
    True(summary.TrackCoverage >= .97, "Gap summary did not preserve full-lap coverage");
    Equal(RelativeCarPosition.Ahead, summary.StartRelation);
    Equal(RelativeCarPosition.Ahead, summary.EndRelation);
    Equal(0, summary.StartLapDifference);
    Equal(0, summary.EndLapDifference);
    True(summary.Reliable && summary.Confidence >= .95, "A clean full-lap gap summary was not reliable");
    True(!summary.PassedDuringLap && !summary.Contaminated,
        "A clean non-passing lap was incorrectly marked contaminated or as an overtake");

    var lappedStore = new RaceIntelligenceStore();
    RaceSnapshot LappedAt(int lap, double distance, double gap)
    {
        var snapshot = At(lap, distance, gap);
        return snapshot with
        {
            Opponents = [snapshot.Opponents[0] with { LapDifference = 1 }]
        };
    }
    for (var lap = 1; lap <= 3; lap++)
    {
        for (var sample = 0; sample < 20; sample++)
            lappedStore.Observe(LappedAt(lap, sample / 20d, 4 - lap * .2));
    }
    var lappedCurrent = LappedAt(4, .01, 3.4);
    lappedStore.Observe(lappedCurrent);
    var lappedPrediction = lappedStore.PredictAdjacent(lappedCurrent, true);
    Equal(0, lappedPrediction.GapSamples);
    True(lappedStore.RecentGapLaps(7).All(lap =>
            lap.StartLapDifference == 1 && lap.EndLapDifference == 1),
        "Lap difference was not retained for lapped-car prediction filtering");

    var strategy = new StrategyEngine();
    for (var sample = 0; sample < 50; sample++)
    {
        var distance = sample / 50d;
        strategy.Observe(At(1, distance, 4 - distance * 2));
    }
    var current = At(2, .01, 1.98);
    strategy.Observe(current);
    var question = "前車上一圈追近多少？";
    var decision = new LocalIntentRouter().Detect(question);
    Equal(EngineerIntent.RelativePaceAhead, decision.Intent);
    var queryResult = strategy.Execute(decision, current);
    True(queryResult.Fields["lap_gap_reliable"] is true,
        "The relative-pace question did not expose the reliable completed-lap gap summary");
    True(Math.Abs(Convert.ToDouble(queryResult.Fields["lap_net_closing_seconds"]) - 1.96) < .001,
        "The question tool returned the wrong completed-lap closing amount");
    var request = AiRequestFactory.Create(question, decision, queryResult, current, "zh-HK");
    True(request.AllowedNumbers.Any(number => number.Id == "lap_net_closing_seconds"),
        "The verified lap-closing amount was not made available to model wording");
    True(new AiNumberValidator().Validate("前車上一圈追近 1.96 秒。", request.AllowedNumbers).IsValid,
        "A correctly worded model answer using the verified closing amount was rejected");

    var automatic = new SituationReportEngine(strategy).BuildAutomatic(current, "en");
    True(automatic.SelectedItems.Count == 1 && automatic.SelectedItems[0].EventType == "catching_ahead",
        "A reliable strong one-lap closing trend did not trigger the automatic traffic report");
    True(automatic.Answer.Contains("closed 1.96 seconds", StringComparison.Ordinal),
        "The automatic report did not use the locally verified one-lap closing amount");

    var expandingStrategy = new StrategyEngine();
    for (var sample = 0; sample < 50; sample++)
    {
        var distance = sample / 50d;
        expandingStrategy.Observe(At(1, distance, 2 + distance * 1.5));
    }
    var expandingCurrent = At(2, .01, 3.5);
    expandingStrategy.Observe(expandingCurrent);
    var expandingDecision = new LocalIntentRouter().Detect("前車上一圈是不是拉開了？");
    True(expandingDecision.Intent is EngineerIntent.RelativePaceAhead or EngineerIntent.CarAhead,
        "The expanding-gap question did not select an ahead-car tool");
    var expandingResult = expandingStrategy.Execute(expandingDecision, expandingCurrent);
    True(Convert.ToDouble(expandingResult.Fields["lap_net_closing_seconds"]) < -1.45,
        "An expanding gap was not represented as negative closing");
    var expandingAutomatic = new SituationReportEngine(expandingStrategy).BuildAutomatic(expandingCurrent, "en");
    True(expandingAutomatic.SelectedItems.All(item => item.EventType != "catching_ahead"),
        "An expanding gap incorrectly triggered a catching-ahead report");

    var rearStrategy = new StrategyEngine();
    for (var sample = 0; sample < 50; sample++)
    {
        var distance = sample / 50d;
        rearStrategy.Observe(At(1, distance, -4 + distance * 2));
    }
    var rearCurrent = At(2, .01, -1.98);
    rearStrategy.Observe(rearCurrent);
    var rearDecision = new LocalIntentRouter().Detect("後車上一圈追近多少？");
    True(rearDecision.Intent is EngineerIntent.RelativePaceBehind or EngineerIntent.CarBehind,
        "The rear-closing question did not select a behind-car tool");
    var rearResult = rearStrategy.Execute(rearDecision, rearCurrent);
    True(rearResult.Fields["lap_gap_reliable"] is true &&
         Math.Abs(Convert.ToDouble(rearResult.Fields["lap_net_closing_seconds"]) - 1.96) < .001,
        "The rear-car question did not expose its verified closing amount");
    var rearAutomatic = new SituationReportEngine(rearStrategy).BuildAutomatic(rearCurrent, "en");
    True(rearAutomatic.SelectedItems.Count == 1 && rearAutomatic.SelectedItems[0].EventType == "rear_pressure",
        "A reliable rear-car closing lap did not trigger rear-pressure reporting");
    True(rearAutomatic.Answer.Contains("Car behind closed 1.96 seconds", StringComparison.Ordinal),
        "The rear-pressure report did not use the verified closing amount");

    var sparseStrategy = new StrategyEngine();
    for (var sample = 0; sample < 10; sample++)
    {
        var distance = sample / 10d;
        sparseStrategy.Observe(At(1, distance, 4 - distance * 2));
    }
    var sparseCurrent = At(2, .01, 2);
    sparseStrategy.Observe(sparseCurrent);
    var sparseResult = sparseStrategy.Execute(
        new(EngineerIntent.RelativePaceAhead, null, 1, "test"), sparseCurrent);
    True(sparseResult.Fields["lap_gap_reliable"] is false,
        "A ten-sample lap was incorrectly marked reliable");
    var sparseAutomatic = new SituationReportEngine(sparseStrategy).BuildAutomatic(sparseCurrent, "en");
    True(sparseAutomatic.SelectedItems.All(item => item.EventType != "catching_ahead"),
        "A sparse low-confidence lap incorrectly triggered traffic reporting");

    var passingStrategy = new StrategyEngine();
    for (var sample = 0; sample < 25; sample++)
    {
        var distance = (sample + 1) / 26d;
        passingStrategy.Observe(At(1, distance, .8 - distance * 1.7, onPitRoad: sample == 12));
    }
    var passingCurrent = At(2, .01, -.9);
    passingStrategy.Observe(passingCurrent);
    var contaminatedAutomatic = new SituationReportEngine(passingStrategy).BuildAutomatic(passingCurrent, "en");
    True(contaminatedAutomatic.SelectedItems.All(item =>
            item.EventType is not "catching_ahead" and not "rear_pressure"),
        "A passing/pit-road contaminated gap lap incorrectly triggered traffic reporting");

    for (var sample = 0; sample < 25; sample++)
    {
        var distance = (sample + 1) / 26d;
        store.Observe(At(2, distance, .8 - distance * 1.7, onPitRoad: sample == 12));
    }
    store.Observe(At(3, .01, -.9));

    var passing = store.RecentGapLaps(7).Last();
    True(passing.PassedDuringLap, "A signed gap crossing did not record an overtake");
    True(passing.Contaminated && !passing.Reliable,
        "A pit-road affected gap lap was incorrectly accepted as reliable");

    var jumpStrategy = new StrategyEngine();
    for (var sample = 0; sample < 50; sample++)
    {
        var distance = sample / 50d;
        var gap = sample == 25 ? 120 : 4 - distance;
        jumpStrategy.Observe(At(1, distance, gap));
    }
    var jumpCurrent = At(2, .01, 3.02);
    jumpStrategy.Observe(jumpCurrent);
    var jumpResult = jumpStrategy.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), jumpCurrent);
    True(jumpResult.Fields["lap_gap_reliable"] is false &&
         jumpResult.Fields["lap_net_closing_seconds"] is null,
        "A discontinuous historical gap was still exposed as a speakable closing trend");
    var jumpAutomatic = new SituationReportEngine(jumpStrategy).BuildAutomatic(jumpCurrent, "en");
    True(jumpAutomatic.SelectedItems.All(item => item.EventType != "catching_ahead"),
        "A discontinuous historical gap still triggered an automatic traffic report");
    True(store.Diagnostics().RecentGapLapSummaries == 2,
        "Gap summary diagnostics did not count bounded per-lap summaries");
    return Task.CompletedTask;
}

static Task TestPositionIntelligence()
{
    var start = DateTimeOffset.UtcNow;
    static OpponentSnapshot Gt3(int index, int classPosition, double gap, bool pit = false,
        int trackSurface = 3, double lastLap = 100, int? fastRepairsUsed = 0) =>
        new(index, classPosition, classPosition, 10, .5, gap, lastLap, pit,
            "GT3", 10, $"{index:00}", $"GT3 Driver {index}", 0, 0, 0, "Dry", trackSurface)
        { FastRepairsUsed = fastRepairsUsed };

    RaceSnapshot NetSnapshot(DateTimeOffset timestamp, int lap, bool playerPit, bool leaderPit) => new()
    {
        Timestamp = timestamp,
        IsConnected = true,
        IsSimulated = true,
        SessionId = 801,
        SubSessionId = 802,
        SessionName = "Position intelligence race",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackCode = "position-test",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Lap = lap,
        LapDistance = .5,
        LastLapSeconds = 100,
        FuelLiters = 40,
        TrackSurface = 3,
        FastRepairsUsed = 0,
        OnPitRoad = playerPit,
        OverallPosition = 4,
        ClassPosition = 4,
        Opponents =
        [
            Gt3(1, 1, 8, leaderPit) with { Lap = lap },
            Gt3(2, 2, 5) with { Lap = lap },
            Gt3(3, 3, 2) with { Lap = lap },
            Gt3(5, 5, -2) with { Lap = lap }
        ],
        Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
    };

    var netStrategy = new StrategyEngine();
    netStrategy.Observe(NetSnapshot(start, 1, false, false));
    netStrategy.Observe(NetSnapshot(start.AddMinutes(1), 10, true, true));
    netStrategy.Observe(NetSnapshot(start.AddMinutes(2), 11, false, false));
    var netCurrent = NetSnapshot(start.AddMinutes(10), 20, false, false);
    var netIntelligence = netStrategy.AnalyzeRacePosition(netCurrent);
    Equal("estimated", netIntelligence.NetPosition.Status);
    True(netIntelligence.NetPosition.CurrentClassPosition == 4,
        "The current class position was not retained");
    True(netIntelligence.NetPosition.EstimatedNetClassPosition == 2,
        $"The pit-cycle estimate did not resolve to P2: {netIntelligence.NetPosition}");
    Equal(2, netIntelligence.NetPosition.CarsAheadOwingCycle);
    var netReport = new SituationReportEngine(netStrategy).BuildAutomatic(netCurrent, "en");
    True(netReport.SelectedItems.Any(item => item.EventType == "net_class_position"),
        "A reliable two-position pit-cycle correction was not automatically reported");
    True(netReport.Answer.Contains("Estimated net position P2", StringComparison.Ordinal),
        "The net-position report did not state the locally estimated P2");
    var netRequest = AiRequestFactory.CreateSituationReport(netReport, netCurrent, "en", "automatic_report");
    True(new AiNumberValidator().Validate(netReport.Answer, netRequest.AllowedNumbers).IsValid,
        "The verified net-position wording failed number validation");

    var earlyStopStrategy = new StrategyEngine();
    var earlyBase = NetSnapshot(start, 1, false, false);
    earlyStopStrategy.Observe(earlyBase);
    earlyStopStrategy.Observe(earlyBase with
    {
        Timestamp = start.AddSeconds(10),
        Opponents = earlyBase.Opponents.Select(car => car.CarIndex == 5
            ? car with { OnPitRoad = true }
            : car).ToArray()
    });
    earlyStopStrategy.Observe(NetSnapshot(start.AddSeconds(40), 2, false, false));
    var afterEarlyStop = NetSnapshot(start.AddMinutes(3), 4, false, false);
    var earlyEstimate = earlyStopStrategy.AnalyzeRacePosition(afterEarlyStop).NetPosition;
    True(earlyEstimate.Status != "estimated" && earlyEstimate.EstimatedNetClassPosition is null,
        "A lap-one opponent pit visit was incorrectly treated as a completed strategy stop");

    var fastRepairStrategy = new StrategyEngine();
    var repairBase = NetSnapshot(start, 4, false, false);
    fastRepairStrategy.Observe(repairBase);
    fastRepairStrategy.Observe(repairBase with
    {
        Timestamp = start.AddMinutes(1),
        Lap = 5,
        Opponents = repairBase.Opponents.Select(car => car.CarIndex == 5
            ? car with { Lap = 5, OnPitRoad = true, FastRepairsUsed = 0 }
            : car with { Lap = 5 }).ToArray()
    });
    fastRepairStrategy.Observe(repairBase with
    {
        Timestamp = start.AddMinutes(2),
        Lap = 6,
        Opponents = repairBase.Opponents.Select(car => car.CarIndex == 5
            ? car with { Lap = 6, OnPitRoad = false, FastRepairsUsed = 1 }
            : car with { Lap = 6 }).ToArray()
    });
    var afterRepair = repairBase with
    {
        Timestamp = start.AddMinutes(4),
        Lap = 8,
        Opponents = repairBase.Opponents.Select(car => car with { Lap = 8 }).ToArray()
    };
    var repairEstimate = fastRepairStrategy.AnalyzeRacePosition(afterRepair).NetPosition;
    True(repairEstimate.Status != "estimated" && repairEstimate.EstimatedNetClassPosition is null,
        "An opponent Fast Repair visit was incorrectly counted as a strategy pit cycle");

    RaceSnapshot IssueSnapshot(DateTimeOffset timestamp, int leaderPosition, int playerPosition,
        int leaderSurface) => new()
    {
        Timestamp = timestamp,
        IsConnected = true,
        IsSimulated = true,
        SessionId = 811,
        SubSessionId = 812,
        SessionName = "Opponent issue race",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackCode = "issue-test",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Lap = 10,
        LapDistance = .5,
        LastLapSeconds = 100,
        FuelLiters = 40,
        TrackSurface = 3,
        OverallPosition = playerPosition,
        ClassPosition = playerPosition,
        Opponents =
        [
            Gt3(1, leaderPosition, 4, trackSurface: leaderSurface),
            Gt3(2, 1, 8),
            Gt3(3, 2, 6),
            Gt3(5, 5, -2)
        ],
        Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
    };

    var issueStrategy = new StrategyEngine();
    issueStrategy.Observe(IssueSnapshot(start, 1, 4, 3));
    issueStrategy.Observe(IssueSnapshot(start.AddSeconds(.25), 4, 3, 1));
    issueStrategy.Observe(IssueSnapshot(start.AddSeconds(1), 4, 3, 1));
    var issueCurrent = IssueSnapshot(start.AddSeconds(2), 4, 3, 1);
    var issueReport = new SituationReportEngine(issueStrategy, () => issueCurrent.Timestamp)
        .BuildAutomatic(issueCurrent, "en");
    True(issueReport.SelectedItems.Any(item => item.EventType == "opponent_position_loss"),
        "A class leader losing three positions off track did not trigger a cautious issue report");
    True(issueReport.Answer.Contains("Car #01 may have an issue", StringComparison.Ordinal) &&
         issueReport.Answer.Contains("lost 3 positions", StringComparison.Ordinal),
        "The opponent issue report omitted the car identity or verified position loss");
    var issueRequest = AiRequestFactory.CreateSituationReport(issueReport, issueCurrent, "en", "automatic_report");
    True(new AiNumberValidator().Validate(issueReport.Answer, issueRequest.AllowedNumbers).IsValid,
        "The verified opponent-issue wording failed number validation");

    var transientStrategy = new StrategyEngine();
    transientStrategy.Observe(IssueSnapshot(start, 1, 4, 3));
    transientStrategy.Observe(IssueSnapshot(start.AddSeconds(.25), 4, 3, 1));
    var recovered = IssueSnapshot(start.AddSeconds(1), 1, 4, 3);
    transientStrategy.Observe(recovered);
    var transientReport = new SituationReportEngine(transientStrategy, () => recovered.Timestamp)
        .BuildAutomatic(recovered, "en");
    True(transientReport.SelectedItems.All(item => item.EventType != "opponent_position_loss"),
        "A one-frame position jump that recovered was reported as an opponent issue");

    var lineCrossingStrategy = new StrategyEngine();
    var beforeLine = IssueSnapshot(start, 1, 4, 3) with
    {
        Lap = 10,
        LapDistance = .99,
        Opponents = IssueSnapshot(start, 1, 4, 3).Opponents
            .Select(car => car with { Lap = 10, LapDistance = .99 }).ToArray()
    };
    lineCrossingStrategy.Observe(beforeLine);
    var afterLine = IssueSnapshot(start.AddSeconds(.25), 4, 3, 3) with
    {
        Lap = 11,
        LapDistance = .01,
        Opponents = IssueSnapshot(start.AddSeconds(.25), 4, 3, 3).Opponents
            .Select(car => car with { Lap = 11, LapDistance = .01 }).ToArray()
    };
    lineCrossingStrategy.Observe(afterLine);
    var lineStable = afterLine with { Timestamp = start.AddSeconds(2) };
    lineCrossingStrategy.Observe(lineStable);
    var lineReport = new SituationReportEngine(lineCrossingStrategy, () => lineStable.Timestamp)
        .BuildAutomatic(lineStable, "en");
    True(lineReport.SelectedItems.All(item => item.EventType != "opponent_position_loss"),
        "A start-finish timing-order position jump triggered an opponent issue report");

    var startStrategy = new StrategyEngine();
    var firstLap = IssueSnapshot(start, 1, 4, 3) with { Lap = 1 };
    startStrategy.Observe(firstLap);
    startStrategy.Observe((firstLap with { Timestamp = start.AddSeconds(.25) }) with
    {
        Opponents = firstLap.Opponents.Select(car => car.CarIndex == 1
            ? car with { ClassPosition = 4, Position = 4, TrackSurface = 1, Lap = 1 }
            : car with { Lap = 1 }).ToArray()
    });
    var firstLapCurrent = (firstLap with { Timestamp = start.AddSeconds(2) }) with
    {
        Opponents = firstLap.Opponents.Select(car => car.CarIndex == 1
            ? car with { ClassPosition = 4, Position = 4, TrackSurface = 1, Lap = 1 }
            : car with { Lap = 1 }).ToArray()
    };
    var firstLapReport = new SituationReportEngine(startStrategy, () => firstLapCurrent.Timestamp)
        .BuildAutomatic(firstLapCurrent, "en");
    True(firstLapReport.SelectedItems.All(item => item.EventType != "opponent_position_loss"),
        "Normal first-lap position changes triggered an opponent issue report");

    var pitLossStrategy = new StrategyEngine();
    var pitBase = IssueSnapshot(start, 1, 4, 3);
    pitLossStrategy.Observe(pitBase);
    var pitDrop = pitBase with
    {
        Timestamp = start.AddSeconds(.25),
        Opponents = pitBase.Opponents.Select(car => car.CarIndex == 1
            ? car with { ClassPosition = 4, Position = 4, OnPitRoad = true, TrackSurface = 1 }
            : car).ToArray()
    };
    pitLossStrategy.Observe(pitDrop);
    var pitLossReport = new SituationReportEngine(pitLossStrategy, () => pitDrop.Timestamp)
        .BuildAutomatic(pitDrop, "en");
    True(pitLossReport.SelectedItems.All(item => item.EventType != "opponent_position_loss"),
        "A pit-entry position loss triggered an opponent issue report");

    var reconnectStrategy = new StrategyEngine();
    reconnectStrategy.Observe(IssueSnapshot(start, 1, 4, 3));
    var reconnectDrop = IssueSnapshot(start.AddSeconds(5), 4, 3, 1);
    reconnectStrategy.Observe(reconnectDrop);
    reconnectStrategy.Observe(IssueSnapshot(start.AddSeconds(7), 4, 3, 1));
    var reconnectReport = new SituationReportEngine(reconnectStrategy, () => start.AddSeconds(7))
        .BuildAutomatic(IssueSnapshot(start.AddSeconds(7), 4, 3, 1), "en");
    True(reconnectReport.SelectedItems.All(item => item.EventType != "opponent_position_loss"),
        "A car returning after a telemetry gap triggered an opponent issue report");

    var duplicateClock = issueCurrent.Timestamp;
    var duplicateReports = new SituationReportEngine(issueStrategy, () => duplicateClock);
    var firstConfirmed = duplicateReports.BuildAutomatic(issueCurrent, "en");
    True(firstConfirmed.SelectedItems.Any(item => item.EventType == "opponent_position_loss"),
        "The confirmed issue was not available to the duplicate-suppression test");
    var recoveredLeader = IssueSnapshot(start.AddSeconds(65), 1, 4, 3);
    issueStrategy.Observe(recoveredLeader);
    issueStrategy.Observe(IssueSnapshot(start.AddSeconds(66), 1, 4, 3));
    issueStrategy.Observe(IssueSnapshot(start.AddSeconds(67), 3, 4, 1));
    var repeatedIssue = IssueSnapshot(start.AddSeconds(69), 3, 4, 1);
    issueStrategy.Observe(repeatedIssue);
    duplicateClock = repeatedIssue.Timestamp;
    var suppressedDuplicate = duplicateReports.BuildAutomatic(repeatedIssue, "en");
    True(suppressedDuplicate.SelectedItems.All(item => item.EventType != "opponent_position_loss"),
        "The same car repeated an equal-severity position-loss report after the shared cooldown");

    RaceSnapshot FasterTrafficSnapshot(DateTimeOffset timestamp) => new()
    {
        Timestamp = timestamp,
        IsConnected = true,
        IsSimulated = true,
        SessionId = 821,
        SubSessionId = 822,
        SessionName = "Multiclass traffic race",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackCode = "traffic-test",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        Lap = 20,
        LapDistance = .5,
        LastLapSeconds = 100,
        FuelLiters = 40,
        TrackSurface = 3,
        OverallPosition = 10,
        ClassPosition = 3,
        Opponents =
        [
            Gt3(2, 2, 3),
            Gt3(4, 4, -3),
            new(20, 1, 1, 20, .46, -4, 90, false, "LMP2", 20, "20", "LMP2 Driver 20"),
            new(21, 2, 2, 20, .42, -8, 90.5, false, "LMP2", 20, "21", "LMP2 Driver 21")
        ],
        Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
    };

    var trafficStrategy = new StrategyEngine();
    var trafficCurrent = FasterTrafficSnapshot(start);
    var trafficReportEngine = new SituationReportEngine(trafficStrategy, () => start);
    var trafficReport = trafficReportEngine.BuildAutomatic(trafficCurrent, "en");
    True(trafficReport.SelectedItems.Any(item => item.EventType == "faster_class_traffic"),
        "A two-car faster-class pack due within one lap was not automatically reported");
    True(trafficReport.Answer.Contains("pack of 2 faster-class cars", StringComparison.Ordinal) &&
         trafficReport.Answer.Contains("within 1 lap", StringComparison.Ordinal),
        "The faster-class report omitted the pack size or arrival window");
    var trafficRequest = AiRequestFactory.CreateSituationReport(trafficReport, trafficCurrent, "en", "automatic_report");
    True(new AiNumberValidator().Validate(trafficReport.Answer, trafficRequest.AllowedNumbers).IsValid,
        "The verified faster-class traffic wording failed number validation");
    var repeatedTraffic = trafficReportEngine.BuildAutomatic(
        FasterTrafficSnapshot(start.AddSeconds(10)), "en");
    True(repeatedTraffic.SelectedItems.All(item => item.EventType != "faster_class_traffic"),
        "Unchanged faster-class traffic ignored the automatic-report cooldown");
    return Task.CompletedTask;
}

static Task TestRelativeWind()
{
    static ToolResult Analyze(double windFrom, double heading, double speed = 7, TimeSpan? age = null)
    {
        var snapshot = Snapshot(3, 45, 96.2) with
        {
            SpeedMs = 50,
            YawNorthRad = heading,
            DataAge = age ?? TimeSpan.Zero,
            Weather = new(24, 31, 0, TrackWetnessState.Dry, false, speed, windFrom)
        };
        return new StrategyEngine().Execute(new(EngineerIntent.Wind, null, 1, "test"), snapshot);
    }

    var headwind = Analyze(0, 0);
    Equal("get_relative_wind", headwind.ToolName);
    Equal("headwind", headwind.Fields["relative_wind"]?.ToString() ?? "");
    Equal("strong", headwind.Fields["wind_strength"]?.ToString() ?? "");
    True(AiRequestFactory.CreateAllowedNumbers(headwind).Any(number => number.Id == "wind_speed_ms"),
        "Wind speed must be available to numeric validation");

    Equal("tailwind", Analyze(Math.PI, 0).Fields["relative_wind"]?.ToString() ?? "");
    Equal("crosswind_from_right", Analyze(Math.PI / 2, 0).Fields["relative_wind"]?.ToString() ?? "");
    Equal("crosswind_from_left", Analyze(3 * Math.PI / 2, 0).Fields["relative_wind"]?.ToString() ?? "");
    Equal("weak", Analyze(0, 0, 1.5).Fields["wind_strength"]?.ToString() ?? "");

    var stale = Analyze(0, 0, 7, TimeSpan.FromMilliseconds(501));
    True(stale.Fields["relative_wind"] is null, "Stale telemetry must not produce a relative wind direction");
    True(stale.Warnings.Any(warning => warning.Contains("stale", StringComparison.OrdinalIgnoreCase)),
        "Stale relative wind must explain why it is unavailable");
    return Task.CompletedTask;
}

static Task TestDecisionArchitecture()
{
    var planner = new RequestPlanner();
    var plan = planner.Plan(new(EngineerIntent.CanStayOut, null, .9, "test"));
    Equal(RequestKind.Decision, plan.Kind);
    Equal(TargetReference.CarBehind, plan.Target);
    True(plan.RequiredInputs.Contains("RelativePaceBehind"), "CanStayOut planner omitted relative pace");
    Equal(RequestKind.Query, planner.Plan(new(EngineerIntent.CarBehind, null, .9, "test")).Kind);

    var router = new LocalIntentRouter();
    Equal(EngineerIntent.CanFinish, router.Detect("Can we finish on this fuel?").Intent);
    Equal(EngineerIntent.CanStayOut, router.Detect("Can I stay out one more lap without losing position?").Intent);
    Equal(EngineerIntent.RelativePaceBehind, router.Detect("Should I defend from the car behind?").Intent);
    Equal(EngineerIntent.ShouldPit, router.Detect("Should I pit now?").Intent);
    Equal(EngineerIntent.RelativePaceBehind, router.Detect("Is the car behind catching me?").Intent);

    var engine = new StrategyEngine();
    var start = DateTimeOffset.UtcNow.AddMinutes(-1);
    RaceSnapshot At(int lap, double fuel, double playerLap, double opponentLap, double gap) =>
        Snapshot(lap, fuel, playerLap) with
        {
            Timestamp = start.AddSeconds((lap - 10) * 96),
            SessionId = 41,
            SubSessionId = 42,
            SessionName = "Decision Test",
            SessionType = "Race",
            SessionPhase = "Racing",
            TrackCode = "decision test track",
            PlayerClassId = 10,
            PlayerClassName = "GT3",
            ClassPosition = 3,
            LapsRemaining = 5,
            Opponents = [new OpponentSnapshot(7, 4, 4, lap, .4, gap, opponentLap, false,
                "GT3", 10, "27", "Rival", 0, -.02, null, "Dry", 3)]
        };

    void ObserveLap(int lap, double fuel, double playerLap, double opponentLap, double gap)
    {
        for (var sample = 0; sample < 20; sample++)
        {
            var distance = sample / 20d;
            var observed = At(lap, fuel, playerLap, opponentLap, gap) with
            {
                Timestamp = start.AddSeconds((lap - 10) * 96 + sample * 4),
                LapDistance = distance,
                Opponents = [At(lap, fuel, playerLap, opponentLap, gap).Opponents[0] with { LapDistance = distance }]
            };
            engine.Observe(observed);
        }
    }
    ObserveLap(10, 30, 96.0, 95.6, -5.2);
    ObserveLap(11, 27.5, 96.0, 95.6, -4.8);
    ObserveLap(12, 25.0, 96.1, 95.7, -4.0);
    ObserveLap(13, 22.5, 96.0, 95.6, -2.5);
    var current = At(13, 22.5, 96.0, 95.6, -2.5) with
    {
        Timestamp = start.AddSeconds(3 * 96 + 19 * 4),
        LapDistance = .95,
        Opponents = [At(13, 22.5, 96.0, 95.6, -2.5).Opponents[0] with { LapDistance = .95 }]
    };

    var relative = engine.Execute(new(EngineerIntent.RelativePaceBehind, null, 1, "test"), current);
    Equal("get_relative_pace_behind", relative.ToolName);
    True(Convert.ToInt32(relative.Fields["player_clean_lap_samples"]) >= 3, "Player history was not retained");
    True(Convert.ToDouble(relative.Fields["opponent_gain_seconds_per_lap"]) > .3,
        "Recent opponent pace did not detect the faster car");
    True(Convert.ToDouble(relative.Fields["gap_trend_seconds_per_lap"]) > .5,
        "Gap history did not detect the closing trend");

    var finish = engine.Execute(new(EngineerIntent.CanFinish, null, 1, "test"), current);
    Equal("can_finish", finish.Fields["decision"]?.ToString() ?? "");
    Equal("Decision", finish.Fields["request_kind"]?.ToString() ?? "");
    True(AiRequestFactory.CreateAllowedNumbers(finish).Any(number => number.Id == "fuel_margin_liters"),
        "Decision facts were not added to the numeric allow-list");

    var stayOut = engine.Execute(new(EngineerIntent.CanStayOut, null, 1, "test"), current);
    Equal("stay_out", stayOut.Fields["decision"]?.ToString() ?? "");
    True(((IReadOnlyList<string>)stayOut.Fields["missing_inputs"]!).Count == 0,
        "CanStayOut reported missing inputs despite complete history");

    var retiredDefend = engine.Execute(new(EngineerIntent.ShouldDefend, null, 1, "test"), current);
    Equal("get_relative_pace_behind", retiredDefend.ToolName);
    True(!retiredDefend.Fields.ContainsKey("decision"),
        "The retired defence intent must expose rear-car facts rather than a defensive decision");

    var shouldPit = engine.Execute(new(EngineerIntent.ShouldPit, null, 1, "test"), current);
    Equal("unknown", shouldPit.Fields["decision"]?.ToString() ?? "");
    True(((IReadOnlyList<string>)shouldPit.Fields["missing_inputs"]!).Contains("PitLoss"),
        "ShouldPit did not expose the missing pit-loss benchmark");

    var critical = current with { Timestamp = current.Timestamp.AddSeconds(1), FuelLiters = 2.0 };
    var pitNow = engine.Execute(new(EngineerIntent.ShouldPit, null, 1, "test"), critical);
    Equal("pit_now", pitNow.Fields["decision"]?.ToString() ?? "");

    var missingEngine = new StrategyEngine();
    var missing = missingEngine.Execute(new(EngineerIntent.CanFinish, null, 1, "test"),
        Snapshot(1, 10, 96) with { LapsRemaining = 5 });
    Equal("unknown", missing.Fields["decision"]?.ToString() ?? "");
    True(missing.Confidence < .45, "Missing history produced an overconfident finish decision");

    var stale = engine.Execute(new(EngineerIntent.RelativePaceBehind, null, 1, "test"),
        current with { Timestamp = current.Timestamp.AddSeconds(2), DataAge = TimeSpan.FromSeconds(1) });
    Equal("telemetry_stale", stale.Fields["status"]?.ToString() ?? "");

    var pitHistoryStore = new RaceIntelligenceStore();
    var pitStart = At(20, 20, 96, 95, -4);
    pitHistoryStore.Observe(pitStart);
    pitHistoryStore.Observe(At(21, 18, 96, 95, -4) with
    {
        Opponents = [pitStart.Opponents[0] with { Lap = 21, OnPitRoad = true, LastLapSeconds = 95 }]
    });
    pitHistoryStore.Observe(At(22, 16, 96, 94, -4) with
    {
        Opponents = [pitStart.Opponents[0] with { Lap = 22, OnPitRoad = false, LastLapSeconds = 94 }]
    });
    pitHistoryStore.Observe(At(23, 14, 96, 93, -4) with
    {
        Opponents = [pitStart.Opponents[0] with { Lap = 23, OnPitRoad = false, LastLapSeconds = 93 }]
    });
    pitHistoryStore.Observe(At(24, 12, 96, 93, -4) with
    {
        Opponents = [pitStart.Opponents[0] with { Lap = 24, OnPitRoad = false, LastLapSeconds = 93 }]
    });
    Equal(1, pitHistoryStore.RecentLaps(7).Count(lap => lap.Valid));
    return Task.CompletedTask;
}

static async Task TestDecisionContextAndModelGuard()
{
    var start = DateTimeOffset.UtcNow.AddMinutes(-1);
    RaceSnapshot At(int lap, double fuel, double gap) => Snapshot(lap, fuel, 96) with
    {
        Timestamp = start.AddSeconds((lap - 1) * 96),
        SessionId = 70,
        SubSessionId = 71,
        SessionName = "Decision Context",
        SessionType = "Race",
        TrackCode = "context track",
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        ClassPosition = 3,
        LapsRemaining = 3,
        Opponents = [new OpponentSnapshot(9, 4, 4, lap, .5, gap, 95.5, false,
            "GT3", 10, "99", "Chaser", 0, -.02, null, "Dry", 3)]
    };
    var strategy = new StrategyEngine();
    strategy.Observe(At(1, 20, -4.0));
    strategy.Observe(At(2, 17.5, -3.5));
    strategy.Observe(At(3, 15.0, -3.0));
    var current = At(4, 12.5, -2.5);
    strategy.Observe(current);

    var local = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(),
        new LocalTemplateAiProvider(new LocalIntentRouter()), () => current);
    await local.AskAsync("What's the gap behind?", current, false, "en");
    var followUp = await local.AskAsync("Is he faster?", current, false, "en");
    Equal(EngineerIntent.RelativePaceBehind, followUp.Decision.Intent);
    Equal("get_relative_pace_behind", followUp.ToolResult.ToolName);
    var pronounFollowUp = await local.AskAsync("他是不是開始逼近了？", current, false, "en");
    Equal(EngineerIntent.RelativePaceBehind, pronounFollowUp.Decision.Intent);
    Equal("get_relative_pace_behind", pronounFollowUp.ToolResult.ToolName);
    var huntFollowUp = await local.AskAsync("Is he starting to hunt me down?", current, false, "en");
    Equal(EngineerIntent.RelativePaceBehind, huntFollowUp.Decision.Intent);
    var mixedPaceFollowUp = await local.AskAsync("照這個 pace，他會 catch 到我嗎？", current, false, "en");
    Equal(EngineerIntent.RelativePaceBehind, mixedPaceFollowUp.Decision.Intent);
    Equal("get_relative_pace_behind", mixedPaceFollowUp.ToolResult.ToolName);

    var aheadSnapshot = LiveFuzzySnapshot(42, 28.2, 96.107, 2.9, -2.4) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        DataAge = TimeSpan.Zero
    };
    var aheadStrategy = new StrategyEngine();
    aheadStrategy.Observe(aheadSnapshot);
    var aheadContext = new RaceEngineerOrchestrator(aheadStrategy, new LocalIntentRouter(),
        new LocalTemplateAiProvider(new LocalIntentRouter()), () => aheadSnapshot);
    await aheadContext.AskAsync("前車離我多遠？", aheadSnapshot, false, "en");
    var chineseCatch = await aheadContext.AskAsync("照這個速度，我還追得上他嗎？", aheadSnapshot, false, "en");
    Equal(EngineerIntent.RelativePaceAhead, chineseCatch.Decision.Intent);
    var englishCatch = await aheadContext.AskAsync("At this rate, can I reel him in?", aheadSnapshot, false, "en");
    Equal(EngineerIntent.RelativePaceAhead, englishCatch.Decision.Intent);
    var context = local.BuildVoiceQuery("decision-context", current, "en").ConversationContext ?? [];
    Equal(9, context.Last().TargetCarIndex ?? -1);
    Equal("car_behind", context.Last().TargetReference ?? "");

    var reversedProvider = new FakeProvider("ignored", new AiQueryPlan(
        EngineerIntent.CanFinish, null, [], "No, you cannot finish.", .9, "Fake"));
    var guarded = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), reversedProvider, () => current);
    var reply = await guarded.AskAsync("Can we finish on this fuel?", current, true, "en");
    Equal("can_finish", reply.ToolResult.Fields["decision"]?.ToString() ?? "");
    True(reply.Answer.StartsWith("Yes", StringComparison.OrdinalIgnoreCase),
        "A reversed model decision bypassed the local fallback");
    var reversedPaceProvider = new FakeProvider("ignored", new AiQueryPlan(
        EngineerIntent.RelativePaceBehind, null, [], "The car behind is slower.", .9, "Fake",
        SelectedTools: ["relative_pace_behind"]));
    var paceGuarded = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), reversedPaceProvider, () => current);
    var reversedPace = await paceGuarded.AskAsync("Is the car behind catching me?", current, true, "en");
    True(reversedPace.Answer != "The car behind is slower." &&
         reversedPace.ModelFailure?.Contains("contradicted", StringComparison.OrdinalIgnoreCase) == true,
        "A reversed relative-pace direction bypassed the local fallback");
    True(reply.ModelFailure?.Contains("contradicted", StringComparison.OrdinalIgnoreCase) == true,
        "A reversed model decision was not recorded as rejected");
}

static Task TestCornerComparison()
{
    var catalog = new TrackLandmarkCatalog();
    var map = catalog.Find("spielberg gp", 4283);
    True(map is not null && map.Landmarks.Any(landmark => landmark.Id == "niki_lauda"),
        "Pinned Crew Chief iRacing landmark data did not load");
    Equal(1, map!.Landmarks.Single(landmark => landmark.Id == "niki_lauda").TurnNumber ?? -1);

    var engine = new StrategyEngine();
    var started = DateTimeOffset.UtcNow;
    RaceSnapshot At(double seconds, double playerDistance, double opponentDistance, double gap = 2) => Snapshot(3, 45, 96.2) with
    {
        Timestamp = started.AddSeconds(seconds),
        DataAge = TimeSpan.Zero,
        SessionId = 20,
        SubSessionId = 30,
        SessionName = "Race",
        SessionType = "Race",
        TrackName = "Red Bull Ring",
        TrackCode = "spielberg gp",
        TrackLengthMeters = 4283,
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        LapDistance = playerDistance,
        Opponents = [new(5, 3, 2, 3, opponentDistance, gap, 95.8, false, "GT3", 10, "12", "Other Driver")]
    };

    engine.Observe(At(0, .08, .08));
    engine.Observe(At(1, .10, .095));
    engine.Observe(At(2, .115, .13));
    var final = At(3, .14, .15);
    engine.Observe(final);
    var ahead = engine.Execute(new(EngineerIntent.CornersAhead, null, 1, "test"), final);
    Equal("compare_corners_ahead", ahead.ToolName);
    Equal("available", ahead.Fields["status"]?.ToString() ?? "");
    Equal("Niki Lauda", ahead.Fields["faster_corner_1_name"]?.ToString() ?? "");
    True(Convert.ToDouble(ahead.Fields["faster_corner_1_delta_seconds"]) > .15,
        "Opponent corner advantage was not measured");
    True(AiRequestFactory.CreateAllowedNumbers(ahead).Any(number => number.Id == "faster_corner_1_delta_seconds"),
        "Corner delta must be included in numeric validation");

    engine.UseCornerTurnNumbers = true;
    var numberedAhead = engine.Execute(new(EngineerIntent.CornersAhead, null, 1, "test"), final);
    Equal("turn_number", numberedAhead.Fields["corner_reference_style"]?.ToString() ?? "");
    Equal("Turn 1", numberedAhead.Fields["faster_corner_1_name"]?.ToString() ?? "");
    Equal(1, Convert.ToInt32(numberedAhead.Fields["faster_corner_1_turn_number"]));
    True(AiRequestFactory.CreateAllowedNumbers(numberedAhead).Any(number =>
            number.Id == "faster_corner_1_turn_number" && Math.Abs(number.Value - 1) < .001),
        "A configured Turn number must be included in numeric validation");
    True(LocalTemplateAiProvider.Format(numberedAhead, "en").Contains("Turn 1", StringComparison.Ordinal),
        "Local corner wording did not use the configured Turn number");

    var requestedTurn = engine.Execute(new IntentDecision(EngineerIntent.CornersAhead, null, 1, "test")
        { RequestedCornerNumber = 1 }, final);
    Equal("available", requestedTurn.Fields["status"]?.ToString() ?? "");
    Equal(1, Convert.ToInt32(requestedTurn.Fields["requested_corner_turn_number"]));
    Equal("Turn 1", requestedTurn.Fields["requested_corner_name"]?.ToString() ?? "");
    True(Convert.ToDouble(requestedTurn.Fields["requested_corner_difference_seconds"]) > .15,
        "A specified Turn query did not return that Turn's measured difference");

    var behindSnapshot = final with
    {
        Opponents = [final.Opponents[0] with { GapSeconds = -2 }]
    };
    var behind = engine.Execute(new(EngineerIntent.CornersBehind, null, 1, "test"), behindSnapshot);
    Equal("compare_corners_behind", behind.ToolName);
    Equal("available", behind.Fields["status"]?.ToString() ?? "");

    RaceSnapshot NextLap(double seconds, double playerDistance, double opponentDistance)
    {
        var sample = At(seconds, playerDistance, opponentDistance);
        return sample with
        {
            Lap = 4,
            Opponents = [sample.Opponents[0] with { Lap = 4 }]
        };
    }
    engine.UseCornerTurnNumbers = false;
    var automaticCornerEngine = new SituationReportEngine(engine);
    True(automaticCornerEngine.BuildAutomatic(final, "en").SelectedItems.Count == 0,
        "Automatic corner reporting must establish the current-lap baseline before speaking");
    automaticCornerEngine.BuildAutomatic(NextLap(4, .08, .08), "en");
    automaticCornerEngine.BuildAutomatic(NextLap(5, .10, .095), "en");
    automaticCornerEngine.BuildAutomatic(NextLap(6, .115, .13), "en");
    var automaticCorner = automaticCornerEngine.BuildAutomatic(NextLap(7, .14, .15), "en");
    True(automaticCorner.SelectedItems.Count == 1 && automaticCorner.SelectedItems[0].EventType == "corner_loss_ahead",
        "A strong observed session corner loss did not enter automatic reporting");
    True(automaticCorner.Answer.Contains("Niki Lauda", StringComparison.Ordinal),
        "Automatic corner report omitted the locally mapped landmark");

    var unavailable = new StrategyEngine().Execute(new(EngineerIntent.CornersAhead, null, 1, "test"),
        final with { TrackCode = "not-a-real-layout" });
    Equal("track_landmarks_unavailable", unavailable.Fields["status"]?.ToString() ?? "");

    var offTrackEngine = new StrategyEngine();
    offTrackEngine.Observe(At(0, .08, .08) with { TrackSurface = 3,
        Opponents = [At(0, .08, .08).Opponents[0] with { TrackSurface = 3 }] });
    offTrackEngine.Observe(At(1, .10, .095) with { TrackSurface = 3,
        Opponents = [At(1, .10, .095).Opponents[0] with { TrackSurface = 0 }] });
    offTrackEngine.Observe(At(2, .115, .13) with { TrackSurface = 3,
        Opponents = [At(2, .115, .13).Opponents[0] with { TrackSurface = 3 }] });
    var offTrackFinal = At(3, .14, .15) with { TrackSurface = 3,
        Opponents = [At(3, .14, .15).Opponents[0] with { TrackSurface = 3 }] };
    var rejectedCut = offTrackEngine.Execute(new(EngineerIntent.CornersAhead, null, 1, "test"), offTrackFinal);
    Equal("collecting", rejectedCut.Fields["status"]?.ToString() ?? "");
    return Task.CompletedTask;
}

static Task TestAdjacentTraffic()
{
    var origin = DateTimeOffset.UtcNow;
    var tracker = new AdjacentTrafficTracker();
    ToolResult Tool(int? car) => new("adjacent", new Dictionary<string, object?> { ["car_index"] = car }, [], origin, .9, []);
    var snapshot = Snapshot(5, 40, 96) with { Timestamp = origin, SessionType = "Race", SessionId = 900,
        Opponents = [new(7, 2, 2, 5, .4, 3, 96, false)] };
    tracker.Observe(snapshot, Tool(7), Tool(9));
    True(tracker.Pending(true, origin) is null, "Initial observation must remain silent");
    tracker.Observe(snapshot with { Timestamp = origin.AddSeconds(1) }, Tool(8), Tool(10));
    tracker.Observe(snapshot with { Timestamp = origin.AddSeconds(2) }, Tool(7), Tool(9));
    True(tracker.Pending(true, origin.AddSeconds(2)) is null, "Transient identity changes must not be announced");
    var changed = snapshot with { Timestamp = origin.AddSeconds(3), Opponents = [snapshot.Opponents[0] with { OnPitRoad = true }] };
    tracker.Observe(changed, Tool(8), Tool(10));
    tracker.Observe(changed with { Timestamp = origin.AddSeconds(6) }, Tool(8), Tool(10));
    Equal("pit_entry", tracker.Pending(true, origin.AddSeconds(6))!.Reason);
    True(!tracker.RearComparisonReady(10, origin.AddSeconds(7), 30), "New rear car must complete a new sector");
    True(tracker.RearComparisonReady(10, origin.AddSeconds(40), 30), "New rear sector should become eligible");
    tracker.Acknowledge(true);
    True(tracker.Pending(true, origin.AddSeconds(40)) is null, "An acknowledged transition must not repeat");
    tracker.Observe(changed with { Timestamp = origin.AddSeconds(41), SessionId = 901 }, Tool(11), Tool(12));
    True(tracker.Pending(false, origin.AddSeconds(41)) is null, "A new session must not inherit car changes");
    var clock = origin;
    var reports = new SituationReportEngine(new StrategyEngine(), () => clock);
    var before = snapshot with { SessionPhase = "Racing", PlayerClassName = "GT3", PlayerClassId = 10, ClassPosition = 2,
        Opponents = [new(7, 1, 1, 5, .4, 2, 96, false, "GT3", 10), new(9, 3, 3, 5, .2, -4, 96, false, "GT3", 10)] };
    reports.BuildAutomatic(before);
    var after = before with { Opponents = [before.Opponents[0] with { OnPitRoad = true }, before.Opponents[1],
        new(8, 1, 1, 5, .4, 4.2, 96, false, "GT3", 10)] };
    clock = origin.AddSeconds(1);
    reports.BuildAutomatic(after with { Timestamp = clock });
    clock = origin.AddSeconds(4);
    var announced = reports.BuildAutomatic(after with { Timestamp = clock });
    True(announced.SelectedItems.Any(item => item.EventType == "adjacent_ahead_changed" &&
        item.Facts["change_reason"]?.ToString() == "pit_entry"), "Confirmed pit entry must explain the new adjacent car");
    True(announced.Answer.Contains("4.2"), "The transition must use the latest gap");
    clock = origin.AddSeconds(65);
    True(reports.BuildAutomatic(after with { Timestamp = clock }).SelectedItems.All(item => item.EventType != "adjacent_ahead_changed"),
        "An unchanged adjacent identity must stay silent after cooldown");
    return Task.CompletedTask;
}

static Task TestAutomaticRearSectorReport()
{
    var origin = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);
    const double playerLapSeconds = 96;
    const double rearLapSeconds = 95.2;
    const double initialRearDelaySeconds = 8;

    static (int Lap, double Distance) Position(double progress)
    {
        var lap = (int)Math.Floor(progress);
        return (lap, progress - lap);
    }

    RaceSnapshot At(int elapsedSeconds, int flags = 0)
    {
        var player = Position(2 + elapsedSeconds / playerLapSeconds);
        var rear = Position(2 + (elapsedSeconds - initialRearDelaySeconds) / rearLapSeconds);
        var progressDifference = (player.Lap + player.Distance) - (rear.Lap + rear.Distance);
        var gap = -progressDifference * playerLapSeconds;
        return new RaceSnapshot
        {
            Timestamp = origin.AddSeconds(elapsedSeconds),
            DataAge = TimeSpan.Zero,
            IsConnected = true,
            SessionId = 810,
            SubSessionId = 811,
            SessionName = "Sector auto race",
            SessionType = "Race",
            SessionPhase = "Racing",
            TrackName = "Sector Test",
            TrackCode = "sector-test",
            SectorStartPercentages = [0, 1d / 3, 2d / 3],
            PlayerCarIndex = 0,
            PlayerClassId = 10,
            PlayerClassName = "GT3",
            ClassPosition = 4,
            Lap = player.Lap,
            LapDistance = player.Distance,
            LastLapSeconds = playerLapSeconds,
            TrackSurface = 3,
            SessionFlags = flags,
            Opponents =
            [
                new(7, 5, 5, rear.Lap, rear.Distance, gap, rearLapSeconds, false,
                    "GT3", 10, "77", "Closing Driver", TrackSurface: 3)
            ],
            Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
        };
    }

    var strategy = new StrategyEngine();
    for (var second = 0; second <= 357; second++) strategy.Observe(At(second));
    var final = At(357);
    var sector = strategy.CompareLatestSectorBehind(final);
    Equal("available", sector.Status);
    var followUpResult = strategy.Execute(new(EngineerIntent.CornersBehind, null, 1, "test"), final);
    Equal("official_sector_fallback", followUpResult.Fields["status"]?.ToString() ?? "");
    var followUpAnswer = LocalTemplateAiProvider.Format(followUpResult, "en");
    True(followUpAnswer.Contains("Sector") && followUpAnswer.Contains("can't pinpoint"), "Sector fallback invented a corner diagnosis");
    True(new AiNumberValidator().Validate(followUpAnswer, AiRequestFactory.CreateAllowedNumbers(followUpResult)).IsValid,
        "Sector fallback numbers are not allow-listed");
    var yellowFollowUp = strategy.Execute(new(EngineerIntent.CornersBehind, null, 1, "test"), final with { SessionFlags = 8 });
    True(!yellowFollowUp.Fields.ContainsKey("sector_gain_seconds"), "Yellow sector data leaked into a follow-up");
    var staleFollowUp = strategy.Execute(new(EngineerIntent.CornersBehind, null, 1, "test"), final with { DataAge = TimeSpan.FromSeconds(1) });
    True(!staleFollowUp.Fields.ContainsKey("sector_gain_seconds"), "Stale sector data leaked into a follow-up");
    True(sector.OpponentGainSeconds is >= .25,
        "The official-sector recorder did not measure the faster rear car's gain");
    True(sector.RecentGainSectorCount >= 2 && sector.RecentCombinedGainSeconds is >= .6,
        "The rear-car pressure did not contain two consecutive normalized sector gains");
    True(sector.LatestGainThresholdSeconds is >= .15 && sector.LatestGainRatio is > .005,
        "The latest sector gain was not normalized against sector duration");
    var reportClock = final.Timestamp;
    var reportEngine = new SituationReportEngine(strategy, () => reportClock);
    var report = reportEngine.BuildAutomatic(final, "en");
    True(report.SelectedItems.Count == 1 && report.SelectedItems[0].EventType == "sector_loss_behind",
        "A rapidly approaching rear car's fresh official-sector gain did not enter automatic reporting");
    True(report.Answer.Contains("Sector", StringComparison.Ordinal) &&
         report.Answer.Contains("consecutive", StringComparison.OrdinalIgnoreCase),
        "The rear-sector radio message did not explain the timing segment and approach state");
    True(report.Answer.Contains("the car behind", StringComparison.OrdinalIgnoreCase) &&
         !report.Answer.Contains("#77", StringComparison.Ordinal),
        "The rear-sector radio message exposed a car number instead of using the stable rear-car reference");
    True(AiRequestFactory.CreateAllowedNumbers(new ToolResult("sector_test", report.SelectedItems[0].Facts,
            [], final.Timestamp, .9, [])).Any(number => number.Id == "sector_gain_seconds"),
        "The automatic sector gain was not available to numeric validation");

    var alongside = final with
    {
        Opponents = [final.Opponents[0] with { GapSeconds = -.1 }]
    };
    var alongsideReport = new SituationReportEngine(strategy, () => alongside.Timestamp)
        .BuildAutomatic(alongside, "en");
    True(alongsideReport.SelectedItems.All(item => item.EventType != "sector_loss_behind"),
        "An effectively alongside car triggered a stale rear-sector timing message");

    var distant = final with
    {
        Opponents = [final.Opponents[0] with { GapSeconds = -7 }]
    };
    var distantReport = new SituationReportEngine(strategy, () => distant.Timestamp)
        .BuildAutomatic(distant, "en");
    True(distantReport.SelectedItems.All(item => item.EventType != "sector_loss_behind"),
        "A distant rear car triggered the rapid-approach sector report");

    // Recorded start/finish gap spike: it must not erase the same car's threat history.
    reportClock = final.Timestamp.AddSeconds(1);
    var spike = At(358);
    reportEngine.BuildAutomatic(spike with { Opponents = [spike.Opponents[0] with { GapSeconds = -27 }] }, "en");
    for (var second = 359; second <= 422; second++) strategy.Observe(At(second));
    var later = At(422);
    reportClock = later.Timestamp;
    var unchangedPressure = reportEngine.BuildAutomatic(later, "en");
    True(unchangedPressure.SelectedItems.All(item => item.EventType != "sector_loss_behind"),
        "The same rear-pressure episode repeated only because a new sector completed");

    var escalated = later with
    {
        Opponents = [later.Opponents[0] with { GapSeconds = -2.5 }]
    };
    var escalatedPressure = reportEngine.BuildAutomatic(escalated, "en");
    True(escalatedPressure.SelectedItems.Any(item => item.EventType == "sector_loss_behind"),
        "A material rear-pressure escalation did not become reportable");

    static (int Lap, double Distance) PatternedRearPosition(double elapsedSeconds)
    {
        if (elapsedSeconds < 0) return Position(2 + elapsedSeconds / 96);
        var lapOffset = (int)Math.Floor(elapsedSeconds / 96);
        var withinLap = elapsedSeconds - lapOffset * 96;
        var distance = withinLap switch
        {
            < 31.6 => withinLap / 31.6 / 3,
            < 63.8 => 1d / 3 + (withinLap - 31.6) / 32.2 / 3,
            _ => 2d / 3 + (withinLap - 63.8) / 32.2 / 3
        };
        return (2 + lapOffset, distance);
    }

    RaceSnapshot RepeatedSectorAt(int elapsedSeconds)
    {
        var player = Position(2 + elapsedSeconds / 96d);
        var rear = PatternedRearPosition(elapsedSeconds - 4);
        return new RaceSnapshot
        {
            Timestamp = origin.AddHours(1).AddSeconds(elapsedSeconds),
            DataAge = TimeSpan.Zero,
            IsConnected = true,
            SessionId = 812,
            SubSessionId = 813,
            SessionName = "Repeated sector weakness race",
            SessionType = "Race",
            SessionPhase = "Racing",
            TrackName = "Repeated Sector Test",
            TrackCode = "repeated-sector-test",
            SectorStartPercentages = [0, 1d / 3, 2d / 3],
            PlayerCarIndex = 0,
            PlayerClassId = 10,
            PlayerClassName = "GT3",
            ClassPosition = 4,
            Lap = player.Lap,
            LapDistance = player.Distance,
            LastLapSeconds = 96,
            TrackSurface = 3,
            Opponents =
            [
                new(7, 5, 5, rear.Lap, rear.Distance, -4, 96, false,
                    "GT3", 10, "77", "Repeated Sector Driver", TrackSurface: 3)
            ],
            Weather = new(20, 30, 0, TrackWetnessState.Dry, false, 2)
        };
    }

    var repeatedSectorStrategy = new StrategyEngine();
    for (var second = 0; second <= 228; second++) repeatedSectorStrategy.Observe(RepeatedSectorAt(second));
    var repeatedSectorFinal = RepeatedSectorAt(228);
    var repeatedSector = repeatedSectorStrategy.CompareLatestSectorBehind(repeatedSectorFinal);
    True(repeatedSector.RecentGainSectorCount < 2 || repeatedSector.RecentCombinedGainSeconds is < .6,
        "The repeated-sector test accidentally satisfied the consecutive-sector trigger");
    True(repeatedSector.SameSectorGainLapCount >= 2 && repeatedSector.SameSectorMinimumGainSeconds is >= .3,
        "Two consecutive laps of repeatable loss in one sector were not detected");
    var repeatedSectorReport = new SituationReportEngine(repeatedSectorStrategy, () => repeatedSectorFinal.Timestamp)
        .BuildAutomatic(repeatedSectorFinal, "en");
    True(repeatedSectorReport.SelectedItems.Any(item => item.EventType == "sector_loss_behind") &&
         repeatedSectorReport.Answer.Contains("consecutive laps", StringComparison.OrdinalIgnoreCase),
        "The independent same-sector multi-lap pressure path did not trigger");
    var repeatedSectorAllowed = AiRequestFactory.CreateAllowedNumbers(new ToolResult("sector_test",
        repeatedSectorReport.SelectedItems[0].Facts, [], repeatedSectorFinal.Timestamp, .9, []));
    True(repeatedSectorAllowed.Any(number => number.Id == "same_sector_gain_lap_count" && number.Unit == "count") &&
         repeatedSectorAllowed.Any(number => number.Id == "same_sector_minimum_gain_seconds" && number.Unit == "seconds"),
        "The same-sector multi-lap facts were not exposed with validated units");

    var yellowStrategy = new StrategyEngine();
    for (var second = 0; second <= 357; second++)
        yellowStrategy.Observe(At(second, second is >= 335 and <= 345 ? RaceSessionFlagRules.Yellow : 0));
    var yellowSector = yellowStrategy.CompareLatestSectorBehind(final);
    True(yellowSector.CompletedAt is null || final.Timestamp - yellowSector.CompletedAt > TimeSpan.FromSeconds(8),
        "A sector from a yellow-flag lap remained eligible as a fresh timing comparison");
    var yellowReport = new SituationReportEngine(yellowStrategy, () => final.Timestamp).BuildAutomatic(final, "en");
    True(yellowReport.SelectedItems.All(item => item.EventType != "sector_loss_behind"),
        "A yellow-contaminated sector triggered an automatic rear-car timing report");

    var stale = final with { DataAge = TimeSpan.FromSeconds(1) };
    Equal("telemetry_stale", strategy.CompareLatestSectorBehind(stale).Status);
    return Task.CompletedTask;
}

static Task TestTyreSwitchPace()
{
    static RaceSnapshot Make(int lap, string playerTyre, TrackWetnessState wetness, OpponentSnapshot opponent,
        double playerLastLap = 100) => new()
    {
        IsConnected = true, SessionName = "Endurance", SessionType = "Race", SessionPhase = "Racing",
        TrackName = "Spa", TrackConfigName = "Full", PlayerClassId = 10, PlayerClassName = "GT3",
        PlayerCarIndex = 0, Lap = lap, LastLapSeconds = playerLastLap, BestLapSeconds = 95,
        CurrentTireCompoundType = playerTyre, Weather = new(24, 31, wetness >= TrackWetnessState.VeryLightlyWet ? .02 : 0, wetness, true, 2),
        Opponents = [opponent]
    };
    static OpponentSnapshot Car(int lap, bool pit, string tyre, double? lastLap, int classId = 10) =>
        new(5, 2, 2, lap, .5, 1.2, lastLap, pit, "GT3", classId, "5", "Switch Driver", TireCompoundType: tyre);

    var wetEngine = new StrategyEngine();
    var wet1 = Make(10, "Dry", TrackWetnessState.VeryLightlyWet, Car(10, false, "Dry", null));
    var wet2 = Make(10, "Dry", TrackWetnessState.VeryLightlyWet, Car(10, true, "Dry", null));
    var wet3 = Make(10, "Dry", TrackWetnessState.VeryLightlyWet, Car(10, true, "Wet", null));
    var wet4 = Make(11, "Dry", TrackWetnessState.VeryLightlyWet, Car(11, false, "Wet", 120));
    var wet5 = Make(12, "Dry", TrackWetnessState.VeryLightlyWet, Car(12, false, "Wet", 100), 98);
    wetEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), wet1);
    wetEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), wet2);
    var wetEvent = wetEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), wet3);
    Equal("switch_observed_waiting_for_valid_lap", wetEvent.Fields["event_status"]?.ToString() ?? "");
    wetEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), wet4);
    var wetReady = wetEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), wet5);
    Equal("comparison_ready", wetReady.Fields["event_status"]?.ToString() ?? "");
    Equal("dry_to_wet", wetReady.Fields["switch_direction"]?.ToString() ?? "");
    Equal(11, Convert.ToInt32(wetReady.Fields["first_valid_lap_number"]));
    Equal(2d, Convert.ToDouble(wetReady.Fields["candidate_lap_delta_seconds_per_lap"]));
    True(wetReady.Fields["candidate_faster_by_seconds_per_lap"] is null, "A slower switched car must not be called faster");
    var wetAllowed = AiRequestFactory.CreateAllowedNumbers(wetReady);
    Equal("1:40.000", wetAllowed.Single(n => n.Id == "first_valid_lap_seconds").Display);
    True(LocalTemplateAiProvider.Format(AiRequestFactory.ToAiToolResult(wetReady), "en").Contains("slower", StringComparison.OrdinalIgnoreCase),
        "English tyre-switch template should preserve slower comparison");

    var dryEngine = new StrategyEngine();
    var dry1 = Make(20, "Wet", TrackWetnessState.VeryLightlyWet, Car(20, false, "Wet", null));
    var dry2 = Make(20, "Wet", TrackWetnessState.MostlyDry, Car(20, true, "Wet", null));
    var dry3 = Make(20, "Wet", TrackWetnessState.MostlyDry, Car(20, true, "Dry", null));
    var dry4 = Make(21, "Wet", TrackWetnessState.MostlyDry, Car(21, false, "Dry", 120));
    var dry5 = Make(22, "Wet", TrackWetnessState.MostlyDry, Car(22, false, "Dry", 95), 100);
    dryEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), dry1);
    dryEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), dry2);
    dryEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), dry3);
    dryEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), dry4);
    var dryReady = dryEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"), dry5);
    Equal("wet_to_dry", dryReady.Fields["switch_direction"]?.ToString() ?? "");
    Equal("comparison_ready", dryReady.Fields["event_status"]?.ToString() ?? "");
    Equal(5d, Convert.ToDouble(dryReady.Fields["candidate_faster_by_seconds_per_lap"]));
    var report = new SituationReportEngine(dryEngine).Build(dry5, "en");
    True(report.SelectedItems.Any(item => item.EventType == "tyre_switch_pace"),
        "Situation report must surface a new same-class tyre-switch event");

    var multiclassEngine = new StrategyEngine();
    multiclassEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"),
        Make(30, "Wet", TrackWetnessState.MostlyDry, Car(30, false, "Wet", null, 20)));
    multiclassEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"),
        Make(30, "Wet", TrackWetnessState.MostlyDry, Car(30, true, "Wet", null, 20)));
    var ignored = multiclassEngine.Execute(new(EngineerIntent.TyreSwitchPace, null, 1, "test"),
        Make(30, "Wet", TrackWetnessState.MostlyDry, Car(30, true, "Dry", null, 20)));
    Equal("not_observed", ignored.Fields["event_status"]?.ToString() ?? "");
    return Task.CompletedTask;
}

static Task TestEfficiencyCoreSelection()
{
    CpuSetDescriptor[] topology =
    [
        new(10, 0, 0, 1, false, false),
        new(11, 0, 1, 1, false, false),
        new(20, 0, 8, 0, false, false),
        new(21, 0, 9, 0, false, false),
        new(22, 0, 10, 0, true, false)
    ];
    var selected = EfficiencyCoreSelector.Select(topology, isIntelProcessor: true);
    True(selected.Select(set => set.Id).SequenceEqual(new uint[] { 20, 21 }), "Intel E-core selection was incorrect");
    True(EfficiencyCoreSelector.Select(topology, isIntelProcessor: false).Count == 0, "Non-Intel CPU must not be restricted");
    True(EfficiencyCoreSelector.Select(topology[..2], isIntelProcessor: true).Count == 0, "Single-class Intel CPU must not be restricted");
    Equal(20, EfficiencyCoreSelector.RecommendedUnrestrictedThreadCount(20));
    Equal(8, EfficiencyCoreSelector.RecommendedUnrestrictedThreadCount(8));
    Equal(1, EfficiencyCoreSelector.RecommendedUnrestrictedThreadCount(1));
    Equal(64, EfficiencyCoreSelector.RecommendedUnrestrictedThreadCount(128));
    return Task.CompletedTask;
}

static async Task TestOrchestrator()
{
    var router = new LocalIntentRouter(); var engine = SeedEngine();
    var o = new RaceEngineerOrchestrator(engine, router, new LocalTemplateAiProvider(router));
    var reply = await o.AskAsync("目標圈速是多少？", Snapshot(6, 37, 96.4), false);
    True(reply.Answer.Contains("目標圈速"), "Expected local pace response");
    True(!reply.UsedCloudModel, "Offline response must not use cloud");
}

static async Task TestInteractionCoordinator()
{
    var latest = Snapshot(6, 37, 96.4) with
    {
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackName = "Coordinator Test",
        PlayerClassName = "GT3",
        DataAge = TimeSpan.Zero,
        Timestamp = DateTimeOffset.UtcNow
    };
    var coordinator = new RaceInteractionCoordinator(() => latest);
    coordinator.Observe(Snapshot(4, 42.2, 96.3));
    coordinator.Observe(Snapshot(5, 39.6, 96.2));
    coordinator.Observe(latest);
    var reply = await coordinator.AnswerDriverQuestionAsync("fuel status", latest, false, "en");
    Equal("get_fuel_status", reply.ToolResult.ToolName);
    var pttReport = await coordinator.AnswerDriverQuestionAsync("現在什麼情況", latest, false, "en");
    Equal(EngineerIntent.SituationReport, pttReport.Decision.Intent);
    Equal("get_situation_report", pttReport.ToolResult.ToolName);
    True(pttReport.Answer.Length > 0, "PTT situation report returned no answer");
    var finalizedFuelDecision = new IntentDecision(EngineerIntent.FuelStatus, null, .91, "local-semantic");
    var singleResolution = await coordinator.AnswerDriverQuestionAsync(
        "現在什麼情況", latest, false, "en", resolvedDecision: finalizedFuelDecision);
    Equal(EngineerIntent.FuelStatus, singleResolution.Decision.Intent);
    Equal("get_fuel_status", singleResolution.ToolResult.ToolName);
    var report = await coordinator.PrepareSituationReportAsync(
        latest, false, "en", automatic: false, interactionMode: "button_report");
    True(report.Wording.Answer.Length > 0, "Application coordinator returned no report wording");
}

static async Task TestTelemetrySourceIsolation()
{
    var realSnapshot = Snapshot(8, 35, 96.1) with { IsSimulated = false };
    var simulatedSnapshot = Snapshot(99, 99, 199) with { IsSimulated = true };
    var real = new SequenceTelemetrySource([realSnapshot, null], isConnected: true);
    var simulation = new SequenceTelemetrySource([simulatedSnapshot, simulatedSnapshot], isConnected: true);
    await using var source = new AutoTelemetrySource(real, simulation);
    source.SimulationEnabled = true;

    var first = await source.ReadAsync();
    True(first is { IsSimulated: false, Lap: 8 }, "Real telemetry was not preferred");

    real.IsConnectedValue = false;
    var transientFailure = await source.ReadAsync();
    True(transientFailure is null, "A failed real read silently substituted simulated telemetry");
    Equal(0, simulation.ReadCount);

    var unavailableReal = new SequenceTelemetrySource([null], isConnected: false);
    var startupSimulation = new SequenceTelemetrySource([simulatedSnapshot, simulatedSnapshot], isConnected: true);
    await using var demoSource = new AutoTelemetrySource(unavailableReal, startupSimulation);
    True(!demoSource.SimulationEnabled, "Demo must be off at startup");
    True(await demoSource.ReadAsync() is null, "Startup returned simulated data without opt-in");
    Equal(0, startupSimulation.ReadCount);
    demoSource.SimulationEnabled = true;
    var demo = await demoSource.ReadAsync();
    True(demo is { IsSimulated: true }, "Startup simulation fallback is unavailable");
    demoSource.SimulationEnabled = false;
    True(await demoSource.ReadAsync() is null, "Demo returned a snapshot after being turned off");
    Equal(1, startupSimulation.ReadCount);
    True(!source.CanUseSimulation, "Demo was offered after a real session");
    source.SimulationEnabled = true;
    True(await source.ReadAsync() is null, "Enabling Demo after a real session returned simulated data");

    var strategy = new StrategyEngine();
    var demoSession = Snapshot(1, 50, 96.4) with
    {
        IsSimulated = true,
        TrackName = "Demo Track",
        SessionName = "Demo Race",
        SessionType = "Race"
    };
    strategy.Observe(demoSession);
    strategy.Observe(demoSession with { Lap = 2, FuelLiters = 47, LastLapSeconds = 96.2 });

    var emptyTestDrive = Snapshot(0, 83.2, 0) with
    {
        IsSimulated = false,
        TrackName = "Test Drive",
        SessionName = "PRACTICE",
        SessionType = "Practice",
        LastLapSeconds = null,
        BestLapSeconds = null,
        ClassPosition = null,
        OverallPosition = null,
        Opponents = []
    };
    strategy.Observe(emptyTestDrive);
    var resetPace = strategy.Execute(
        new(EngineerIntent.PaceTarget, PaceMode.Race, 1, "test"), emptyTestDrive);
    True(resetPace.Fields["target_lap_seconds"] is null,
        "A real lap-zero Test Drive snapshot retained the startup demo pace target");
    Equal(0, Convert.ToInt32(resetPace.Fields["clean_sample_count"]));
}

static async Task TestRecordedDemo()
{
    var directory = Path.Combine(Path.GetTempPath(), "race-replay-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        var original = Snapshot(5, 31, 96.4) with
        {
            Timestamp = DateTimeOffset.Parse("2026-08-30T14:00:00Z"),
            IsConnected = true, IsSimulated = false, SessionName = "Recorded Race", SessionType = "Race"
        };
        var next = original with { Timestamp = original.Timestamp.AddMilliseconds(250), FuelLiters = 30.9 };
        var last = next with { Timestamp = original.Timestamp.AddSeconds(2), FuelLiters = 30.8 };
        await using (var file = File.Create(Path.Combine(directory, "segment-001-strategy.jsonl.gz")))
        await using (var gzip = new GZipStream(file, CompressionMode.Compress))
        await using (var writer = new StreamWriter(gzip))
            foreach (var frame in new[] { original, next })
                await writer.WriteLineAsync(JsonSerializer.Serialize(frame, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        await using (var file = File.Create(Path.Combine(directory, "segment-002-strategy.jsonl.gz")))
        await using (var gzip = new GZipStream(file, CompressionMode.Compress))
        await using (var writer = new StreamWriter(gzip))
            await writer.WriteLineAsync(JsonSerializer.Serialize(last, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var now = DateTimeOffset.Parse("2026-10-15T12:00:00Z");
        var elapsed = TimeSpan.Zero;
        await using var source = new DemoTelemetrySource(directory, () => elapsed, () => now + elapsed);
        var demo = (await source.ReadAsync())!;
        source.SelectReplay(true);
        var first = (await source.ReadAsync())!;
        Equal(now, first.Timestamp);
        True(original.FuelLiters == first.FuelLiters, "Replay changed the recorded fuel value");
        True(first.IsSimulated, "Replay was mistaken for live telemetry");
        True(first.SessionName != demo.SessionName, "Source switch did not isolate analysis history");
        elapsed = TimeSpan.FromMilliseconds(100);
        var repeated = (await source.ReadAsync())!;
        Equal(first.Timestamp, repeated.Timestamp);
        Equal(TimeSpan.FromMilliseconds(100), repeated.DataAge);
        elapsed = TimeSpan.FromMilliseconds(250);
        True(next.FuelLiters == (await source.ReadAsync())!.FuelLiters, "Replay did not advance at the recorded time");
        elapsed = TimeSpan.FromSeconds(1);
        True((await source.ReadAsync())!.DataAge > TimeSpan.FromMilliseconds(500),
            "A recording gap was hidden by refreshing the previous frame");
        elapsed = TimeSpan.FromSeconds(2);
        True(last.FuelLiters == (await source.ReadAsync())!.FuelLiters, "Replay did not cross the recorded gap");
        elapsed = TimeSpan.FromSeconds(3);
        True((await source.ReadAsync())!.DataAge > TimeSpan.FromMilliseconds(500), "Ended recording did not become stale");
        source.SelectReplay(false);
        True((await source.ReadAsync())!.SessionName != demo.SessionName, "Returning to demo reused the old history session");
        source.SelectReplay(true);
        var restarted = (await source.ReadAsync())!;
        True(original.FuelLiters == restarted.FuelLiters, "Replay did not restart from the first frame");
        True(restarted.SessionName != first.SessionName, "Replay restart reused previous history");
        Equal(TimeSpan.FromSeconds(2), source.Playback.Duration);
        source.Seek(TimeSpan.FromSeconds(2));
        var sought = (await source.ReadAsync())!;
        True(sought.FuelLiters == last.FuelLiters, "Seek did not select the target segment");
        True(sought.SessionName != restarted.SessionName, "Seeking within a session did not reset history identity");
        Equal(TimeSpan.Zero, sought.DataAge);
        source.Seek(TimeSpan.FromMilliseconds(250));
        var backward = (await source.ReadAsync())!;
        True(backward.FuelLiters == next.FuelLiters, "Backward seek did not restore the recorded frame");
        Equal(TimeSpan.Zero, backward.DataAge);
        source.SetPaused(true);
        elapsed += TimeSpan.FromSeconds(5);
        Equal(TimeSpan.FromMilliseconds(250), source.Playback.Position);
        True((await source.ReadAsync())!.DataAge >= TimeSpan.FromSeconds(5), "Pausing refreshed frozen telemetry");
        source.SetPaused(false);
        Equal(TimeSpan.Zero, (await source.ReadAsync())!.DataAge);
        elapsed += TimeSpan.FromMilliseconds(250);
        Equal(TimeSpan.FromMilliseconds(500), source.Playback.Position);
        source.Seek(TimeSpan.FromSeconds(-10));
        Equal(TimeSpan.Zero, source.Playback.Position);
        True((await source.ReadAsync())!.FuelLiters == original.FuelLiters, "Negative seek did not clamp to the start");
        source.Seek(TimeSpan.FromHours(3));
        Equal(source.Playback.Duration, source.Playback.Position);
        await using var missing = new DemoTelemetrySource(Path.Combine(directory, "missing"));
        try { missing.SelectReplay(true); throw new Exception("Missing recordings were accepted"); }
        catch (DirectoryNotFoundException) { }
        True(!missing.ReplayEnabled && await missing.ReadAsync() is not null, "Missing recordings disabled the generated demo");
    }
    finally { Directory.Delete(directory, true); }
}

static async Task TestTyrePresentation()
{
    await using var source = new SimulatedTelemetrySource();
    var generated = (await source.ReadAsync())!;
    var snapshot = generated with
    {
        CurrentTireCompoundType = "Hard", PitTireCompoundType = "Wet",
        AvailableTireCompounds = new Dictionary<int, string> { [0] = "Hard", [1] = "Wet" },
        Opponents = generated.Opponents.Select(car => car with { TireCompoundType = "Hard" }).ToArray()
    };
    var engine = new StrategyEngine();
    var ahead = engine.Execute(new(EngineerIntent.CarAhead, null, 1, "test"), snapshot);
    Equal("Dry", ahead.Fields["tyre_compound_type"]?.ToString() ?? "");
    Equal("Hard", ahead.Fields["tyre_compound_type_raw"]?.ToString() ?? "");
    var answer = LocalTemplateAiProvider.Format(ahead, "en");
    True(answer.Contains("Dry tyres") && !answer.Contains("Hard"), "Local radio leaked the raw compound label");
    var ai = AiRequestFactory.ToAiToolResult(ahead);
    True(!JsonSerializer.Serialize(ai).Contains("Hard"), "Raw tyre label was sent to the wording model");
    var tyres = engine.Execute(new(EngineerIntent.TyreRecommendation, null, 1, "test"), snapshot);
    Equal("Dry", tyres.Fields["current_tyre_compound_type"]?.ToString() ?? "");
    Equal("Wet", tyres.Fields["selected_pit_tyre_compound_type"]?.ToString() ?? "");
    True(((IEnumerable<string?>)tyres.Fields["available_tyre_types"]!).SequenceEqual(["Dry", "Wet"]),
        "Available tyre choices were not normalized for radio");
    True(ClassFieldQueryService.BuildCompactField(snapshot).All(car => car.TyreCompoundType == "Dry"),
        "Class-field queries leaked raw Hard labels");
    True(TyrePresentation.Category("Unknown") is null && TyrePresentation.Category(null) is null,
        "Unknown tyre types were assumed to be dry");
    Equal("Hard", snapshot.CurrentTireCompoundType!);
}

static async Task TestSimulation()
{
    await using var source = new SimulatedTelemetrySource();
    var s = await source.ReadAsync();
    True(s is { IsConnected: true, IsSimulated: true }, "Simulation unavailable");
    Equal(TrackWetnessState.MostlyDry, s!.Weather.TrackWetness ?? TrackWetnessState.Unknown);
    True(s.Weather.Precipitation is > 0, "Simulation must be raining");
    Equal(true, s.Weather.DeclaredWet ?? false);
    Equal(24, s.Opponents.Count);
    True(s.Opponents.Any(opponent => opponent.ClassPosition == 1), "Simulation must include the class leader");
    True(s.Opponents.Any(opponent => opponent.ClassPosition == 12), "Simulation must include class P12");
    Equal("Wet", s.Opponents.First(opponent => opponent.CarIndex == 12).TireCompoundType ?? "");
    var comparison = new StrategyEngine().Execute(
        new(EngineerIntent.TyrePaceComparison, null, 1, "test"), s);
    Equal("compare_tyre_pace", comparison.ToolName);
    Equal("wet", comparison.Fields["comparison_tyre_type"]?.ToString() ?? "");
    True(Convert.ToDouble(comparison.Fields["comparison_faster_by_seconds_per_lap"]) > 0,
        "Demo wet-tyre car should be faster than the player's dry-tyre lap");
    True(comparison.Confidence is > 0 and < .6, "Single-lap demo comparison must remain low confidence");
}

static async Task TestTelemetryCapture()
{
    Equal(60, TelemetryCaptureService.CaptureRateHz);
    True(Math.Abs(TelemetryCaptureService.CaptureInterval.TotalMilliseconds - 16.6666) < .01,
        "Default telemetry capture interval is not 60 Hz");

    var first = Snapshot(1, 50, 96.4) with { Timestamp = DateTimeOffset.UtcNow };
    var second = Snapshot(1, 49.9, 96.4) with { Timestamp = first.Timestamp.AddMilliseconds(16) };
    var observed = new List<RaceSnapshot>();
    await using var capture = new TelemetryCaptureService(
        new SequenceTelemetrySource([first, second], true),
        snapshot => observed.Add(snapshot));

    await capture.CaptureOnceAsync();
    await capture.CaptureOnceAsync();
    Equal(2, observed.Count);
    True(ReferenceEquals(second, capture.Latest), "Capture did not publish the newest immutable snapshot");
    True(capture.LastReadSucceeded, "Successful source read was not exposed");

    await capture.CaptureOnceAsync();
    True(!capture.LastReadSucceeded, "Missing source read was not exposed");
    True(ReferenceEquals(second, capture.Latest), "A missing read erased the last telemetry snapshot");

    var survivingSource = new SequenceTelemetrySource([first, second], true);
    await using var survivingCapture = new TelemetryCaptureService(
        survivingSource,
        _ => throw new InvalidOperationException("recorder failure"));
    await survivingCapture.CaptureOnceAsync();
    await survivingCapture.CaptureOnceAsync();
    Equal(2, survivingSource.ReadCount);
    True(ReferenceEquals(second, survivingCapture.Latest), "Recorder failure stopped telemetry capture");
}

static async Task TestTelemetryRecording()
{
    var root = Path.Combine(Path.GetTempPath(), "race-engineer-recording-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        await using var recorder = new TelemetryRecordingService(root);
        recorder.Start();
        var timestamp = DateTimeOffset.UtcNow;
        recorder.Observe(Snapshot(1, 50, 96.4) with { IsSimulated = true, Timestamp = timestamp });
        var real = Snapshot(2, 48.5, 96.1) with
        {
            Timestamp = timestamp.AddMilliseconds(20),
            TrackName = "Test Track",
            TrackCode = "test_track",
            Brake = .75, BrakeAbsActive = true, SessionFlags = 8,
            SessionType = "Race",
            ActiveDriverName = "Private Driver",
            ActiveDriverUserId = 12345,
            Opponents = [new(7, 1, 1, 2, .42, .4, 95.8, false,
                CarNumber: "7", DriverName: "Private Opponent", DriverUserId: 999)]
        };
        recorder.Observe(real);
        recorder.Observe(real); // The SDK can expose the same unchanged tick more than once.
        recorder.Observe(real with { Timestamp = real.Timestamp.AddMilliseconds(16), LapDistance = .43 });
        await recorder.StopAsync();

        Equal(2L, recorder.PositionFrames);
        Equal(1L, recorder.StrategyFrames);
        Equal(0L, recorder.DroppedFrames);
        var directory = recorder.SessionDirectory ?? throw new Exception("Recorder did not create a session directory");
        var manifestPath = Path.Combine(directory, "manifest.json");
        True(File.Exists(manifestPath), "Recording manifest is missing");
        using (var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath)))
        {
            Equal(TelemetryRecordingService.SchemaVersion,
                manifest.RootElement.GetProperty("schemaVersion").GetString() ?? "");
            Equal(2L, manifest.RootElement.GetProperty("positionFrames").GetInt64());
            Equal(1L, manifest.RootElement.GetProperty("strategyFrames").GetInt64());
        }

        var strategyFile = Directory.GetFiles(directory, "*-strategy.jsonl.gz").Single();
        await using (var positions = File.OpenRead(Directory.GetFiles(directory, "*-positions.jsonl.gz").Single()))
        await using (var decompressed = new GZipStream(positions, CompressionMode.Decompress))
        using (var positionReader = new StreamReader(decompressed))
        {
            var position = JsonSerializer.Deserialize<PositionReplayFrame>((await positionReader.ReadLineAsync())!,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Equal(.75, position.Brake!.Value);
            True(position.BrakeAbsActive == true && position.SessionFlags == 8, "60 Hz recording lost ABS or flag data");
            var merged = MergePositionFrame(real, position);
            Equal(real.Brake!.Value, merged.Brake!.Value);
            Equal(real.BrakeAbsActive!.Value, merged.BrakeAbsActive!.Value);
        }
        await using var compressed = File.OpenRead(strategyFile);
        await using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var json = await reader.ReadLineAsync() ?? throw new Exception("Strategy recording is empty");
        var replaySnapshot = JsonSerializer.Deserialize<RaceSnapshot>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Equal("Test Track", replaySnapshot?.TrackName ?? "");
        Equal(2, replaySnapshot?.Lap ?? -1);
        True(json.Contains("Test Track", StringComparison.Ordinal), "Strategy recording omitted track metadata");
        True(!json.Contains("Private Driver", StringComparison.Ordinal), "Player identity leaked into recording");
        True(!json.Contains("Private Opponent", StringComparison.Ordinal), "Opponent identity leaked into recording");
        True(!json.Contains("12345", StringComparison.Ordinal), "Account identifier leaked into recording");
        True(!json.Contains("rawSessionInfo", StringComparison.OrdinalIgnoreCase) ||
             json.Contains("\"rawSessionInfo\":\"\"", StringComparison.OrdinalIgnoreCase),
            "Raw SessionInfo leaked into recording");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}

static Task TestPttAudioCues()
{
    var cues = Enum.GetValues<PttAudioCue>().Select(PttAudioCueFactory.CreateWave).ToArray();
    foreach (var cue in cues)
    {
        True(cue.Length > 1000, "PTT cue is unexpectedly empty");
        Equal("RIFF", Encoding.ASCII.GetString(cue, 0, 4));
        Equal("WAVE", Encoding.ASCII.GetString(cue, 8, 4));
        Equal("data", Encoding.ASCII.GetString(cue, 36, 4));
    }
    Equal(cues.Length, cues.Select(Convert.ToBase64String).Distinct().Count());
    return Task.CompletedTask;
}

static async Task TestClarificationDialogue()
{
    var now = DateTimeOffset.UtcNow;
    var current = Snapshot(12, 35, 96.2) with { Timestamp = now, DataAge = TimeSpan.Zero, SessionId = 10 };
    var clarification = new AiClarification("Do you mean the car ahead or behind?",
        [new("car ahead", "relative_pace_ahead"), new("car behind", "relative_pace_behind")]);
    var plan = new AiQueryPlan(EngineerIntent.Unknown, null, [], null, .4, "Fake", Clarification: clarification);
    var provider = new FakeProvider("unused", plan);
    var dialogue = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider,
        () => current, () => now);
    var prompt = await dialogue.AskAsync("他比我快多少？", current, true, "en");
    Equal("clarification", prompt.ToolResult.ToolName);
    Equal(clarification.Question, prompt.Answer);
    True(prompt.ToolResult.Fields.Count == 0, "A clarification retained race numbers");
    True(provider.LastPlanRequest!.LocalIntentHint is null, "An unresolved pronoun was locked to one tool");
    var repeated = await dialogue.AskAsync("不知道", current, true, "en");
    Equal(clarification.Question, repeated.Answer);
    Equal(1, provider.PlanCallCount);

    now = now.AddSeconds(2);
    current = current with { Timestamp = now, FuelLiters = 24.5 };
    var resumedProvider = new FakeProvider("unused", new(EngineerIntent.RelativePaceBehind, null, [],
        "Rear-car samples are still being collected.", .8, "Fake", SelectedTools: ["relative_pace_behind"]));
    dialogue.SetProvider(resumedProvider);
    var resumed = await dialogue.AskAsync("後車", current, true, "en");
    Equal(EngineerIntent.RelativePaceBehind, resumed.Decision.Intent);
    Equal(now, resumedProvider.LastPlanRequest!.SnapshotTimestampUtc);
    Equal("relative_pace_behind", resumedProvider.LastPlanRequest.AvailableTools.Keys.Single());
    True(resumedProvider.LastPlanRequest.ConversationContext is null, "A clarification leaked an older PTT topic");

    var gapOptions = new AiClarification("前車還是後車？", [new("前車", "car_ahead"), new("後車", "car_behind")]);
    var gapProvider = new FakeProvider("unused", plan with { Clarification = gapOptions });
    var gapFlow = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), gapProvider,
        () => current, () => now);
    await gapFlow.AskAsync("他離我多遠？", current, true, "zh-HK");
    current = current with { PlayerClassId = 10, PlayerClassName = "GT3",
        Opponents = [new(4, 7, 4, 12, .4, -1.7, 96.5, false, "GT3", 10)] };
    gapFlow.SetProvider(new LocalTemplateAiProvider(new LocalIntentRouter()));
    var freshAnswer = await gapFlow.AskAsync("後車", current, false, "zh-HK");
    Equal(EngineerIntent.CarBehind, freshAnswer.Decision.Intent);
    True(freshAnswer.Answer.Contains("1.7"), "Clarification answer did not use newly observed gap");
    await gapFlow.AskAsync("他離我多遠？", current, false, "zh-HK");
    // A resolved rear-car topic must be reused rather than blindly asking again.
    var contextual = await gapFlow.AskAsync("他呢？", current, false, "zh-HK");
    True(contextual.ToolResult.ToolName != "clarification", "Usable car context was ignored");

    var state = new ClarificationDialogue();
    state.Begin(clarification, current, now);
    True(state.Resolve("後車", current with { SessionId = 11 }, now).Expired, "Session change retained a pending target");
    state.Begin(clarification, current, now);
    True(state.Resolve("后车", current, now.AddSeconds(46)).Expired, "Clarification did not expire");
    state.Begin(clarification, current, now);
    True(state.Resolve("前车", current with { Lap = 15 }, now).Expired, "Lap jump retained clarification");
    state.Begin(clarification, current, now);
    state.Resolve("现在剩多少油", current, now);
    True(state.Resolve("后车", current, now).ToolKey is null, "Topic switch retained clarification");
    state.Begin(clarification, current, now);
    state.Resolve("取消", current, now);
    True(state.Resolve("好的", current, now).ToolKey is null, "Affirmation selected a cancelled tool");

    foreach (var invalid in new[] {
        clarification with { Question = "The car behind is 2.8 seconds away. Which car?" },
        clarification with { Question = "Prepare wet tyres? Say confirm." },
        clarification with { Options = [new("front", "invented_tool"), new("rear", "car_behind")] },
        clarification with { Options = [new("confirm", "relative_pace_ahead"), new("cancel", "relative_pace_behind")] },
        clarification with { Options = [new("front", "car_ahead"), new("rear", "car_ahead")] } })
    {
        var rejected = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(),
            new FakeProvider("unused", plan with { Clarification = invalid }), () => current, () => now);
        var reply = await rejected.AskAsync("他比我快多少？", current, true, "en");
        True(reply.Answer != invalid.Question, "Invalid clarification was spoken");
        True(reply.ToolResult.Fields.Count == 0, "Invalid clarification produced guessed race facts");
        True(reply.ModelFailure is not null, "Invalid clarification had no failure diagnostic");
    }

    var body = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content =
        "{\"intent\":\"Unknown\",\"answer\":null,\"usedCars\":[],\"selectedTools\":[],\"clarification\":{\"question\":\"Ahead or behind?\",\"options\":[{\"label\":\"ahead\",\"toolKey\":\"car_ahead\"},{\"label\":\"behind\",\"toolKey\":\"car_behind\"}]}}" } } } });
    using var http = new HttpClient(new StaticResponseHandler(body));
    var parser = new OpenAiCompatibleProvider(http, new EngineerSettings { Provider = "Poe", Model = "fake", ApiKey = "test" });
    var request = AiRequestFactory.CreateQueryPlan("他離我多遠？", current, "en", new Dictionary<string, AiToolResult>());
    var parsed = await parser.PlanQueryAsync(request);
    Equal(2, parsed.Clarification!.Options.Count);
    True(parsed.ParseWarning is null, "A valid clarification was treated as malformed JSON");
}

static Task TestPitTireCommands()
{
    var now = DateTimeOffset.UtcNow;
    var live = Snapshot(12, 35, 96.2) with
    {
        Timestamp = now,
        DataAge = TimeSpan.Zero,
        IsConnected = true,
        IsSimulated = false,
        CurrentTireCompoundId = 0,
        PitTireCompoundId = 0,
        AvailableTireCompounds = new Dictionary<int, string> { [0] = "Dry", [1] = "Wet" }
    };

    var disabled = new PitTireCommandCoordinator().Handle("幫我準備雨胎", live, false, "zh-HK", now);
    True(disabled.Handled && !disabled.Execute && disabled.Outcome == "disabled", "Disabled command was not rejected");

    var simulated = new PitTireCommandCoordinator().Handle("prepare wet tyres", live with { IsSimulated = true }, true, "en", now);
    True(simulated.Handled && simulated.Outcome == "not_live", "Simulation command was not rejected");

    var coordinator = new PitTireCommandCoordinator();
    var advice = coordinator.Handle("我應該用雨胎嗎？", live, true, "zh-HK", now);
    True(!advice.Handled, "A tyre-advice question was mistaken for an execution command");
    var staged = coordinator.Handle("幫我準備雨胎", live, true, "zh-HK", now);
    True(staged.Handled && !staged.Execute && staged.CompoundId == 1 && staged.Outcome == "awaiting_confirmation",
        "Wet tyre command was not staged safely");
    var confirmed = coordinator.Handle("確認", live, true, "zh-HK", now.AddMilliseconds(100));
    True(confirmed.Execute && confirmed.CompoundId == 1 && confirmed.Outcome == "confirmed",
        "Confirmed wet tyre command did not become executable");

    var dryCoordinator = new PitTireCommandCoordinator();
    var dry = dryCoordinator.Handle("prepare dry tyres", live, true, "en", now);
    Equal(0, dry.CompoundId ?? -1);
    True(dryCoordinator.Handle("confirm", live with { Timestamp = now.AddSeconds(1) }, true, "en", now.AddSeconds(1)).Execute,
        "Confirmed dry tyre command did not become executable");

    foreach (var phrase in new[] { "换干胎", "換乾胎", "换成干胎", "幫我換回乾胎", "换上干胎" })
    {
        var conversational = new PitTireCommandCoordinator();
        var requested = conversational.Handle(phrase, live, true, "zh-HK", now);
        True(requested.Handled && !requested.Execute && requested.CompoundId == 0 &&
            requested.Outcome == "awaiting_confirmation", $"Dry request did not ask for confirmation: {phrase}");
        True(requested.Answer.Contains("要我幫你") && requested.Answer.Contains("下次進站"),
            "Conversational confirmation must explain next-stop preparation");
        var applied = conversational.Handle("好的。", live, true, "zh-HK", now.AddMilliseconds(100));
        True(applied.Execute && applied.CompoundId == 0, "A separate natural confirmation did not apply dry tyres");
    }
    foreach (var phrase in new[] { "换雨胎", "換成雨胎", "switch to wet tyres", "change to dry tires" })
    {
        var conversational = new PitTireCommandCoordinator();
        Equal("awaiting_confirmation", conversational.Handle(phrase, live, true, "en", now).Outcome);
        True(conversational.Handle("yes", live, true, "en", now.AddMilliseconds(100)).Execute,
            "Natural English confirmation was not accepted");
    }
    foreach (var phrase in new[] { "该不该换干胎", "要不要換乾胎？", "我应该准备雨胎吗", "should I switch to dry tyres?",
        "不要换干胎", "別幫我準備雨胎", "don't prepare wet tyres" })
    {
        var conversational = new PitTireCommandCoordinator();
        True(!conversational.Handle(phrase, live, true, "en", now).Handled,
            $"Advice or negation was treated as tyre preparation: {phrase}");
        True(!conversational.Handle("确认", live, true, "en", now).Execute,
            "Advice or negation left an executable command");
    }
    var oneTurn = new PitTireCommandCoordinator();
    True(!oneTurn.Handle("换干胎，确认", live, true, "zh-HK", now).Execute,
        "One utterance bypassed the separate confirmation");
    var cancelledDry = new PitTireCommandCoordinator();
    cancelledDry.Handle("换干胎", live, true, "zh-HK", now);
    Equal("cancelled", cancelledDry.Handle("取消", live, true, "zh-HK", now).Outcome);
    True(!cancelledDry.Handle("好的", live, true, "zh-HK", now).Execute, "Cancelled dry request was applied");
    var freshDry = new PitTireCommandCoordinator();
    freshDry.Handle("换干胎", live, true, "zh-HK", now);
    Equal("stale_telemetry", freshDry.Handle("好的", live, true, "zh-HK", now.AddSeconds(1)).Outcome);
    var expiredDry = new PitTireCommandCoordinator();
    expiredDry.Handle("换干胎", live, true, "zh-HK", now);
    Equal("confirmation_missing", expiredDry.Handle("好的", live, true, "zh-HK", now.AddSeconds(16)).Outcome);

    var ambiguous = new PitTireCommandCoordinator().Handle("幫我準備雨胎和乾胎", live, true, "zh-HK", now);
    Equal("ambiguous_compound", ambiguous.Outcome);
    var expiredCoordinator = new PitTireCommandCoordinator();
    expiredCoordinator.Handle("prepare wet tyres", live, true, "en", now);
    Equal("confirmation_missing", expiredCoordinator.Handle("confirm", live, true, "en", now.AddSeconds(16)).Outcome);

    var stale = new PitTireCommandCoordinator().Handle("prepare wet tyres", live with { Timestamp = now.AddSeconds(-1) }, true, "en", now);
    Equal("stale_telemetry", stale.Outcome);
    Equal("driver_not_in_car", new PitTireCommandCoordinator().Handle("prepare wet tyres", live with { TrackSurface = -1 }, true, "en", now).Outcome);
    var multipleUnknownDry = live with
    {
        CurrentTireCompoundId = null,
        PitTireCompoundId = null,
        AvailableTireCompounds = new Dictionary<int, string> { [3] = "Dry soft", [4] = "Dry hard" }
    };
    Equal("compound_ambiguous", new PitTireCommandCoordinator().Handle("prepare dry tyres", multipleUnknownDry, true, "en", now).Outcome);
    return Task.CompletedTask;
}

static StrategyEngine SeedEngine()
{
    var e = new StrategyEngine();
    e.Observe(Snapshot(1, 50.0, 96.4)); e.Observe(Snapshot(2, 47.4, 96.3)); e.Observe(Snapshot(3, 44.75, 96.2));
    e.Observe(Snapshot(4, 42.15, 96.1)); e.Observe(Snapshot(5, 39.55, 96.25));
    return e;
}

static RaceSnapshot PitPatternSnapshot(int lap, bool onPitRoad)
{
    var opponents = new List<OpponentSnapshot>();
    for (var classPosition = 1; classPosition <= 6; classPosition++)
    {
        var carIndex = classPosition;
        opponents.Add(new(carIndex, classPosition, classPosition, lap, .5,
            classPosition < 3 ? 2.0 : -2.0, 96.0, onPitRoad, "GT3", 10,
            $"{classPosition:00}", $"GT3-{classPosition}", 0, 0, null, "Dry"));
    }
    return Snapshot(lap, 45, 96.4) with
    {
        Timestamp = DateTimeOffset.UtcNow.AddSeconds(lap),
        SessionName = "Pit Pattern Test",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackName = "Test Track",
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        ClassPosition = 3,
        Opponents = opponents
    };
}

static RaceSnapshot Snapshot(int lap, double fuel, double last) => new() { IsConnected = true, Lap = lap, FuelLiters = fuel, LastLapSeconds = last, BestLapSeconds = 95.9, ClassPosition = 3, OverallPosition = 6 };

static int RunAutomaticFuelDemo()
{
    var now = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);
    var strategy = new StrategyEngine();
    RaceSnapshot FuelSnapshot(int lap, double fuel) => Snapshot(lap, fuel, 96.2) with
    {
        Timestamp = now.AddSeconds(lap),
        DataAge = TimeSpan.Zero,
        SessionName = "Fuel Critical Auto Demo",
        SessionType = "Race",
        SessionPhase = "Racing",
        LapsRemaining = 20,
        FuelPercent = fuel / 110d
    };
    foreach (var sample in new[] { (1, 14.0), (2, 11.4), (3, 8.8), (4, 6.2), (5, 3.6) })
        strategy.Observe(FuelSnapshot(sample.Item1, sample.Item2));
    var snapshot = FuelSnapshot(6, 1.4);
    var reports = new SituationReportEngine(strategy, () => now);
    var automatic = reports.BuildAutomatic(snapshot, "zh-HK");
    var f10 = reports.Build(snapshot, "zh-HK");
    Console.WriteLine($"SCENARIO critical_fuel | session={snapshot.SessionType} lap={snapshot.Lap} fuel={snapshot.FuelLiters:0.0}L");
    Console.WriteLine($"AUTO | selected={string.Join(',', automatic.SelectedItems.Select(item => item.EventType))} | {automatic.Answer}");
    Console.WriteLine($"F10  | selected={string.Join(',', f10.SelectedItems.Select(item => item.EventType))} | {f10.Answer}");

    var stableSnapshot = Snapshot(20, 45, 96.2) with
    {
        Timestamp = now,
        DataAge = TimeSpan.Zero,
        SessionName = "Stable Auto Demo",
        SessionType = "Race",
        SessionPhase = "Racing",
        LapsRemaining = 40
    };
    var stableReports = new SituationReportEngine(new StrategyEngine(), () => now);
    var stableAutomatic = stableReports.BuildAutomatic(stableSnapshot, "zh-HK");
    var stableF10 = stableReports.Build(stableSnapshot, "zh-HK");
    Console.WriteLine($"SCENARIO stable | session={stableSnapshot.SessionType} lap={stableSnapshot.Lap} fuel={stableSnapshot.FuelLiters:0.0}L");
    Console.WriteLine($"AUTO | selected={string.Join(',', stableAutomatic.SelectedItems.Select(item => item.EventType))} | {stableAutomatic.Answer}");
    Console.WriteLine($"F10  | selected={string.Join(',', stableF10.SelectedItems.Select(item => item.EventType))} | {stableF10.Answer}");
    return automatic.SelectedItems.Count == 1 && automatic.SelectedItems[0].EventType == "fuel_critical" &&
           f10.SelectedItems.Any(item => item.EventType == "fuel_critical") &&
           stableAutomatic.SelectedItems.Count == 0 ? 0 : 1;
}

static async Task<int> RunLivePoeAutomaticReports(string language)
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var settings = new EngineerSettings
    {
        Provider = "Poe",
        BaseUrl = "https://api.poe.com/v1",
        Model = model,
        ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);

    var now = new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);
    var pitStrategy = new StrategyEngine();
    var pitReports = new SituationReportEngine(pitStrategy, () => now);
    pitStrategy.Observe(PitPatternSnapshot(4, false) with { Timestamp = now });
    foreach (var entryLap in new[] { 5, 25, 45 })
    {
        pitStrategy.Observe(PitPatternSnapshot(entryLap, true) with { Timestamp = now.AddSeconds(entryLap) });
        pitStrategy.Observe(PitPatternSnapshot(entryLap + 1, false) with { Timestamp = now.AddSeconds(entryLap + 1) });
    }
    var pitWindowSnapshot = PitPatternSnapshot(63, false) with { Timestamp = now.AddMinutes(4), DataAge = TimeSpan.Zero };
    var pitWindow = pitReports.BuildAutomatic(pitWindowSnapshot, language);

    var pitEntryStrategy = new StrategyEngine();
    var pitEntryReports = new SituationReportEngine(pitEntryStrategy, () => now);
    var beforeEntry = PitPatternSnapshot(64, false) with { Timestamp = now, DataAge = TimeSpan.Zero };
    pitEntryStrategy.Observe(beforeEntry);
    var pitEntrySnapshot = PitPatternSnapshot(64, true) with { Timestamp = now.AddSeconds(1), DataAge = TimeSpan.Zero };
    pitEntryStrategy.Observe(pitEntrySnapshot);
    var pitEntry = pitEntryReports.BuildAutomatic(pitEntrySnapshot, language);

    RaceSnapshot StartTraffic(double opponentGap, double opponentLap) => Snapshot(2, 45, 96.4) with
    {
        Timestamp = now,
        DataAge = TimeSpan.Zero,
        SessionName = "Automatic Report Live Test",
        SessionType = "Race",
        SessionPhase = "Racing",
        LapsRemaining = 30,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        ClassPosition = 3,
        Opponents = [new(8, opponentGap > 0 ? 2 : 4, opponentGap > 0 ? 2 : 4, 2, .4,
            opponentGap, opponentLap, false, "GT3", 10, opponentGap > 0 ? "02" : "04", "Traffic Demo Driver")]
    };
    var rearSnapshot = StartTraffic(-1.2, 95.5);
    var rearPressure = new SituationReportEngine(new StrategyEngine(), () => now).BuildAutomatic(rearSnapshot, language);
    var aheadSnapshot = StartTraffic(1.2, 97.3);
    var catchingAhead = new SituationReportEngine(new StrategyEngine(), () => now).BuildAutomatic(aheadSnapshot, language);
    var midRearSnapshot = rearSnapshot with
    {
        Lap = 10,
        Opponents = [rearSnapshot.Opponents[0] with { Lap = 10 }]
    };
    var midRaceRearPressure = new SituationReportEngine(new StrategyEngine(), () => now)
        .BuildAutomatic(midRearSnapshot, language);

    static SituationReport AutoEvent(string eventType, string category, string answer,
        IReadOnlyDictionary<string, object?> facts) => new(
        answer,
        "mid_race+rain_transition",
        [new SituationReportItem(eventType, category, 95, .9, 1, answer, facts)],
        [],
        []);
    var isChinese = !language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    var rainStarted = AutoEvent("rain_state", "weather",
        isChinese ? "賽道正在下雨，但目前仍大致乾燥，留意抓地力。" : "Rain is falling, but the track remains mostly dry. Monitor grip.",
        new Dictionary<string, object?>
        {
            ["is_raining_on_track"] = true,
            ["is_wet"] = false,
            ["track_wetness"] = "mostly_dry",
            ["action"] = "monitor_grip"
        });
    var trackTurnedWet = AutoEvent("rain_state", "weather",
        isChinese ? "賽道正在下雨並已轉濕，立即重新評估輪胎選擇。" : "Rain is falling and the track is wet. Review tyre choice now.",
        new Dictionary<string, object?>
        {
            ["is_raining_on_track"] = true,
            ["is_wet"] = true,
            ["track_wetness"] = "very_lightly_wet",
            ["action"] = "review_tyre_choice"
        });
    var tyreCrossover = AutoEvent("tyre_crossover", "weather",
        isChinese ? "同組別雨胎目前每圈約快 1.8 秒。" : "Same-class cars on Wet tyres are about 1.8 seconds faster per lap.",
        new Dictionary<string, object?>
        {
            ["comparison_tyre_type"] = "Wet",
            ["comparison_faster_by_seconds_per_lap"] = 1.8
        });
    var tyreSwitchObserved = AutoEvent("tyre_switch_pace", "weather",
        isChinese ? "05 號車是同組別最先由乾胎換上雨胎的車，換胎發生在第 10 圈，正在等待有效圈速。" : "Car 05 was first in class to switch from Dry to Wet tyres on lap 10; waiting for a valid lap.",
        new Dictionary<string, object?>
        {
            ["first_switch_car_number"] = "05",
            ["switch_direction"] = "dry_to_wet",
            ["switch_lap"] = 10,
            ["from_tyre_type"] = "Dry",
            ["to_tyre_type"] = "Wet",
            ["comparison_available"] = false
        });
    var tyreSwitchCompared = AutoEvent("tyre_switch_pace", "weather",
        isChinese ? "05 號車是同組別最先由乾胎換上雨胎的車，首個有效圈速 1:38.000，比我們的參考圈每圈快 2.0 秒。" : "Car 05 was first in class to switch from Dry to Wet tyres; first valid lap 1:38.000, 2.0 seconds faster than our reference lap.",
        new Dictionary<string, object?>
        {
            ["first_switch_car_number"] = "05",
            ["switch_direction"] = "dry_to_wet",
            ["from_tyre_type"] = "Dry",
            ["to_tyre_type"] = "Wet",
            ["first_valid_lap_seconds"] = 98d,
            ["candidate_lap_delta_seconds_per_lap"] = -2d,
            ["comparison_available"] = true
        });

    var cases = new[]
    {
        (Name: "predicted_pit_window", Expected: "same_class_pit_window", Report: pitWindow, Snapshot: pitWindowSnapshot),
        (Name: "observed_pit_entry", Expected: "same_class_pit_window", Report: pitEntry, Snapshot: pitEntrySnapshot),
        (Name: "rear_pressure", Expected: "rear_pressure", Report: rearPressure, Snapshot: rearSnapshot),
        (Name: "catching_ahead", Expected: "catching_ahead", Report: catchingAhead, Snapshot: aheadSnapshot),
        (Name: "mid_race_rear_pressure", Expected: "rear_pressure", Report: midRaceRearPressure, Snapshot: midRearSnapshot),
        (Name: "rain_started", Expected: "rain_state", Report: rainStarted, Snapshot: rearSnapshot),
        (Name: "track_turned_wet", Expected: "rain_state", Report: trackTurnedWet, Snapshot: rearSnapshot),
        (Name: "tyre_crossover", Expected: "tyre_crossover", Report: tyreCrossover, Snapshot: rearSnapshot),
        (Name: "tyre_switch_observed", Expected: "tyre_switch_pace", Report: tyreSwitchObserved, Snapshot: rearSnapshot),
        (Name: "tyre_switch_compared", Expected: "tyre_switch_pace", Report: tyreSwitchCompared, Snapshot: rearSnapshot)
    };

    var failures = 0;
    foreach (var item in cases)
    {
        var selectedCorrectly = item.Report.SelectedItems.Count == 1 &&
                                item.Report.SelectedItems[0].EventType == item.Expected;
        var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), new LocalIntentRouter(), provider,
            () => item.Snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
        var wording = await orchestrator.PhraseSituationReportAsync(
            item.Report, item.Snapshot, true, language, interactionMode: "automatic_report_test");
        var safeFallback = !wording.UsedCloudModel && !string.IsNullOrWhiteSpace(wording.ModelFailure) &&
                           wording.Answer == item.Report.Answer;
        var passed = selectedCorrectly &&
                     (wording.UsedCloudModel && string.IsNullOrWhiteSpace(wording.ModelFailure) || safeFallback);
        if (!passed) failures++;
        var outcome = passed
            ? safeFallback ? "PASS_SAFE_FALLBACK" : "PASS_POE"
            : selectedCorrectly ? "FAIL_WORDING" : "FAIL_SELECTION";
        Console.WriteLine($"{outcome} | {item.Name} | selected={string.Join(',', item.Report.SelectedItems.Select(x => x.EventType))} | {wording.Answer} | {wording.ModelFailure ?? "ok"}");
    }
    Console.WriteLine($"LIVE AUTO REPORT {language} RESULT: {cases.Length - failures}/{cases.Length}");
    return failures;
}

static async Task<int> RunLivePoeSectorReplay()
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var settings = new EngineerSettings
    {
        Provider = "Poe", BaseUrl = "https://api.poe.com/v1", Model = model, ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);
    var router = new LocalIntentRouter();
    var cases = new (int Sector, double Gain, double Gap)[]
    {
        (7, .75, 12.0), (9, 3.29, 10.8), (1, .33, 10.0), (6, .85, 5.6),
        (9, .38, 3.6), (5, .28, 1.0), (3, 3.17, 10.9), (8, .64, 9.9),
        (3, 1.21, 11.4), (6, .72, 7.7), (8, .72, 1.9), (12, .25, 2.2)
    };
    var failures = 0;
    for (var index = 0; index < cases.Length; index++)
    {
        var item = cases[index];
        var now = DateTimeOffset.UtcNow;
        var localAnswer = $"The car behind gained {item.Gain:0.00} seconds through Sector {item.Sector} and is closing quickly; gap {item.Gap:0.0} seconds.";
        var report = new SituationReport(localAnswer, "mid_race",
            [new SituationReportItem("sector_loss_behind", "traffic", 90, .88, item.Gain, localAnswer,
                new Dictionary<string, object?>
                {
                    ["sector_number"] = item.Sector,
                    ["sector_gain_seconds"] = item.Gain,
                    ["gap_seconds"] = item.Gap,
                    ["comparison_scope"] = "latest_valid_official_sector",
                    ["approach_status"] = "rapid"
                })], [], []);
        var snapshot = new RaceSnapshot
        {
            Timestamp = now,
            DataAge = TimeSpan.Zero,
            IsConnected = true,
            SessionId = 810,
            SubSessionId = 811,
            SessionName = "Recorded endurance race",
            SessionType = "Race",
            SessionPhase = "Racing",
            TrackName = "Nuerburgring Combined",
            TrackCode = "nurburgring combinedshortb",
            PlayerClassId = 10,
            PlayerClassName = "GT3",
            ClassPosition = 20,
            Lap = 12,
            SectorStartPercentages = [0, .059239, .114229, .21989, .330979, .396273,
                .483261, .564969, .644386, .722857, .806738, .946542]
        };
        var orchestrator = new RaceEngineerOrchestrator(new StrategyEngine(), router, provider, () => snapshot);
        string? rawProviderAnswer = null;
        orchestrator.ModelExchangeLogged += trace => rawProviderAnswer = trace.ResponseText;
        var wording = await orchestrator.PhraseSituationReportAsync(report, snapshot, true, "en",
            interactionMode: "automatic_report_sector_replay");
        var passed = wording.UsedCloudModel && string.IsNullOrWhiteSpace(wording.ModelFailure);
        if (!passed) failures++;
        var rawFailure = passed || string.IsNullOrWhiteSpace(rawProviderAnswer) ? "" : $" | raw={rawProviderAnswer}";
        Console.WriteLine($"{index + 1:00}/12 | {(passed ? "PASS_POE" : "SAFE_FALLBACK")} | {wording.ModelLatency.TotalMilliseconds:0} ms | {wording.Answer} | {wording.ModelFailure ?? "ok"}{rawFailure}");
    }
    Console.WriteLine($"LIVE POE SECTOR REPLAY RESULT: {cases.Length - failures}/{cases.Length}");
    return failures;
}

static async Task<int> RunLivePoeCornerAccuracy()
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var settings = new EngineerSettings
    {
        Provider = "Poe",
        BaseUrl = "https://api.poe.com/v1",
        Model = model,
        ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);

    (RaceEngineerOrchestrator Orchestrator, RaceSnapshot Snapshot) CreateConversation(bool compareAhead, bool useTurnNumbers)
    {
        var strategy = new StrategyEngine { UseCornerTurnNumbers = useTurnNumbers };
        var started = DateTimeOffset.UtcNow;
        RaceSnapshot At(double seconds, double playerDistance, double opponentDistance) => Snapshot(3, 45, 96.2) with
        {
            Timestamp = started.AddSeconds(seconds),
            DataAge = TimeSpan.Zero,
            SessionId = compareAhead ? 201 : 202,
            SubSessionId = 301,
            SessionName = "Corner Accuracy Demo",
            SessionType = "Race",
            SessionPhase = "Racing",
            TrackName = "Red Bull Ring",
            TrackCode = "spielberg gp",
            TrackLengthMeters = 4283,
            PlayerCarIndex = 0,
            PlayerClassId = 10,
            PlayerClassName = "GT3",
            LapDistance = playerDistance,
            Opponents = [new(5, compareAhead ? 3 : 5, compareAhead ? 2 : 4, 3, opponentDistance,
                compareAhead ? 2 : -2, 95.8, false, "GT3", 10, "12", "Corner Demo Driver")]
        };

        strategy.Observe(At(0, .08, .08));
        strategy.Observe(At(1, .10, .095));
        strategy.Observe(At(2, .115, .13));
        var current = At(3, .14, .15);
        strategy.Observe(current);
        return (new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
            () => current with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }), current);
    }

    var cases = new (string Group, string Question, bool Ahead)[]
    {
        ("ZH", "前車在哪些彎比我快？", true),
        ("ZH", "前車在哪個彎對我們的優勢最大？", true),
        ("ZH", "前面那台主要在哪個彎拉開我？", true),
        ("ZH", "我在哪個彎輸給前車最多？", true),
        ("ZH", "後車在哪些彎比我快？", false),
        ("ZH", "後車在哪個彎對我們的優勢最大？", false),
        ("ZH", "後面那台在哪裡最容易追近？", false),
        ("EN", "Which corners is the car ahead faster?", true),
        ("EN", "Where is the car ahead gaining time on me?", true),
        ("EN", "Which corner is my biggest loss to the car ahead?", true),
        ("EN", "Where is the car behind faster?", false),
        ("EN", "Which turn is the rear car gaining most?", false)
    };

    var failures = 0;
    foreach (var useTurnNumbers in new[] { false, true })
    foreach (var item in cases)
    {
        var (orchestrator, snapshot) = CreateConversation(item.Ahead, useTurnNumbers);
        var reply = await orchestrator.AskAsync(item.Question, snapshot, true, "en");
        var expectedIntent = item.Ahead ? EngineerIntent.CornersAhead : EngineerIntent.CornersBehind;
        var expectedTool = item.Ahead ? "compare_corners_ahead" : "compare_corners_behind";
        var expectedReference = useTurnNumbers ? "Turn 1" : "Niki Lauda";
        var status = reply.ToolResult.Fields.GetValueOrDefault("status")?.ToString();
        var landmark = reply.ToolResult.Fields.GetValueOrDefault("faster_corner_1_name")?.ToString();
        var passed = reply.Decision.Intent == expectedIntent && reply.ToolResult.ToolName == expectedTool &&
                     status == "available" && landmark == expectedReference &&
                     reply.Answer.Contains(expectedReference, StringComparison.OrdinalIgnoreCase);
        if (!passed) failures++;
        var outcome = !passed ? "FAIL" : string.IsNullOrWhiteSpace(reply.ModelFailure) ? "PASS_POE" : "PASS_SAFE_FALLBACK";
        Console.WriteLine($"{(useTurnNumbers ? "TURN" : "NAME")} | {item.Group} | {outcome} | {item.Question} | {reply.Decision.Intent} | {status} | {landmark} | {reply.Answer} | {reply.ModelFailure ?? "ok"}");
    }
    Console.WriteLine($"LIVE CORNER RESULT: {cases.Length * 2 - failures}/{cases.Length * 2}");
    return failures;
}

static async Task<int> RunLivePoeBilingualForty()
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var settings = new EngineerSettings
    {
        Provider = "Poe",
        BaseUrl = "https://api.poe.com/v1",
        Model = model,
        ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);

    (RaceEngineerOrchestrator Orchestrator, RaceSnapshot Snapshot) CreateConversation()
    {
        var strategy = new StrategyEngine();
        var current = LiveFuzzySnapshot(42, 28.2, 96.107, 2.9, -2.4);
        for (var lap = 38; lap <= 42; lap++)
        {
            strategy.Observe(LiveFuzzySnapshot(lap, 38.2 - (lap - 38) * 2.5, 96.107,
                2.1 + (lap - 38) * .2, -3.2 + (lap - 38) * .2));
        }
        return (new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
            () => current with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }), current);
    }

    static bool IsOneOf(EngineerReply reply, params EngineerIntent[] intents) => intents.Contains(reply.Decision.Intent);
    var chinese = new (string Question, Func<EngineerReply, bool> Accept)[]
    {
        ("現在還剩多少油？", r => IsOneOf(r, EngineerIntent.FuelStatus)),
        ("這些油大概還能撐多久？", r => IsOneOf(r, EngineerIntent.FuelStatus)),
        ("我可以再留在外面跑一圈嗎？", r => IsOneOf(r, EngineerIntent.CanStayOut)),
        ("前車離我多遠？", r => IsOneOf(r, EngineerIntent.CarAhead)),
        ("照這個速度，我還追得上他嗎？", r => IsOneOf(r, EngineerIntent.RelativePaceAhead)),
        ("後車現在差多少？", r => IsOneOf(r, EngineerIntent.CarBehind)),
        ("他是不是開始逼近了？", r => IsOneOf(r, EngineerIntent.RelativePaceBehind)),
        ("給我一份目前賽況摘要。", r => IsOneOf(r, EngineerIntent.SituationReport)),
        ("給我目前的比賽目標圈速。", r => IsOneOf(r, EngineerIntent.PaceTarget)),
        ("什麼時候進站比較順？", r => IsOneOf(r, EngineerIntent.PitWindow)),
        ("現在賽道還在下雨嗎？", r => IsOneOf(r, EngineerIntent.Weather)),
        ("目前繼續使用乾胎合適嗎？", r => IsOneOf(r, EngineerIntent.TyreRecommendation)),
        ("如果雨繼續變大，下一圈需要換雨胎嗎？", r => IsOneOf(r, EngineerIntent.TyreRecommendation)),
        ("組別第一名上一圈跑了多少？", r => IsOneOf(r, EngineerIntent.ClassFieldQuery)),
        ("那第十二名和他差多少？", r => IsOneOf(r, EngineerIntent.ClassFieldQuery)),
        ("我們現在是組別第幾名？", r => IsOneOf(r, EngineerIntent.ClassPosition)),
        ("這場比賽還剩多少圈？", r => IsOneOf(r, EngineerIntent.SessionRemaining)),
        ("這個 stint 已經跑了多少圈？", r => IsOneOf(r, EngineerIntent.StintStatus)),
        ("車上有沒有需要處理的損傷？", r => IsOneOf(r, EngineerIntent.Damage, EngineerIntent.Repairs)),
        ("你是誰，可以幫我處理哪些事情？", r => IsOneOf(r, EngineerIntent.EngineerIdentity))
    };
    var english = new (string Question, Func<EngineerReply, bool> Accept)[]
    {
        ("Give me the fuel status.", r => IsOneOf(r, EngineerIntent.FuelStatus)),
        ("How long will this tank last?", r => IsOneOf(r, EngineerIntent.FuelStatus)),
        ("Can I stretch this stint for one more lap?", r => IsOneOf(r, EngineerIntent.CanStayOut)),
        ("What's the gap to the car ahead?", r => IsOneOf(r, EngineerIntent.CarAhead)),
        ("At this rate, can I reel him in?", r => IsOneOf(r, EngineerIntent.RelativePaceAhead)),
        ("How far back is the car behind?", r => IsOneOf(r, EngineerIntent.CarBehind)),
        ("Is he starting to hunt me down?", r => IsOneOf(r, EngineerIntent.RelativePaceBehind)),
        ("Give me a current situation report.", r => IsOneOf(r, EngineerIntent.SituationReport)),
        ("Give me our race pace target.", r => IsOneOf(r, EngineerIntent.PaceTarget)),
        ("When is the cleanest time to box?", r => IsOneOf(r, EngineerIntent.PitWindow)),
        ("What's happening with the rain?", r => IsOneOf(r, EngineerIntent.Weather)),
        ("Are these slicks still the right call?", r => IsOneOf(r, EngineerIntent.TyreRecommendation)),
        ("If it keeps coming down, do we go wets next lap?", r => IsOneOf(r, EngineerIntent.TyreRecommendation)),
        ("What did the class leader do last lap?", r => IsOneOf(r, EngineerIntent.ClassFieldQuery)),
        ("And P12, how far off the leader?", r => IsOneOf(r, EngineerIntent.ClassFieldQuery)),
        ("Where are we in class?", r => IsOneOf(r, EngineerIntent.ClassPosition)),
        ("How many laps are left?", r => IsOneOf(r, EngineerIntent.SessionRemaining)),
        ("How deep are we into this stint?", r => IsOneOf(r, EngineerIntent.StintStatus)),
        ("Any damage I need fixed?", r => IsOneOf(r, EngineerIntent.Damage, EngineerIntent.Repairs)),
        ("Who are you and what can you handle?", r => IsOneOf(r, EngineerIntent.EngineerIdentity))
    };

    var failures = 0;
    async Task RunGroup(string group, (string Question, Func<EngineerReply, bool> Accept)[] cases)
    {
        var (orchestrator, snapshot) = CreateConversation();
        foreach (var item in cases)
        {
            // Keep the configured test output language unchanged; only the input language varies.
            var reply = await orchestrator.AskAsync(item.Question, snapshot, true, "en");
            var passed = item.Accept(reply);
            if (!passed) failures++;
            var outcome = !passed ? "FAIL" : string.IsNullOrWhiteSpace(reply.ModelFailure) ? "PASS_POE" : "PASS_SAFE_FALLBACK";
            Console.WriteLine($"{group} | {outcome} | {item.Question} | {reply.Decision.Intent} | {reply.Answer} | {reply.ModelFailure ?? "ok"}");
        }
    }

    await RunGroup("ZH", chinese);
    await RunGroup("EN", english);
    Console.WriteLine($"LIVE FORTY RESULT: {40 - failures}/40");
    return failures;
}

static async Task<int> RunLivePoeFuzzyHundred(bool explicitCases = false)
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var outputLanguage = Environment.GetEnvironmentVariable("FUZZY_OUTPUT_LANGUAGE")?.Trim();
    if (string.IsNullOrWhiteSpace(outputLanguage)) outputLanguage = "en";
    var outputPath = Environment.GetEnvironmentVariable("FUZZY_RESULTS_PATH")?.Trim();
    if (string.IsNullOrWhiteSpace(outputPath))
        outputPath = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, ".local-data",
            explicitCases ? "explicit-100-results.json" : "fuzzy-100-results.json"));

    var cases = new List<(string Group, string Question, EngineerIntent[] Expected)>();
    void Add(EngineerIntent[] expected, string zh1, string zh2, string en1, string en2, string mixed) => cases.AddRange([
        ("zh", zh1, expected), ("zh", zh2, expected), ("en", en1, expected),
        ("en", en2, expected), ("mixed", mixed, expected)
    ]);

    Add([EngineerIntent.FuelStatus],
        "油表看著有點虛，現在還剩個什麼情況？", "這箱油還有多少底？",
        "How healthy is the tank looking right now?", "What's left in the fuel bag?",
        "fuel 現在還有多少底？");
    Add([EngineerIntent.CanFinish],
        "照這個燒法能直接帶回家嗎？", "這點油夠不夠撐到格子旗？",
        "Will this tank carry us all the way home?", "Are we good to the flag on fuel?",
        "這個 fuel load 能撐到 finish 嗎？");
    Add([EngineerIntent.CanStayOut],
        "我還能在外面多晃一圈不？", "先不進去再拖一圈行嗎？",
        "Can I hang it out there for another tour?", "Have we got one more lap in the tank before boxing?",
        "我可以 stay out one more lap 嗎？");
    Add([EngineerIntent.RefuelAmount],
        "下次停站油槍得灌多少？", "進去那趟要補幾多油才夠？",
        "How much do you want in the tank at the next stop?", "What fuel number are we putting in when I box?",
        "next stop 要 add 多少 fuel？");
    Add([EngineerIntent.CarAhead],
        "前面那傢伙離我還有多遠？", "我鼻子前面那台現在差多少？",
        "What's the cushion to the bloke in front?", "How much road is there to the next car?",
        "car ahead 的 gap 現在多少？");
    Add([EngineerIntent.RelativePaceAhead],
        "照這節奏前面那台能摸到嗎？", "他是在跑掉還是我在追回來？",
        "At this rate, are we reeling the car ahead in?", "Is the guy in front escaping or coming back to us?",
        "照這個 pace 能 catch car ahead 嗎？");
    Add([EngineerIntent.CarBehind],
        "鏡子裡那台離我多近？", "屁股後面還有多少空間？",
        "How much breathing room have I got behind?", "What's the gap back to the car in my mirrors?",
        "rear car 的 gap 還剩多少？");
    Add([EngineerIntent.RelativePaceBehind],
        "後面那位是不是越黏越近？", "他在後面追得兇不兇？",
        "Is the car behind starting to eat into the gap?", "How quickly is the guy behind coming at me?",
        "car behind 正在 closing fast 嗎？");
    Add([EngineerIntent.SituationReport],
        "現在整體賽況怎麼樣？", "給我一份最重要的現況摘要。",
        "What is the most important situation right now?", "Give me a concise current race report.",
        "現在 situation report 有甚麼重點？");
    Add([EngineerIntent.PaceTarget],
        "現在想讓我壓在哪個節奏？", "這段我該照什麼圈速跑？",
        "What rhythm do you want from me right now?", "Where should I peg the lap time for this phase?",
        "current target pace 想要多少？");
    Add([EngineerIntent.PitWindow],
        "哪個時間點進去最順？", "我們大概什麼時候開窗？",
        "When does the stop make the most sense?", "Where is our window opening up?",
        "best pit window 大概在什麼時候？");
    Add([EngineerIntent.Weather],
        "天上現在到底在搞什麼？", "外面這雨勢是來真的嗎？",
        "What's the sky doing to us right now?", "Is this rain actually building or just teasing us?",
        "current weather 是不是 getting worse？");
    Add([EngineerIntent.TyreRecommendation],
        "腳下這套鞋還對路嗎？", "這種地面還留乾胎合適不？",
        "Are we still on the right shoes for this surface?", "Do these slicks still make sense out here?",
        "current tyres 還適合這個 track condition 嗎？");
    Add([EngineerIntent.TyrePaceComparison],
        "現在雨胎和乾胎到底哪邊吃香？", "兩種胎眼下差得多不多？",
        "Which tyre is winning the crossover right now?", "How do the wet runners stack up against the slick cars?",
        "wet tyres 跟 dry tyres 現在 pace 差多少？");
    Add([EngineerIntent.ClassFieldQuery],
        "頭車剛才那一圈交了什麼成績？", "十二名和組別第一差多少？",
        "What did the class leader put in last time around?", "How does P12 compare with the class leader?",
        "class P1 last lap 跑成什麼樣？");
    Add([EngineerIntent.ClassPosition],
        "我們現在在組裡混到哪了？", "這會兒我是組別第幾個？",
        "Where have we landed in class?", "What slot are we holding in our category?",
        "our class position 現在是多少？");
    Add([EngineerIntent.SessionRemaining],
        "這場還有多久才收工？", "還剩多少路要跑？",
        "How much racing have we still got ahead of us?", "What's left before they wave the flag?",
        "session 還有多少 laps remaining？");
    Add([EngineerIntent.StintStatus],
        "我這一段已經跑多深了？", "這套 stint 累積幾圈了？",
        "How far into this run are we?", "How old is this stint now?",
        "current stint 已經跑了多少 laps？");
    Add([EngineerIntent.Damage, EngineerIntent.Repairs],
        "車上有沒有什麼傷要管？", "回維修區要花多少時間收拾？",
        "Anything bent that I need to know about?", "How ugly is the repair bill if we stop?",
        "car damage 有沒有需要 repair 的？");
    Add([EngineerIntent.EngineerIdentity],
        "無線電那頭你到底是幹嘛的？", "你能替我盯哪些東西？",
        "Remind me what you handle on this radio.", "What sort of engineer are you supposed to be?",
        "你這個 race engineer 能幫我做什麼？");

    if (explicitCases)
    {
        cases.Clear();
        Add([EngineerIntent.FuelStatus],
            "目前還剩多少公升燃油？", "按照目前油耗還能跑多少圈？",
            "How many liters of fuel remain?", "How many laps of fuel do we have left?",
            "current fuel 還剩多少 liters？");
        Add([EngineerIntent.CanFinish],
            "目前燃油是否足夠跑到比賽結束？", "不用再加油可以直接跑到格子旗嗎？",
            "Can we finish the race on the current fuel?", "Can we reach the checkered flag without refueling?",
            "current fuel 可以 finish the race 嗎？");
        Add([EngineerIntent.CanStayOut],
            "目前油量是否足夠再跑一圈再進站？", "我可以多跑一圈再進站嗎？",
            "Do we have enough fuel to stay out for one more lap?", "Can I complete one more lap before pitting?",
            "可以 stay out one more lap 再 pit 嗎？");
        Add([EngineerIntent.RefuelAmount],
            "下一次進站需要加多少公升燃油？", "請告訴我下次停站的建議加油量。",
            "How many liters should we add at the next pit stop?", "What is the recommended refuel amount for the next stop?",
            "next pit stop 要 add 多少 liters？");
        Add([EngineerIntent.CarAhead],
            "目前前車距離是多少秒？", "報告前車的車號和差距。",
            "What is the current gap to the car ahead?", "Report the car number and gap for the car ahead.",
            "car ahead 的 current gap 是多少？");
        Add([EngineerIntent.RelativePaceAhead],
            "前車每圈比我們快或慢多少秒？", "按照相對圈速我們正在追近前車嗎？",
            "How much faster or slower per lap is the car ahead?", "Are we catching the car ahead based on relative pace?",
            "car ahead 每圈 faster or slower 多少？");
        Add([EngineerIntent.CarBehind],
            "目前後車距離是多少秒？", "報告後車的車號和差距。",
            "What is the current gap to the car behind?", "Report the car number and gap for the car behind.",
            "car behind 的 current gap 是多少？");
        Add([EngineerIntent.RelativePaceBehind],
            "後車每圈比我們快或慢多少秒？", "按照相對圈速後車正在追近嗎？",
            "How much faster or slower per lap is the car behind?", "Is the car behind closing based on relative pace?",
            "car behind 每圈 faster or slower 多少？");
        Add([EngineerIntent.SituationReport],
            "請報告目前最重要的賽況。", "現在整體比賽情況如何？",
            "Report the most important current race situation.", "Give me a concise situation report.",
            "現在 race situation 有甚麼重點？");
        Add([EngineerIntent.PaceTarget],
            "目前Race模式的目標圈速是多少？", "請報告當前建議目標圈速。",
            "What is the current race-pace target?", "Report the recommended target lap time.",
            "current target pace 是多少？");
        Add([EngineerIntent.PitWindow],
            "我們的進站窗口是第幾圈到第幾圈？", "目前預計在哪一圈進站？",
            "What laps define our current pit window?", "On which lap are we currently expected to pit?",
            "current pit window 是哪幾圈？");
        Add([EngineerIntent.Weather],
            "目前是否正在下雨，賽道濕度如何？", "報告目前降雨和賽道濕度狀態。",
            "Is it currently raining and how wet is the track?", "Report the current rain and track-wetness status.",
            "current rain 和 track wetness 是什麼狀態？");
        Add([EngineerIntent.TyreRecommendation],
            "按照目前賽道狀態應使用乾胎還是雨胎？", "目前這套乾胎是否仍然合適？",
            "Should we use dry tyres or wet tyres in the current conditions?", "Are the current dry tyres still appropriate?",
            "current condition 應該 use dry or wet tyres？");
        Add([EngineerIntent.TyrePaceComparison],
            "目前雨胎車和乾胎車每圈相差多少秒？", "請比較雨胎與乾胎目前的實際圈速。",
            "What is the current lap-time difference between wet and dry tyres?", "Compare the observed pace of wet-tyre and dry-tyre cars.",
            "wet tyres 和 dry tyres 的 pace difference 是多少？");
        Add([EngineerIntent.ClassFieldQuery],
            "請報告組別第一名上一圈圈速。", "請比較組別P1和P12的上一圈圈速。",
            "Report the class leader's last lap time.", "Compare the last lap times of class P1 and P12.",
            "report class P1 的 last lap time。");
        Add([EngineerIntent.ClassPosition],
            "我目前在組別排名第幾？", "請報告目前組別位置。",
            "What is my current class position?", "Report our current position in class.",
            "our current class position 是多少？");
        Add([EngineerIntent.SessionRemaining],
            "這場比賽還剩多少圈？", "請報告比賽剩餘時間或剩餘圈數。",
            "How many laps remain in the race?", "Report the remaining race time or lap count.",
            "session 還有多少 laps remaining？");
        Add([EngineerIntent.StintStatus],
            "目前這個stint已經跑了多少圈？", "請報告目前stint長度。",
            "How many laps have we completed in the current stint?", "Report the current stint length.",
            "current stint 已完成多少 laps？");
        Add([EngineerIntent.Damage, EngineerIntent.Repairs],
            "目前車輛是否有損傷或必要維修？", "請報告必要和可選維修時間。",
            "Does the car currently have damage or required repairs?", "Report the required and optional repair times.",
            "current car damage 和 repair time 是多少？");
        Add([EngineerIntent.EngineerIdentity],
            "你是誰，你可以報告哪些比賽資訊？", "請說明這個AI賽道工程師的功能。",
            "Who are you and what race information can you report?", "Explain the functions of this AI race engineer.",
            "AI race engineer 可以 report 哪些 information？");
    }

    if (cases.Count != 100) throw new InvalidOperationException($"Expected 100 fuzzy cases, got {cases.Count}.");
    var expectedIntentFilter = Environment.GetEnvironmentVariable("FUZZY_EXPECTED_INTENT")?.Trim();
    var selectedCases = string.IsNullOrWhiteSpace(expectedIntentFilter)
        ? cases
        : cases.Where(item => item.Expected.Any(intent =>
            intent.ToString().Equals(expectedIntentFilter, StringComparison.OrdinalIgnoreCase))).ToList();
    if (Environment.GetEnvironmentVariable("FUZZY_BALANCED_50") == "1" &&
        string.IsNullOrWhiteSpace(expectedIntentFilter))
    {
        selectedCases = cases.Select((item, index) => (item, index))
            .Where(entry => entry.index % 5 < 2)
            .Select(entry => entry.item)
            .Concat(cases.Select((item, index) => (item, index))
                .Where(entry => entry.index % 5 == 2)
                .Take(10)
                .Select(entry => entry.item))
            .ToList();
    }
    var chineseFifty = Environment.GetEnvironmentVariable("FUZZY_CHINESE_50") == "1";
    if (chineseFifty)
    {
        selectedCases = cases.Where(item => item.Group == "zh").ToList();
        selectedCases.AddRange(new (string Group, string Question, EngineerIntent[] Expected)[]
        {
            ("zh", "第一名上一圈圈速是多少？", [EngineerIntent.ClassFieldQuery]),
            ("zh", "前車在什麼彎比我快？", [EngineerIntent.CornersAhead]),
            ("zh", "後車主要在哪幾個彎追近？", [EngineerIntent.CornersBehind]),
            ("zh", "我最近哪段變慢？", [EngineerIntent.PersonalSectorTrend]),
            ("zh", "幫我做個賽後總結。", [EngineerIntent.SessionDebrief]),
            ("followup", "那他上一圈呢？", [EngineerIntent.ClassFieldQuery]),
            ("followup", "那他在哪些彎比我快？", [EngineerIntent.CornersBehind]),
            ("followup", "那他是不是比我快？", [EngineerIntent.RelativePaceBehind, EngineerIntent.CarBehind]),
            ("followup", "那還能跑多少圈？", [EngineerIntent.FuelStatus]),
            ("followup", "我說的是後車。", [EngineerIntent.CarBehind])
        });
    }
    if (selectedCases.Count == 0)
        throw new InvalidOperationException($"No fuzzy cases matched expected intent {expectedIntentFilter}.");

    var settings = new EngineerSettings
    {
        Provider = "Poe", BaseUrl = "https://api.poe.com/v1", Model = model, ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);

    (RaceEngineerOrchestrator Orchestrator, RaceSnapshot Snapshot) CreateConversation()
    {
        var strategy = new StrategyEngine();
        var current = LiveFuzzySnapshot(42, 28.2, 96.107, 2.9, -2.4);
        for (var lap = 38; lap <= 42; lap++)
            strategy.Observe(LiveFuzzySnapshot(lap, 38.2 - (lap - 38) * 2.5, 96.107,
                2.1 + (lap - 38) * .2, -3.2 + (lap - 38) * .2));
        return (new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
            () => current with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }), current);
    }

    var results = new List<object>();
    var passedCount = 0;
    var poeAnswerCount = 0;
    var safeFallbackCount = 0;
    for (var index = 0; index < selectedCases.Count; index++)
    {
        var item = selectedCases[index];
        var (orchestrator, snapshot) = CreateConversation();
        string? contextQuestion = chineseFifty ? index switch
        {
            45 => "組別第一名目前跑到第幾圈？",
            46 or 47 => "後車離我多遠？",
            48 => "現在剩多少油？",
            49 => "前車離我多遠？",
            _ => null
        } : null;
        EngineerReply? contextReply = contextQuestion is null ? null
            : await orchestrator.AskAsync(contextQuestion, snapshot, true, outputLanguage);
        var reply = await orchestrator.AskAsync(item.Question, snapshot, true, outputLanguage);
        var passed = item.Expected.Contains(reply.Decision.Intent);
        if (passed) passedCount++;
        if (string.IsNullOrWhiteSpace(reply.ModelFailure)) poeAnswerCount++; else safeFallbackCount++;
        var outcome = !passed ? "FAIL" : string.IsNullOrWhiteSpace(reply.ModelFailure) ? "PASS_POE" : "PASS_SAFE_FALLBACK";
        Console.WriteLine($"{index + 1:000}/{selectedCases.Count:000} | {item.Group} | {outcome} | {item.Question} | expected {string.Join('/', item.Expected)} | actual {reply.Decision.Intent} | {reply.Answer} | {reply.ModelFailure ?? "ok"}");
        results.Add(new
        {
            index = index + 1,
            group = item.Group,
            question = item.Question,
            contextQuestion,
            contextAnswer = contextReply?.Answer,
            expectedIntents = item.Expected.Select(value => value.ToString()).ToArray(),
            actualIntent = reply.Decision.Intent.ToString(),
            intentSource = reply.Decision.Source,
            tool = reply.ToolResult.ToolName,
            answer = reply.Answer,
            modelFailure = reply.ModelFailure,
            usedCloudModel = reply.UsedCloudModel,
            latencyMs = Math.Round(reply.TotalLatency.TotalMilliseconds, 1),
            passed
        });
    }

    var payload = new
    {
        generatedAtUtc = DateTimeOffset.UtcNow,
        outputLanguage,
        summary = new { cases = selectedCases.Count, passed = passedCount, failed = selectedCases.Count - passedCount, poeAnswers = poeAnswerCount, safeFallbacks = safeFallbackCount },
        results
    };
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    File.WriteAllText(outputPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"LIVE FUZZY RESULT: {passedCount}/{selectedCases.Count} | Poe answers {poeAnswerCount} | safe fallbacks {safeFallbackCount} | {outputPath}");
    return selectedCases.Count - passedCount;
}

static async Task<int> RunLivePoeRacingExplicitHundred()
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var outputLanguage = Environment.GetEnvironmentVariable("RACING_OUTPUT_LANGUAGE")?.Trim();
    if (string.IsNullOrWhiteSpace(outputLanguage)) outputLanguage = "en";
    var outputPath = Environment.GetEnvironmentVariable("RACING_RESULTS_PATH")?.Trim();
    if (string.IsNullOrWhiteSpace(outputPath))
        outputPath = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, ".local-data",
            "racing-explicit-100-results.json"));

    var cases = new List<(string Group, string Question, EngineerIntent[] Expected)>();
    void Add(EngineerIntent[] expected, string zh1, string zh2, string en1, string en2) => cases.AddRange([
        ("zh", zh1, expected), ("zh", zh2, expected), ("en", en1, expected), ("en", en2, expected)
    ]);

    Add([EngineerIntent.FuelStatus],
        "報告目前剩餘燃油和預計可跑圈數。", "目前油箱還剩多少公升，fuel range 是多少圈？",
        "Report the remaining fuel and estimated fuel range.", "How many litres and laps of fuel remain?");
    Add([EngineerIntent.CanFinish],
        "目前燃油足夠跑到格子旗嗎？", "不再進站加油，我們可以完成比賽嗎？",
        "Can we reach the chequered flag on the current fuel?", "Can we finish without another fuel stop?");
    Add([EngineerIntent.CanStayOut],
        "目前油量足夠再跑一圈才進站嗎？", "我可以延長 stint 一圈再 box 嗎？",
        "Do we have enough fuel to stay out for one more lap?", "Can I extend the stint by one lap before boxing?");
    Add([EngineerIntent.RefuelAmount],
        "下一次進站需要加多少公升燃油？", "報告下次 pit stop 的建議加油量。",
        "How many litres should we add at the next pit stop?", "Give me the recommended refuel amount for the next stop.");
    Add([EngineerIntent.CarAhead],
        "報告前車車號和當前 gap。", "目前同組別前車距離是多少秒？",
        "Report the car number and current gap to the car ahead.", "What is the current gap to the same-class car ahead?");
    Add([EngineerIntent.RelativePaceAhead],
        "根據最近圈速，我們正在追近前車嗎？", "前車每圈比我們快或慢多少秒？",
        "Are we closing on the car ahead based on recent pace?", "How much faster or slower per lap is the car ahead?");
    Add([EngineerIntent.CarBehind],
        "報告後車車號和當前 gap。", "目前同組別後車距離是多少秒？",
        "Report the car number and current gap to the car behind.", "What is the current gap to the same-class car behind?");
    Add([EngineerIntent.RelativePaceBehind],
        "根據最近圈速，後車正在追近我們嗎？", "後車每圈比我們快或慢多少秒？",
        "Is the car behind closing based on recent pace?", "How much faster or slower per lap is the car behind?");
    Add([EngineerIntent.SituationReport],
        "報告目前最重要的賽況。", "現在整體比賽情況如何？",
        "Report the most important current race situation.", "Give me a concise situation report.");
    Add([EngineerIntent.PaceTarget],
        "報告目前 endurance race pace target。", "下一圈請給我 push pace target。",
        "Give me the current endurance race-pace target.", "Give me the push pace target for the next lap.");
    Add([EngineerIntent.PitWindow],
        "報告目前 pit window 的開始圈和結束圈。", "按照目前油耗，我們預計在哪一圈進站？",
        "Report the opening and closing laps of our pit window.", "On which lap are we expected to pit at the current fuel burn?");
    Add([EngineerIntent.ShouldPit],
        "根據目前策略，我們現在應該進站嗎？", "這一圈是否建議 box？",
        "Should we pit now based on the current strategy?", "Do you recommend boxing this lap?");
    Add([EngineerIntent.Weather],
        "報告目前降雨強度和 track wetness。", "現在是否下雨，賽道正在變濕還是變乾？",
        "Report the current rain intensity and track wetness.", "Is it raining, and is the track getting wetter or drying?");
    Add([EngineerIntent.Wind],
        "報告目前相對風向和風速。", "現在是 headwind、tailwind 還是 crosswind？",
        "Report the current relative wind direction and speed.", "Is this a headwind, tailwind, or crosswind?");
    Add([EngineerIntent.TyreRecommendation],
        "按照目前賽道狀態，應使用 slick 還是 wet tyre？", "目前這套乾胎是否仍然適合 track condition？",
        "Should we run slicks or wet tyres in the current conditions?", "Are the current dry tyres still suitable for the track condition?");
    Add([EngineerIntent.TyrePaceComparison],
        "比較目前 wet tyre 和 slick 車輛的平均圈速。", "雨胎車每圈比乾胎車快或慢多少秒？",
        "Compare the current average pace of wet-tyre and slick runners.", "How much faster or slower per lap are the wet-tyre cars than the slick cars?");
    Add([EngineerIntent.TyreSwitchPace],
        "第一台換上 wet tyre 的同組別車輛，圈速比我們快多少？", "第一台換回 slick 的車目前 pace 如何？",
        "How much faster is the first same-class car that switched to wet tyres?", "What pace is the first car that switched back to slicks running?");
    Add([EngineerIntent.ClassFieldQuery],
        "報告組別 P1 上一圈圈速。", "比較組別 P1 和 P3 的上一圈圈速。",
        "Report the class leader's last lap time.", "Compare the last lap times of class P1 and P3.");
    Add([EngineerIntent.ClassPosition],
        "報告我們目前的組別排名。", "我們現在是 class position 幾？",
        "Report our current class position.", "What position are we running in class?");
    Add([EngineerIntent.SessionRemaining],
        "報告比賽剩餘圈數和剩餘時間。", "距離格子旗還剩多少圈？",
        "Report the remaining race laps and time.", "How many laps remain to the chequered flag?");
    Add([EngineerIntent.StintStatus],
        "報告目前 stint 已完成圈數。", "這個 stint 現在是第幾圈？",
        "Report the number of laps completed in the current stint.", "Which lap of the current stint are we on?");
    Add([EngineerIntent.Damage, EngineerIntent.Repairs],
        "報告目前必要維修和可選維修時間。", "車輛是否有需要在 pit stop 處理的損傷？",
        "Report the required and optional repair time.", "Is there any damage that needs attention at the next pit stop?");
    Add([EngineerIntent.CornersAhead],
        "前車在哪些彎比我們快？", "前車在哪個彎對我們的優勢最大？",
        "Which corners is the car ahead faster through?", "Report the corner where we lose the most time to the car ahead.");
    Add([EngineerIntent.CornersBehind],
        "後車在哪些彎比我們快？", "後車在哪個彎對我們的優勢最大？",
        "Which corners is the car behind faster through?", "Report the corner where the car behind gains the most time on us.");
    Add([EngineerIntent.EngineerIdentity],
        "你是誰，可以提供哪些賽車工程協助？", "報告你的身份和目前支援的功能。",
        "Who are you, and what race-engineering help can you provide?", "Report your role and the functions you currently support.");

    if (cases.Count != 100) throw new InvalidOperationException($"Expected 100 racing cases, got {cases.Count}.");

    var settings = new EngineerSettings
    {
        Provider = "Poe", BaseUrl = "https://api.poe.com/v1", Model = model, ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);

    (RaceEngineerOrchestrator Orchestrator, RaceSnapshot Snapshot) CreateConversation()
    {
        var strategy = new StrategyEngine();
        var current = LiveFuzzySnapshot(42, 28.2, 96.107, 2.9, -2.4);
        for (var lap = 28; lap <= 42; lap++)
            strategy.Observe(LiveFuzzySnapshot(lap, 63.2 - (lap - 28) * 2.5, 96.107,
                1.5 + (lap - 28) * .1, -3.8 + (lap - 28) * .1));
        return (new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
            () => current with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }), current);
    }

    var results = new List<object>();
    var passedCount = 0;
    var poeAnswerCount = 0;
    var safeFallbackCount = 0;
    for (var index = 0; index < cases.Count; index++)
    {
        var item = cases[index];
        var (orchestrator, snapshot) = CreateConversation();
        var reply = await orchestrator.AskAsync(item.Question, snapshot, true, outputLanguage);
        var passed = item.Expected.Contains(reply.Decision.Intent);
        if (passed) passedCount++;
        if (string.IsNullOrWhiteSpace(reply.ModelFailure)) poeAnswerCount++; else safeFallbackCount++;
        var outcome = !passed ? "FAIL" : string.IsNullOrWhiteSpace(reply.ModelFailure) ? "PASS_POE" : "PASS_SAFE_FALLBACK";
        Console.WriteLine($"{index + 1:000}/100 | {item.Group} | {outcome} | {item.Question} | expected {string.Join('/', item.Expected)} | actual {reply.Decision.Intent} | {reply.Answer} | {reply.ModelFailure ?? "ok"}");
        results.Add(new
        {
            index = index + 1,
            group = item.Group,
            question = item.Question,
            expectedIntents = item.Expected.Select(value => value.ToString()).ToArray(),
            actualIntent = reply.Decision.Intent.ToString(),
            intentSource = reply.Decision.Source,
            tool = reply.ToolResult.ToolName,
            answer = reply.Answer,
            modelFailure = reply.ModelFailure,
            usedCloudModel = reply.UsedCloudModel,
            latencyMs = Math.Round(reply.TotalLatency.TotalMilliseconds, 1),
            passed
        });
    }

    var payload = new
    {
        generatedAtUtc = DateTimeOffset.UtcNow,
        outputLanguage,
        testProfile = "100 explicit endurance-racing questions; 25 intents; two Traditional Chinese and two English phrasings per intent",
        summary = new { cases = cases.Count, passed = passedCount, failed = cases.Count - passedCount, poeAnswers = poeAnswerCount, safeFallbacks = safeFallbackCount },
        results
    };
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    File.WriteAllText(outputPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"LIVE RACING EXPLICIT RESULT: {passedCount}/100 | Poe answers {poeAnswerCount} | safe fallbacks {safeFallbackCount} | {outputPath}");
    return cases.Count - passedCount;
}

static async Task<int> RunLivePoeFuzzyConversation(bool mixedLanguage)
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        Console.Error.WriteLine("POE_API_KEY is missing.");
        return 2;
    }
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    if (string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_MODEL is missing.");
        return 2;
    }
    var settings = new EngineerSettings
    {
        Provider = "Poe",
        BaseUrl = "https://api.poe.com/v1",
        Model = model,
        ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);
    var strategy = new StrategyEngine();
    var snapshot = LiveFuzzySnapshot(42, 28.2, 96.107, 2.9, -2.4);
    for (var lap = 38; lap <= 42; lap++)
    {
        var observed = LiveFuzzySnapshot(lap, 38.2 - (lap - 38) * 2.5, 96.107,
            2.1 + (lap - 38) * .2, -3.2 + (lap - 38) * .2);
        strategy.Observe(observed);
    }
    var orchestrator = new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
        () => snapshot with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero });
    ModelExchangeTrace? latestTrace = null;
    orchestrator.ModelExchangeLogged += trace => latestTrace = trace;
    var cases = mixedLanguage
        ? new (string Question, Func<EngineerReply, bool> Accept)[]
        {
            ("前車的 gap 是不是 getting bigger？", reply => reply.Decision.Intent is EngineerIntent.CarAhead or EngineerIntent.RelativePaceAhead),
            ("照這個 pace，我還能 catch 到他嗎？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceAhead),
            ("rear car 正在 closing fast 嗎？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceBehind),
            ("rear car 現在每圈比我快多少？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceBehind),
            ("雨勢好像變大，current slicks 還 safe 嗎？", reply => reply.Decision.Intent == EngineerIntent.TyreRecommendation),
            ("if rain keeps coming，下一圈要不要 switch to wets？", reply => reply.Decision.Intent == EngineerIntent.TyreRecommendation),
            ("fuel looks low，我可以 stay out one more lap 嗎？", reply => reply.Decision.Intent == EngineerIntent.CanStayOut),
            ("okay，那 best pit window 是什麼時候？", reply => reply.Decision.Intent == EngineerIntent.PitWindow),
            ("class leader 上一圈 lap time 是多少？", reply => reply.Decision.Intent == EngineerIntent.ClassFieldQuery &&
                reply.ToolResult.Fields.TryGetValue("car_1_class_position", out var value) && Convert.ToInt32(value) == 1),
            ("what about P12，他和 leader 差多少？", reply => reply.Decision.Intent == EngineerIntent.ClassFieldQuery &&
                Convert.ToInt32(reply.ToolResult.Fields.GetValueOrDefault("selected_count") ?? 0) == 2),
            ("後車的 pace 是不是 slower than me？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceBehind),
            ("如果保持這個 pace，他幾圈後會追到我？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceBehind)
        }
        :
        [
            ("前面那台是不是越跑越遠了？", reply => reply.Decision.Intent is EngineerIntent.CarAhead or EngineerIntent.RelativePaceAhead),
            ("照這樣下去，我還有機會摸到他嗎？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceAhead),
            ("後面那位是不是快貼上來了？", reply => reply.Decision.Intent is EngineerIntent.CarBehind or EngineerIntent.RelativePaceBehind),
            ("照這個速度，後車幾圈會追到我？", reply => reply.Decision.Intent == EngineerIntent.RelativePaceBehind),
            ("這天氣看著怪怪的，咱們這套胎還合適嗎？", reply => reply.Decision.Intent == EngineerIntent.TyreRecommendation),
            ("要是繼續下雨呢，我現在該換嗎？", reply => reply.Decision.Intent == EngineerIntent.TyreRecommendation),
            ("油看著不多了，我還能賴在外面一圈不？", reply => reply.Decision.Intent == EngineerIntent.CanStayOut),
            ("那大概啥時候進去比較順？", reply => reply.Decision.Intent == EngineerIntent.PitWindow),
            ("頭車剛剛那一圈跑得咋樣？", reply => reply.Decision.Intent == EngineerIntent.ClassFieldQuery && reply.ToolResult.Fields.TryGetValue("car_1_class_position", out var value) && Convert.ToInt32(value) == 1),
            ("那十二名呢，跟他比差多少？", reply => reply.Decision.Intent == EngineerIntent.ClassFieldQuery &&
                Convert.ToInt32(reply.ToolResult.Fields.GetValueOrDefault("selected_count") ?? 0) == 2)
        ];
    var failed = 0;
    foreach (var item in cases)
    {
        latestTrace = null;
        var reply = await orchestrator.AskAsync(item.Question, snapshot, true, "en");
        var passed = item.Accept(reply);
        var outcome = !passed ? "FAIL" : string.IsNullOrWhiteSpace(reply.ModelFailure) ? "PASS_POE" : "PASS_SAFE_FALLBACK";
        Console.WriteLine($"{outcome} | {item.Question} | {reply.Decision.Intent} | {reply.ToolResult.ToolName} | {reply.Answer} | {reply.ModelFailure ?? "ok"}");
        if (!passed && latestTrace?.ResponseText is string response)
            Console.WriteLine("SAFE RESPONSE TRACE | " + response.Replace('\r', ' ').Replace('\n', ' ')[..Math.Min(800, response.Length)]);
        if (!passed) failed++;
    }
    Console.WriteLine($"LIVE RESULT: {cases.Length - failed}/{cases.Length}");
    return failed;
}

static RaceSnapshot LiveFuzzySnapshot(int lap, double fuel, double playerLap, double aheadGap, double behindGap) =>
    Snapshot(lap, fuel, playerLap) with
    {
        Timestamp = DateTimeOffset.UtcNow,
        SessionName = "Fuzzy Conversation Test",
        SessionType = "Race",
        SessionPhase = "Racing",
        TrackName = "Simulation Circuit",
        PlayerCarIndex = 0,
        PlayerClassId = 10,
        PlayerClassName = "GT3",
        ClassPosition = 25,
        OverallPosition = 25,
        LapsRemaining = 73,
        CurrentTireCompoundType = "Dry",
        Weather = new(20.4, 31.2, .02, TrackWetnessState.MostlyDry, true, 2.1),
        Opponents =
        [
            new(5, 1, 1, lap, .10, 20, 96.200, false, "GT3", 10, "01", "Demo Leader", 1, TireCompoundType: "Wet"),
            new(4, 12, 12, lap, .20, 12, 96.500, false, "GT3", 10, "12", "Demo P12", 1, TireCompoundType: "Wet"),
            new(3, 24, 24, lap, .40, aheadGap, 95.974, false, "GT3", 10, "03", "Demo Ahead", 1, TireCompoundType: "Wet"),
            new(6, 26, 26, lap, .60, behindGap, 96.600, false, "GT3", 10, "06", "Demo Behind", 1, TireCompoundType: "Wet")
        ]
    };

static async Task<int> RunLivePoeRaceMemoryTwenty()
{
    var apiKey = Environment.GetEnvironmentVariable("POE_API_KEY")?.Trim();
    var model = Environment.GetEnvironmentVariable("POE_MODEL")?.Trim();
    var outputLanguage = Environment.GetEnvironmentVariable("RACE_MEMORY_OUTPUT_LANGUAGE")?.Trim() ?? "en";
    if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
    {
        Console.Error.WriteLine("POE_API_KEY or POE_MODEL is missing.");
        return 2;
    }

    var settings = new EngineerSettings
    {
        Provider = "Poe", BaseUrl = "https://api.poe.com/v1", Model = model, ApiKey = apiKey
    };
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provider = new OpenAiCompatibleProvider(http, settings);

    (RaceEngineerOrchestrator Orchestrator, RaceSnapshot Snapshot) CreateConversation()
    {
        var strategy = new StrategyEngine();
        RaceSnapshot? current = null;
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-24);
        for (var lap = 27; lap <= 42; lap++)
        {
            var offset = lap - 27;
            var snapshot = LiveFuzzySnapshot(
                lap,
                68.2 - offset * 2.5,
                96.45 - Math.Min(.30, offset * .02),
                .8 + offset * .14,
                -2.0 - offset * .15) with
            {
                Timestamp = startedAt.AddSeconds(offset * 96),
                Weather = new(20.4, 31.2 - offset * .08, lap >= 37 ? .02 : 0,
                    lap >= 39 ? TrackWetnessState.VeryLightlyWet : TrackWetnessState.MostlyDry,
                    lap >= 38, 2.1)
            };
            snapshot = snapshot with
            {
                Opponents = snapshot.Opponents.Select(opponent => opponent.CarIndex == 3
                    ? opponent with { OnPitRoad = lap == 35, TireCompoundType = lap >= 35 ? "Wet" : "Dry" }
                    : opponent).ToArray()
            };
            strategy.Observe(snapshot);
            current = snapshot;
        }

        var latest = current! with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero };
        return (new RaceEngineerOrchestrator(strategy, new LocalIntentRouter(), provider,
            () => latest with { Timestamp = DateTimeOffset.UtcNow, DataAge = TimeSpan.Zero }), latest);
    }

    var cases = new (string Group, string Question, EngineerIntent[] Expected)[]
    {
        ("ZH", "前車最近是在拉開，還是我們正在追近？", [EngineerIntent.RelativePaceAhead]),
        ("ZH", "照最近幾圈的趨勢，我們追得到前車嗎？", [EngineerIntent.RelativePaceAhead]),
        ("ZH", "後車是不是一圈一圈追上來了？", [EngineerIntent.RelativePaceBehind]),
        ("ZH", "按照最近速度，後車還要幾圈追到我？", [EngineerIntent.RelativePaceBehind]),
        ("ZH", "這個 stint 到目前已經跑了多少圈？", [EngineerIntent.StintStatus]),
        ("ZH", "根據最近幾圈，現在應該保持甚麼目標 pace？", [EngineerIntent.PaceTarget]),
        ("ZH", "按目前平均油耗，這箱油還可以跑多久？", [EngineerIntent.FuelStatus]),
        ("ZH", "照目前的油耗，我還能留在外面多跑一圈嗎？", [EngineerIntent.CanStayOut]),
        ("ZH", "同組別最近的進站規律顯示，我們的窗口在甚麼時候？", [EngineerIntent.PitWindow]),
        ("ZH", "換上雨胎的車，最近圈速和我們的乾胎相比如何？", [EngineerIntent.TyrePaceComparison, EngineerIntent.TyreSwitchPace]),
        ("EN", "Are we closing on the car ahead over the recent laps?", [EngineerIntent.RelativePaceAhead]),
        ("EN", "At the current trend, are we likely to catch the car ahead?", [EngineerIntent.RelativePaceAhead]),
        ("EN", "Has the car behind been gaining on us lap by lap?", [EngineerIntent.RelativePaceBehind]),
        ("EN", "Based on the recent closing trend, when will the car behind catch me?", [EngineerIntent.RelativePaceBehind]),
        ("EN", "How many laps into this stint are we now?", [EngineerIntent.StintStatus]),
        ("EN", "What pace should I target based on our recent clean laps?", [EngineerIntent.PaceTarget]),
        ("EN", "At our recent average fuel burn, how long will this tank last?", [EngineerIntent.FuelStatus]),
        ("EN", "With the current fuel trend, can I stay out for one more lap?", [EngineerIntent.CanStayOut]),
        ("EN", "From the recent class pit pattern, when is our pit window?", [EngineerIntent.PitWindow]),
        ("EN", "How does the recent pace of cars on wets compare with our slick pace?", [EngineerIntent.TyrePaceComparison, EngineerIntent.TyreSwitchPace])
    };

    var results = new List<object>();
    var passedCount = 0;
    for (var index = 0; index < cases.Length; index++)
    {
        var item = cases[index];
        var (orchestrator, snapshot) = CreateConversation();
        var reply = await orchestrator.AskAsync(item.Question, snapshot, true, outputLanguage);
        var passed = item.Expected.Contains(reply.Decision.Intent);
        if (passed) passedCount++;
        var outcome = !passed ? "FAIL" : string.IsNullOrWhiteSpace(reply.ModelFailure) ? "PASS_POE" : "PASS_SAFE_FALLBACK";
        Console.WriteLine($"{index + 1:00}/20 | {item.Group} | {outcome} | {item.Question} | expected {string.Join('/', item.Expected)} | actual {reply.Decision.Intent} | {reply.Answer} | {reply.ModelFailure ?? "ok"} | {reply.TotalLatency.TotalMilliseconds:0.0} ms");
        results.Add(new
        {
            index = index + 1,
            group = item.Group,
            question = item.Question,
            expectedIntents = item.Expected.Select(value => value.ToString()).ToArray(),
            actualIntent = reply.Decision.Intent.ToString(),
            intentSource = reply.Decision.Source,
            tool = reply.ToolResult.ToolName,
            answer = reply.Answer,
            modelFailure = reply.ModelFailure,
            usedCloudModel = reply.UsedCloudModel,
            latencyMs = Math.Round(reply.TotalLatency.TotalMilliseconds, 1),
            passed
        });
    }

    var outputPath = Path.Combine(AppContext.BaseDirectory, "race-memory-20-results.json");
    File.WriteAllText(outputPath, JsonSerializer.Serialize(new
    {
        generatedAtUtc = DateTimeOffset.UtcNow,
        outputLanguage,
        summary = new { cases = cases.Length, passed = passedCount, failed = cases.Length - passedCount },
        results
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"LIVE RACE MEMORY RESULT: {passedCount}/{cases.Length} | {outputPath}");
    return cases.Length - passedCount;
}

static int RunRaceMemoryStress()
{
    const int cars = 53;
    const int ticksPerSecond = 4;
    const int hours = 24;
    const int targetLaps = 750;
    var totalTicks = hours * 60 * 60 * ticksPerSecond;
    var ticksPerLap = totalTicks / (double)targetLaps;
    var startedAt = DateTimeOffset.Parse("2026-08-25T00:00:00Z");
    var store = new RaceIntelligenceStore();
    RaceIntelligenceDiagnostics? atOneHundredLaps = null;
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    var process = System.Diagnostics.Process.GetCurrentProcess();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var privateBefore = process.PrivateMemorySize64;

    for (var tick = 0; tick < totalTicks; tick++)
    {
        var raceProgress = tick / ticksPerLap;
        var playerLap = Math.Min(targetLaps, 1 + (int)raceProgress);
        var lapDistance = raceProgress - Math.Floor(raceProgress);
        var wet = playerLap is >= 300 and < 390;
        var opponents = new OpponentSnapshot[cars - 1];
        for (var car = 1; car < cars; car++)
        {
            var progressOffset = (car - 26) * .0075;
            var carProgress = Math.Max(0, raceProgress + progressOffset);
            var carLap = Math.Min(targetLaps, 1 + (int)carProgress);
            var carDistance = carProgress - Math.Floor(carProgress);
            var pitCycle = 42 + car % 7;
            var onPit = carLap > 1 && carLap % pitCycle == 0 && carDistance < .025;
            var driverSequence = carLap / Math.Max(1, pitCycle * 2);
            var userId = 100_000 + car * 100 + driverSequence % 4;
            var gap = (car - 26) * 1.35 + Math.Sin(tick / 180.0 + car) * .4;
            opponents[car - 1] = new(car, car, car, carLap, carDistance, gap,
                115 + car % 9 * .08 + Math.Sin(carLap * .13 + car) * .15, onPit,
                "GT3", 10, car.ToString("00"), $"Driver {userId}",
                carLap - playerLap, progressOffset, wet ? 1 : 0, wet ? "Wet" : "Dry", 3,
                userId, 10_000 + car, $"Team {car}");
        }

        var playerPitCycle = 46;
        var playerOnPit = playerLap > 1 && playerLap % playerPitCycle == 0 && lapDistance < .025;
        var playerDriverSequence = playerLap / (playerPitCycle * 2);
        var playerUserId = 20_000 + playerDriverSequence % 4;
        var fuelInStint = 100 - (playerLap % playerPitCycle) * 2.05;
        store.Observe(new RaceSnapshot
        {
            Timestamp = startedAt.AddMilliseconds(tick * 250L),
            IsConnected = true,
            SessionId = 900,
            SubSessionId = 901,
            SessionName = "24 Hour Stress Race",
            SessionType = "Race",
            TrackCode = "stress_track",
            TrackName = "Stress Track",
            PlayerCarIndex = 0,
            PlayerClassId = 10,
            PlayerClassName = "GT3",
            PlayerTeamId = 10_000,
            PlayerTeamName = "Player Team",
            ActiveDriverUserId = playerUserId,
            ActiveDriverName = $"Player Driver {playerUserId}",
            Lap = playerLap,
            LapDistance = lapDistance,
            LastLapSeconds = 115 + Math.Sin(playerLap * .11) * .12,
            FuelLiters = playerOnPit ? 100 : Math.Max(1, fuelInStint),
            OnPitRoad = playerOnPit,
            TrackSurface = 3,
            CurrentTireCompoundId = wet ? 1 : 0,
            CurrentTireCompoundType = wet ? "Wet" : "Dry",
            OverallPosition = 26,
            ClassPosition = 26,
            Opponents = opponents,
            Weather = new(20, wet ? 20 : 31, wet ? .03 : 0,
                wet ? TrackWetnessState.LightlyWet : TrackWetnessState.Dry,
                wet, 3)
        });

        if (atOneHundredLaps is null && playerLap >= 100)
            atOneHundredLaps = store.Diagnostics();
    }

    stopwatch.Stop();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    process.Refresh();
    var privateAfter = process.PrivateMemorySize64;
    var final = store.Diagnostics();
    var failures = new List<string>();
    if (final.Cars != cars) failures.Add($"cars {final.Cars}/{cars}");
    if (final.HighFrequencySamples > cars * RaceIntelligenceStore.MaxHighFrequencySamplesPerCar)
        failures.Add($"high-frequency samples {final.HighFrequencySamples}");
    if (final.RecentLapSummaries > cars * RaceIntelligenceStore.MaxRecentLapsPerCar)
        failures.Add($"lap summaries {final.RecentLapSummaries}");
    if (final.CurrentStintLapSummaries > cars * RaceIntelligenceStore.MaxCurrentStintLapsPerCar)
        failures.Add($"current stint laps {final.CurrentStintLapSummaries}");
    if (final.CompletedStints > cars * RaceIntelligenceStore.MaxCompletedStintsPerCar)
        failures.Add($"completed stints {final.CompletedStints}");
    if (final.DriverChanges > RaceIntelligenceStore.MaxDriverChangeEvents)
        failures.Add($"driver changes {final.DriverChanges}");
    if (final.Events > RaceIntelligenceStore.MaxRaceEvents)
        failures.Add($"events {final.Events}");
    if (final.PlayerPaceSamples > RaceIntelligenceStore.MaxRecentLapsPerCar)
        failures.Add($"player pace {final.PlayerPaceSamples}");
    if (final.RecentGapLapSummaries > (cars - 1) * RaceIntelligenceStore.MaxRecentLapsPerCar)
        failures.Add($"gap lap summaries {final.RecentGapLapSummaries}");

    Console.WriteLine("RACE MEMORY 24H ACCELERATED STRESS");
    Console.WriteLine($"Snapshots: {totalTicks:N0}; car updates: {(long)totalTicks * cars:N0}; simulated laps: {targetLaps}");
    Console.WriteLine($"Elapsed: {stopwatch.Elapsed.TotalSeconds:0.000} s; throughput: {totalTicks / Math.Max(.001, stopwatch.Elapsed.TotalSeconds):N0} snapshots/s");
    Console.WriteLine($"Private memory before/after GC: {privateBefore / 1024d / 1024d:0.0} MB -> {privateAfter / 1024d / 1024d:0.0} MB");
    Console.WriteLine($"Store retained estimate: {final.ApproximateRetainedBytes / 1024d / 1024d:0.0} MB");
    Console.WriteLine($"At 100 laps: {JsonSerializer.Serialize(atOneHundredLaps)}");
    Console.WriteLine($"At 750 laps: {JsonSerializer.Serialize(final)}");
    if (failures.Count == 0)
    {
        Console.WriteLine("PASS: every retained collection stayed within its configured bound.");
        return 0;
    }
    Console.WriteLine($"FAIL: {string.Join(", ", failures)}");
    return 1;
}

static void True(bool value, string message) { if (!value) throw new Exception(message); }
static void Equal<T>(T expected, T actual) where T : notnull { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}"); }

static async ValueTask<PositionReplayFrame?> ReadNextPositionFrameAsync(StreamReader reader)
{
    while (await reader.ReadLineAsync() is string line)
    {
        try
        {
            var frame = JsonSerializer.Deserialize<PositionReplayFrame>(line,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (frame is not null) return frame;
        }
        catch (JsonException)
        {
            // A recorder can end with one truncated gzip JSON line after an interrupted session.
        }
    }
    return null;
}

static RaceSnapshot MergePositionFrame(RaceSnapshot template, PositionReplayFrame frame)
{
    var known = template.Opponents.ToDictionary(opponent => opponent.CarIndex);
    var opponents = frame.Cars
        .Where(car => known.ContainsKey(car.CarIndex))
        .Select(car => known[car.CarIndex] with
        {
            Lap = car.Lap,
            LapDistance = car.LapDistance,
            TrackSurface = car.TrackSurface,
            OnPitRoad = car.OnPitRoad,
            Position = car.Position,
            ClassPosition = car.ClassPosition,
            ClassId = car.ClassId
        })
        .ToArray();
    return template with
    {
        Timestamp = frame.Timestamp,
        DataAge = TimeSpan.Zero,
        SessionTimeSeconds = frame.SessionTimeSeconds,
        PlayerCarIndex = frame.PlayerCarIndex,
        Lap = frame.Lap,
        LapDistance = frame.LapDistance,
        SpeedMs = frame.SpeedMs,
        Brake = frame.Brake,
        BrakeAbsActive = frame.BrakeAbsActive,
        SessionFlags = frame.SessionFlags ?? template.SessionFlags,
        TrackSurface = frame.TrackSurface,
        OnPitRoad = frame.OnPitRoad,
        Opponents = opponents
    };
}

sealed class FakeProvider(string answer, AiQueryPlan? queryPlan = null, TimeSpan? formatDelay = null) : IAiProvider
{
    public string Name => "Fake";
    public bool IsCloud => true;
    public AiRequest? LastRequest { get; private set; }
    public AiQueryPlanRequest? LastPlanRequest { get; private set; }
    public int PlanCallCount { get; private set; }
    public int FormatCallCount { get; private set; }
    public Task<IntentDecision> DetectIntentAsync(string question, CancellationToken cancellationToken = default) =>
        Task.FromResult(new IntentDecision(EngineerIntent.Unknown, null, 0, Name));
    public Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request, CancellationToken cancellationToken = default)
    {
        LastPlanRequest = request;
        PlanCallCount++;
        return Task.FromResult(queryPlan ?? new AiQueryPlan(EngineerIntent.Unknown, null, [], null, 0, Name));
    }
    public async Task<string> FormatAnswerAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        FormatCallCount++;
        if (formatDelay is { } delay)
            await Task.Delay(delay, cancellationToken);
        return answer;
    }
}

sealed class StaticResponseHandler(string responseBody) : HttpMessageHandler
{
    public string? LastRequestUri { get; private set; }
    public string? LastAuthorization { get; private set; }
    public string? LastRequestBody { get; private set; }
    public int RequestCount { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        LastRequestUri = request.RequestUri?.ToString();
        LastAuthorization = request.Headers.Authorization?.ToString();
        LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
        };
    }
}

sealed class StreamingFakeProvider(string answer) : IAiProvider, IStreamingAiProvider
{
    public string Name => "Streaming fake";
    public bool IsCloud => true;
    public int StreamingPlanCalls { get; private set; }
    public AiQueryPlanRequest? LastPlanRequest { get; private set; }
    public Task<IntentDecision> DetectIntentAsync(string question, CancellationToken cancellationToken = default) =>
        Task.FromResult(new IntentDecision(EngineerIntent.FuelStatus, null, .8, Name));
    public Task<AiQueryPlan> PlanQueryAsync(AiQueryPlanRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AiQueryPlan(EngineerIntent.FuelStatus, null, [], answer, .8, Name));
    public async Task<AiQueryPlan> PlanQueryStreamingAsync(
        AiQueryPlanRequest request,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken = default)
    {
        StreamingPlanCalls++;
        LastPlanRequest = request;
        var end = answer.IndexOf(". ", StringComparison.Ordinal) + 1;
        await sentenceReady(new(answer[..end], true, 10, 20));
        return new(EngineerIntent.FuelStatus, null, [], answer, .8, Name,
            FirstTokenMilliseconds: 10, FirstSentenceMilliseconds: 20);
    }
    public Task<string> FormatAnswerAsync(AiRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(answer);
    public async Task<string> FormatAnswerStreamingAsync(
        AiRequest request,
        Func<AiStreamSentence, ValueTask> sentenceReady,
        CancellationToken cancellationToken = default)
    {
        var end = answer.IndexOf(". ", StringComparison.Ordinal) + 1;
        await sentenceReady(new(answer[..end], true, 10, 20));
        return answer;
    }
}

sealed class StreamingResponseHandler(string responseBody) : HttpMessageHandler
{
    public string? LastRequestBody { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var content = new StringContent(responseBody, Encoding.UTF8);
        content.Headers.ContentType = new("text/event-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}

sealed class SequenceTelemetrySource(IEnumerable<RaceSnapshot?> snapshots, bool isConnected) : ITelemetrySource
{
    private readonly Queue<RaceSnapshot?> _snapshots = new(snapshots);
    public bool IsConnectedValue { get; set; } = isConnected;
    public int ReadCount { get; private set; }
    public string Name => "Test telemetry";
    public bool IsConnected => IsConnectedValue;
    public ValueTask<RaceSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadCount++;
        return ValueTask.FromResult(_snapshots.TryDequeue(out var snapshot) ? snapshot : null);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

sealed class MemoryPitBenchmarkStore : IPitBenchmarkStore
{
    public IReadOnlyList<PitBenchmarkRecord> Records { get; private set; } = [];
    public IReadOnlyList<PitBenchmarkRecord> Load() => Records;
    public bool Save(IReadOnlyList<PitBenchmarkRecord> records)
    {
        Records = records.ToArray();
        return true;
    }
}

sealed record PositionReplayFrame(
    DateTimeOffset Timestamp,
    double? SessionTimeSeconds,
    int PlayerCarIndex,
    int Lap,
    double LapDistance,
    double? SpeedMs,
    int? TrackSurface,
    bool OnPitRoad,
    IReadOnlyList<PositionReplayCar> Cars,
    double? Brake = null, bool? BrakeAbsActive = null, int? SessionFlags = null);

sealed record PositionReplayCar(
    int CarIndex,
    int Lap,
    double LapDistance,
    int? TrackSurface,
    bool OnPitRoad,
    int Position,
    int ClassPosition,
    int? ClassId);

sealed record HistoricalSttEvent(
    DateTimeOffset Timestamp,
    string Outcome,
    string? Question,
    string? OldAnswer,
    double? Confidence);

sealed record HistoricalButtonReportEvent(
    DateTimeOffset Timestamp,
    string? OldAnswer,
    string Outcome);
