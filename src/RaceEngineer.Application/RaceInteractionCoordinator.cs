using System.Diagnostics;
using RaceEngineer.Core;

namespace RaceEngineer.Application;

public sealed record PreparedSituationReport(
    SituationReport Report,
    SituationReportWording Wording,
    TimeSpan TotalLatency,
    RaceSnapshot SourceSnapshot);

/// <summary>
/// Application-layer use cases shared by typed questions, PTT, the F10 report
/// and automatic reports. UI and audio adapters may invoke these operations,
/// but event selection and model validation remain outside the WPF window.
/// </summary>
public sealed class RaceInteractionCoordinator : IAsyncDisposable
{
    private readonly IRaceDatabase? _database;
    private readonly RaceRadioQuery? _radio;
    private IRaceQueryProvider? _online;
    public string? DatabaseWarning => _database?.Warning;
    public bool OnlineQueryEnabled => _online != null && _radio != null;
    public ValueTask DisposeAsync() => _database?.DisposeAsync() ?? ValueTask.CompletedTask;
    public void Disconnect()
    {
        if (_database?.Version is null) return;
        _database.Disconnect();
        _strategy.ResetSession();
        _situationReports.ResetSession();
        _pttSituationReports.ResetSession();
        ClearDriverConversation();
    }
    private readonly LocalIntentRouter _router;
    private readonly StrategyEngine _strategy;
    private readonly SituationReportEngine _situationReports;
    private readonly SituationReportEngine _pttSituationReports;
    private readonly RaceEngineerOrchestrator _orchestrator;
    private string? _observedSessionKey;
    private int? _observedLap;

    public RaceInteractionCoordinator(
        Func<RaceSnapshot?> latestSnapshot,
        StrategyEngine? strategy = null,
        LocalIntentRouter? router = null,
        IAiProvider? provider = null,
        IRaceDatabase? database = null)
    {
        _router = router ?? new LocalIntentRouter();
        _strategy = strategy ?? new StrategyEngine();
        _situationReports = new SituationReportEngine(_strategy);
        _pttSituationReports = new SituationReportEngine(_strategy);
        _orchestrator = new RaceEngineerOrchestrator(
            _strategy,
            _router,
            provider ?? new LocalTemplateAiProvider(_router),
            latestSnapshot);
        _database = database;
        _online = provider as IRaceQueryProvider;
        if (database != null)
        {
            _strategy.AttachHistory(database);
            _radio = new(database, _strategy, _orchestrator, latestSnapshot, _situationReports.RemindOnRearGap);
        }
    }

    public event Action<ModelExchangeTrace>? ModelExchangeLogged
    {
        add => _orchestrator.ModelExchangeLogged += value;
        remove => _orchestrator.ModelExchangeLogged -= value;
    }

    public IAiProvider CreateLocalProvider() => new LocalTemplateAiProvider(_router);

    public IntentDecision DetectLocalIntent(string question) => _router.Detect(question);

    public bool ShouldConsultSemanticIntent(string question, IntentDecision ruleDecision) =>
        _router.ShouldConsultSemantic(question, ruleDecision);

    public IntentDecision ResolveSemanticIntent(
        string question,
        IntentDecision ruleDecision,
        IReadOnlyList<SemanticIntentCandidate> candidates,
        bool accepted) =>
        _router.ResolveSemanticCandidates(question, ruleDecision, candidates, accepted);

    public IntentDecision FinalizeIntentDecision(
        string question,
        IntentDecision ruleDecision,
        bool useModelForWording = true) =>
        !useModelForWording || !_router.ShouldConsultSemantic(question, ruleDecision)
            ? _router.ResolveSemantic(question, ruleDecision, semanticDecision: null)
            : new(EngineerIntent.Unknown, null, 0, "local-semantic-unavailable");

    public void SetProvider(IAiProvider provider)
    {
        _online = provider as IRaceQueryProvider;
        _orchestrator.SetProvider(provider);
        _radio?.Clear();
    }
    public void ClearClarification() => _orchestrator.ClearClarification();
    public void ClearDriverConversation()
    {
        _orchestrator.ResetDriverConversation();
        _radio?.Clear();
    }

    public void SetCornerReferencePreference(bool useTurnNumbers) =>
        _strategy.UseCornerTurnNumbers = useTurnNumbers;

    public void ObserveHighFrequency(RaceSnapshot snapshot) => _strategy.ObserveCornerSegments(snapshot);

    public void Observe(RaceSnapshot snapshot)
    {
        var priorRun = _database?.Version?.Run;
        _database?.Observe(snapshot);
        if (priorRun != null && priorRun != _database?.Version?.Run) _strategy.ResetSession();
        var sessionKey = RaceScope.Key(snapshot);
        if (_observedSessionKey is not null &&
            (!string.Equals(_observedSessionKey, sessionKey, StringComparison.Ordinal) || snapshot.Lap < _observedLap ||
             priorRun != _database?.Version?.Run))
        {
            ClearDriverConversation();
            _situationReports.ResetSession();
            _pttSituationReports.ResetSession();
        }
        _observedSessionKey = sessionKey;
        _observedLap = snapshot.Lap;
        _orchestrator.Observe(snapshot);
    }

    public async Task<EngineerReply> AnswerDriverQuestionAsync(
        string question,
        RaceSnapshot snapshot,
        bool useModelForWording,
        string language,
        CancellationToken cancellationToken = default,
        Action? modelRequestStarting = null,
        IntentDecision? resolvedDecision = null,
        Action<AiStreamSentence>? streamedSentenceReady = null,
        Action<Task>? secondTurnStarted = null)
    {
        // The UI/PTT path supplies its already-finalized decision. Direct callers still
        // receive one local resolution here, without making the orchestrator repeat it.
        var rule = resolvedDecision ?? _router.Detect(question);
        if (rule.Intent==EngineerIntent.Cancel) ClearDriverConversation();
        if (rule.Intent==EngineerIntent.Repeat && useModelForWording && OnlineQueryEnabled &&
            _radio?.Repeat(snapshot,language) is { } repeated) return repeated;
        if (useModelForWording && _radio is not null && _online is { } model &&
            rule.Intent is not (EngineerIntent.SituationReport or EngineerIntent.Cancel or EngineerIntent.Repeat))
            return await _radio.AnswerAsync(model, question, snapshot, language, rule, modelRequestStarting, cancellationToken, secondTurnStarted);
        var decision = resolvedDecision ?? FinalizeIntentDecision(question, rule, useModelForWording);
        if (decision.Intent != EngineerIntent.SituationReport)
            return await _orchestrator.AskAsync(question, snapshot, useModelForWording, language, cancellationToken,
                modelRequestStarting, decision, streamedSentenceReady);

        _orchestrator.ClearReportFollowUp();
        _orchestrator.ClearClarification();
        var timer = Stopwatch.StartNew();
        var report = _pttSituationReports.Build(snapshot, language);
        var wording = await _orchestrator.PhraseSituationReportAsync(
            report, snapshot, useModelForWording, language, cancellationToken, "ptt_situation_report",
            streamedSentenceReady);
        var confidence = report.SelectedItems.Count == 0
            ? report.Warnings.Count == 0 ? 1d : 0d
            : report.SelectedItems.Average(item => item.Confidence);
        var result = new ToolResult(
            "get_situation_report",
            new Dictionary<string, object?>
            {
                ["race_phase"] = report.RacePhase,
                ["selected_event_count"] = report.SelectedItems.Count,
                ["selected_event_types"] = report.SelectedItems.Select(item => item.EventType).ToArray()
            },
            [new Evidence("Race phase", report.RacePhase), new Evidence("Selected events", report.SelectedItems.Count.ToString())],
            snapshot.Timestamp,
            confidence,
            report.Warnings);
        return new EngineerReply(question, wording.Answer, decision, result, timer.Elapsed, wording.UsedCloudModel)
        {
            ModelFailure = wording.ModelFailure
        };
    }

    public VoiceQueryTelemetry BuildVoiceQuery(string requestId, RaceSnapshot snapshot, string language) =>
        _orchestrator.BuildVoiceQuery(requestId, snapshot, language);

    public async Task<PreparedSituationReport> PrepareSituationReportAsync(
        RaceSnapshot snapshot,
        bool useModelForWording,
        string language,
        bool automatic,
        string interactionMode,
        CancellationToken cancellationToken = default,
        Action<AiStreamSentence>? streamedSentenceReady = null)
    {
        var timer = Stopwatch.StartNew();
        var report = automatic
            ? _situationReports.BuildAutomatic(snapshot, language)
            : _situationReports.Build(snapshot, language);
        var wording = await _orchestrator.PhraseSituationReportAsync(
            report,
            snapshot,
            useModelForWording,
            language,
            cancellationToken,
            interactionMode,
            streamedSentenceReady);
        return new(report, wording, timer.Elapsed, snapshot);
    }

    public Task<SituationReportWording> PhraseSituationReportAsync(
        SituationReport report,
        RaceSnapshot snapshot,
        bool useModelForWording,
        string language,
        string interactionMode,
        CancellationToken cancellationToken = default,
        Action<AiStreamSentence>? streamedSentenceReady = null) =>
        _orchestrator.PhraseSituationReportAsync(
            report,
            snapshot,
            useModelForWording,
            language,
            cancellationToken,
            interactionMode,
            streamedSentenceReady);

    public void RecordExternalPttTurn(string transcript, RaceSnapshot snapshot) =>
        _orchestrator.RecordExternalPttTurn(transcript, snapshot);

    public void RecordPresentedReport(SituationReport report, RaceSnapshot snapshot) =>
        _orchestrator.RecordPresentedReport(report, snapshot);

    public void RecordExternalExchange(
        string interactionMode,
        string stage,
        string provider,
        string requestJson,
        string? responseText,
        string outcome,
        TimeSpan elapsed) =>
        _orchestrator.RecordExternalExchange(
            interactionMode,
            stage,
            provider,
            requestJson,
            responseText,
            outcome,
            elapsed);
}
