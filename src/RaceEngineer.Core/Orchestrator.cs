using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public sealed record SituationReportWording(
    string Answer,
    bool UsedCloudModel,
    string? ModelFailure,
    TimeSpan ModelLatency);

public sealed record ModelExchangeTrace(
    DateTimeOffset TimestampUtc,
    string InteractionMode,
    string Stage,
    string Provider,
    string RequestJson,
    string? ResponseText,
    string Outcome,
    double ElapsedMilliseconds);

public sealed class RaceEngineerOrchestrator
{
    private readonly StrategyEngine _strategy;
    private readonly LocalIntentRouter _localRouter;
    private IAiProvider _provider;
    private readonly AiNumberValidator _numberValidator = new();
    private EngineerReply? _lastReply;
    private readonly Queue<PttContextTurn> _pttContext = new();
    private readonly ReportFollowUpContext _reportFollowUp = new();
    private readonly ClarificationDialogue _clarification = new();
    private string? _pttSessionKey;
    private readonly Func<RaceSnapshot?>? _latestSnapshot;
    private readonly Func<DateTimeOffset> _utcNow;
    public event Action<ModelExchangeTrace>? ModelExchangeLogged;
    public RaceEngineerOrchestrator(StrategyEngine strategy, LocalIntentRouter localRouter, IAiProvider provider,
        Func<RaceSnapshot?>? latestSnapshot = null, Func<DateTimeOffset>? utcNow = null)
    { _strategy = strategy; _localRouter = localRouter; _provider = provider; _latestSnapshot = latestSnapshot; _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow); }
    public void SetProvider(IAiProvider provider) => _provider = provider;
    public void Observe(RaceSnapshot snapshot) => _strategy.Observe(snapshot);

    public void RecordPresentedReport(SituationReport report, RaceSnapshot snapshot) =>
        _reportFollowUp.Present(report, snapshot, _utcNow());

    public void ClearReportFollowUp() => _reportFollowUp.Clear();
    public void ClearClarification() => _clarification.Clear();
    public void ResetDriverConversation()
    {
        _lastReply = null;
        ClearPttContext();
        _reportFollowUp.Clear();
    }

    public VoiceQueryTelemetry BuildVoiceQuery(string requestId, RaceSnapshot snapshot, string language)
    {
        var specifications = new (string Key, EngineerIntent Intent, PaceMode? Mode)[]
        {
            ("fuel", EngineerIntent.FuelStatus, null),
            ("refuel_amount", EngineerIntent.RefuelAmount, null),
            ("session_remaining", EngineerIntent.SessionRemaining, null),
            ("session_status", EngineerIntent.SessionStatus, null),
            ("personal_sector_trend", EngineerIntent.PersonalSectorTrend, null),
            ("brake_bias", EngineerIntent.BrakeBias, null),
            ("rear_wing", EngineerIntent.RearWing, null),
            ("top_speed", EngineerIntent.TopSpeed, null),
            ("incident_status", EngineerIntent.IncidentStatus, null),
            ("session_debrief", EngineerIntent.SessionDebrief, null),
            ("stint_status", EngineerIntent.StintStatus, null),
            ("pace_race", EngineerIntent.PaceTarget, PaceMode.Race),
            ("pace_push", EngineerIntent.PaceTarget, PaceMode.Push),
            ("pace_save", EngineerIntent.PaceTarget, PaceMode.Save),
            ("car_ahead", EngineerIntent.CarAhead, null),
            ("car_behind", EngineerIntent.CarBehind, null),
            ("relative_pace_ahead", EngineerIntent.RelativePaceAhead, null),
            ("relative_pace_behind", EngineerIntent.RelativePaceBehind, null),
            ("can_finish", EngineerIntent.CanFinish, null),
            ("can_stay_out", EngineerIntent.CanStayOut, null),
            ("should_pit", EngineerIntent.ShouldPit, null),
            ("position", EngineerIntent.ClassPosition, null),
            ("pit_window", EngineerIntent.PitWindow, null),
            ("box_now", EngineerIntent.BoxNow, null),
            ("weather", EngineerIntent.Weather, null),
            ("wind", EngineerIntent.Wind, null),
            ("corners_ahead", EngineerIntent.CornersAhead, null),
            ("corners_behind", EngineerIntent.CornersBehind, null),
            ("tyres", EngineerIntent.TyreRecommendation, null),
            ("tyre_pace", EngineerIntent.TyrePaceComparison, null),
            ("tyre_switch", EngineerIntent.TyreSwitchPace, null),
            ("repairs", EngineerIntent.Repairs, null),
            ("identity", EngineerIntent.EngineerIdentity, null)
        };
        var decisions = specifications.Select(x =>
            new IntentDecision(x.Intent, x.Mode, 1, "local-precompute")).ToArray();
        var results = _strategy.ExecuteManyPreservingModes(decisions, snapshot);
        var tools = specifications.ToDictionary(
            x => x.Key,
            x =>
            {
                var result = results[(x.Intent, x.Mode)];
                return new VoiceToolBundle(x.Intent.ToString(), x.Mode?.ToString(), AiRequestFactory.ToAiToolResult(result), AiRequestFactory.CreateAllowedNumbers(result));
            },
            StringComparer.OrdinalIgnoreCase);
        return new(ContractVersions.VoiceTelemetry, requestId, language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh-CN",
            snapshot.Timestamp, AiRequestFactory.CreateRaceContext(snapshot), tools, CurrentConversationContext(snapshot));
    }

    public EngineerReply? TryLocalDialogue(string originalQuestion, RaceSnapshot snapshot, string language,
        string? priorTopic, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var question = QueryToolScope.CurrentTopicQuestion(originalQuestion);
        if (IncidentQuery.IsQuestion(question))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClearPttContext();
            _clarification.Clear();
            _reportFollowUp.Clear();
            var incident = IncidentQuery.Build(EffectiveLatestSnapshot(snapshot), question);
            var incidentReply = new EngineerReply(originalQuestion, LocalTemplateAiProvider.Format(incident, language),
                new(EngineerIntent.IncidentStatus, null, 1, "explicit-incident-query"), incident, sw.Elapsed, false);
            _lastReply = incidentReply;
            return incidentReply;
        }
        var driverDialogue = _strategy.DriverFeedback.Resolve(question, snapshot, _utcNow(), language, priorTopic);
        if (driverDialogue is not null)
        {
            _clarification.Clear();
            _reportFollowUp.Clear();
            _pttContext.Clear();
            cancellationToken.ThrowIfCancellationRequested();
            var dialogueReply = new EngineerReply(question, driverDialogue.Fallback,
                new(EngineerIntent.DriverFeedback, null, 1, "driver-dialogue"), driverDialogue.Result, sw.Elapsed, false);
            _lastReply = dialogueReply;
            return dialogueReply;
        }
        return null;
    }

    public async Task<EngineerReply> AskAsync(string question, RaceSnapshot snapshot, bool useModelForWording, string language = "zh-HK",
        CancellationToken cancellationToken = default, Action? modelRequestStarting = null,
        IntentDecision? resolvedDecision = null,
        Action<AiStreamSentence>? streamedSentenceReady = null)
    {
        var sw = Stopwatch.StartNew();
        var originalQuestion = question;
        var dialogueContext = CurrentConversationContext(snapshot);
        _strategy.Observe(snapshot);
        if (TryLocalDialogue(question, snapshot, language, dialogueContext.LastOrDefault()?.Topic, cancellationToken) is { } local)
            return local;
        question = QueryToolScope.CurrentTopicQuestion(question);
        var clarificationReply = _clarification.Resolve(question, snapshot, _utcNow());
        if (clarificationReply.Expired)
            return ClarificationReply(question, language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? "That clarification expired. Please repeat the full question."
                : "剛才的追問已失效，請重新說完整問題。", snapshot, sw.Elapsed, false);
        if (clarificationReply.Question is string repeatedQuestion)
            return ClarificationReply(question, repeatedQuestion, snapshot, sw.Elapsed, false);
        if (clarificationReply.ToolKey is string clarifiedTool)
        {
            resolvedDecision = DecisionForTool(clarifiedTool);
            _reportFollowUp.Clear();
        }
        var reportReference = _reportFollowUp.Resolve(question, snapshot, _utcNow());
        _reportFollowUp.Clear();
        if (reportReference is { } reference)
        {
            if (!ReportRearStillMatches(reference.CarIndex, EffectiveLatestSnapshot(snapshot)))
                return ReportReferenceUnavailable(originalQuestion, snapshot, language, sw.Elapsed);
            question = reference.Question;
            resolvedDecision = null;
            // Validate identity again after the model returns, before any audio is emitted.
            streamedSentenceReady = null;
        }
        var context = CurrentConversationContext(snapshot);
        if (clarificationReply.ToolKey is null && PttCorrectionResolver.IsCorrection(question))
        {
            var corrected = context.Count > 0 && _lastReply is not null
                ? PttCorrectionResolver.Resolve(question, _lastReply.Question) : null;
            if (corrected is null)
            {
                var clarification = language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                    ? "Please repeat the full question with the car you mean."
                    : "請連同要問的車輛，重新說一次完整問題。";
                return new(question, clarification, new(EngineerIntent.Unknown, null, 0, "correction-clarification"),
                    new("correction_clarification", new Dictionary<string, object?>(), [], snapshot.Timestamp, 0, []), sw.Elapsed, false);
            }
            question = corrected;
            resolvedDecision = null;
        }
        if (LocalIntentRouter.IsFinishingPositionQuestion(question))
        {
            ClearPttContext();
            var unavailable = new ToolResult("finishing_position_unavailable",
                new Dictionary<string, object?> { ["status"] = "unsupported_prediction" }, [], snapshot.Timestamp, 0, []);
            return new(originalQuestion, language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                    ? "I can't reliably predict your finishing position yet. I can check whether you can catch the car ahead."
                    : "目前還無法可靠預測完賽名次，可以判斷你能否追上前車。",
                new(EngineerIntent.Unknown, null, 0, "unsupported-finishing-position"), unavailable, sw.Elapsed, false);
        }
        var ambiguousFollowUp = LocalIntentRouter.IsContextualFollowUp(question) ||
            context.LastOrDefault()?.Topic == "top_speed" && TopSpeedQuery.IsLapFollowUp(question);
        // Application callers pass the single finalized PTT decision. The fallback keeps
        // this public API safe for direct callers while resolving locally only once.
        var localDecision = resolvedDecision ??
            _localRouter.ResolveSemantic(question, _localRouter.Detect(question), semanticDecision: null);
        var playerGapQuery = ClassFieldQueryService.TryGetPlayerGapClassPosition(question, out var playerGapPosition);
        if (playerGapQuery && localDecision.Intent is EngineerIntent.Unknown or EngineerIntent.ClassFieldQuery)
            localDecision = localDecision with { Intent = EngineerIntent.ClassFieldQuery };
        var driverActionFollowUp = LocalIntentRouter.IsDriverActionFollowUp(question);
        if (driverActionFollowUp)
            localDecision = ResolveFollowUp(context.LastOrDefault(), question) ??
                new(EngineerIntent.Unknown, null, 0, "context-required");
        if (driverActionFollowUp && localDecision.Intent == EngineerIntent.Unknown)
            return new(originalQuestion, language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                    ? "What would you like to assess: the car ahead, fuel, or tyres?"
                    : "你想了解前車、燃油，還是輪胎方面的情況？",
                localDecision, new("context_required", new Dictionary<string, object?>(), [], snapshot.Timestamp, 0, []),
                sw.Elapsed, false);
        var decision = localDecision;
        var hasCarContext = context.LastOrDefault()?.TargetReference is "car_ahead" or "car_behind" or "class_field_car";
        var independentTopic = QueryToolScope.ExplicitTools(question).Any(key => key is not "car_ahead" and not "car_behind" and
            not "relative_pace_ahead" and not "relative_pace_behind" and not "corners_ahead" and not "corners_behind");
        var unresolvedReference = !independentTopic && !hasCarContext && clarificationReply.ToolKey is null &&
            Regex.IsMatch(question.ToLowerInvariant(), @"\b(he|him|his|that car)\b|他|佢|那台|那輛|那辆") &&
            !Regex.IsMatch(question.ToLowerInvariant(), @"ahead|behind|front|rear|mirror|leader|\bp\s*\d|#\s*\d|car\s+(?:number\s*)?\d|前車|前车|前面|後車|后车|後面|后面|鏡子|镜子|後視鏡|后视镜|第.+名|車號|车号|領先|领先");
        if (unresolvedReference) localDecision = decision = new(EngineerIntent.Unknown, null, 0, "unresolved-reference");
        var subjectClarification = unresolvedReference ? SubjectClarification(question, language) : null;
        if (decision.Intent == EngineerIntent.Cancel)
        {
            ClearPttContext();
            var cancelled = _strategy.Execute(decision, snapshot);
            return new(question, LocalTemplateAiProvider.Format(cancelled, language), decision, cancelled, sw.Elapsed, false);
        }
        if (decision.Intent == EngineerIntent.Repeat && _lastReply is not null) return _lastReply with { TotalLatency = sw.Elapsed };
        if (ambiguousFollowUp && ResolveFollowUp(context.LastOrDefault(), question) is IntentDecision contextualDecision &&
            (decision.Intent == EngineerIntent.Unknown ||
             contextualDecision.Intent == EngineerIntent.TopSpeed && TopSpeedQuery.IsLapFollowUp(question) ||
             contextualDecision.Intent is EngineerIntent.CornersAhead or EngineerIntent.CornersBehind ||
             decision.Intent == EngineerIntent.Weather && contextualDecision.Intent == EngineerIntent.TyreRecommendation ||
             decision.Intent == EngineerIntent.CarAhead && contextualDecision.Intent == EngineerIntent.RelativePaceAhead ||
             decision.Intent == EngineerIntent.CarBehind && contextualDecision.Intent == EngineerIntent.RelativePaceBehind ||
             decision.Intent == EngineerIntent.PaceTarget && contextualDecision.Intent is EngineerIntent.RelativePaceAhead or EngineerIntent.RelativePaceBehind))
            decision = contextualDecision;
        localDecision = decision;
        var adjacentActionFollowUp = driverActionFollowUp && decision.Intent is
            EngineerIntent.RelativePaceAhead or EngineerIntent.RelativePaceBehind;
        AiQueryPlan? queryPlan = null;
        var usedModel = false;
        string? modelFailure = null;
        IReadOnlyDictionary<string, AiToolResult>? planningTools = null;
        AiQueryPlanRequest? planningRequest = null;
        IReadOnlyList<AllowedNumber>? sentAllowedNumbers = null;
        IReadOnlyList<string> selectedToolKeys = [];
        var queryPlanSelectionValid = true;
        var classFieldPlanAugmented = false;
        var compoundQuestion = IsCompoundToolQuestion(question);
        // A semantic class alone cannot supply car selections, multiple requested
        // metrics or an unresolved conversational reference. Those still need a plan.
        var locallyResolved = decision.Intent is not EngineerIntent.Unknown and not EngineerIntent.ClassFieldQuery &&
                              !IsSuspectedPositionTranscription(question) &&
                              (!compoundQuestion || decision.Intent == EngineerIntent.RefuelAmount && QueryToolScope.ExplicitTools(question).Count <= 1) &&
                              (!ambiguousFollowUp || decision.Source is "ptt-context" or "ptt-clarification")
            ? decision
            : null;
        var explicitDimensions = QueryToolScope.ExplicitTools(question);
        var semanticIntentResolved = decision.Source == "local-semantic" &&
                                     decision.Intent != EngineerIntent.Unknown &&
                                     !IsSuspectedPositionTranscription(question) && !ambiguousFollowUp &&
                                     (explicitDimensions.Count < 2 || PrimaryToolKey(decision.Intent, decision.PaceMode) is { } semanticKey && explicitDimensions.Contains(semanticKey));
        // Resolving an intent locally does not disable provider wording. For a
        // single tool, LocalIntentHint locks classification while Poe phrases it.
        if (useModelForWording && _provider is not LocalTemplateAiProvider)
        {
            var classificationQuestion = ambiguousFollowUp && context.LastOrDefault() is AiConversationTurn prior
                ? $"Previous topic: {prior.Topic}. Current follow-up: {question}"
                : question;
            var requestIntentHint = semanticIntentResolved ? decision.Intent : locallyResolved?.Intent ??
                (decision.Intent == EngineerIntent.ClassFieldQuery ? EngineerIntent.ClassFieldQuery : null);
            var candidateIntents = QueryToolScope.CandidateIntents(question, decision);
            planningTools = decision.Intent == EngineerIntent.ClassFieldQuery
                ? new Dictionary<string, AiToolResult>(StringComparer.OrdinalIgnoreCase)
                : BuildPlanningTools(snapshot, locallyResolved, candidateIntents, language, question);
            if (adjacentActionFollowUp)
            {
                // Keep the subject, but expose the evidence needed for the new
                // request purpose instead of repeating the previous fact query.
                var actionIntents = new HashSet<EngineerIntent>
                {
                    decision.Intent, EngineerIntent.PaceTarget,
                    decision.Intent == EngineerIntent.RelativePaceAhead ? EngineerIntent.CornersAhead : EngineerIntent.CornersBehind
                };
                planningTools = BuildPlanningTools(snapshot, candidateIntents: actionIntents, language: language, question: question)
                    .Where(pair => pair.Key is not "pace_push" and not "pace_save")
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            }
            if (subjectClarification is not null)
                planningTools = planningTools.Where(item => subjectClarification.Options.Any(option => option.ToolKey == item.Key))
                    .ToDictionary(item => item.Key, item => item.Value);
            var requiredTools = ResolveRequiredToolKeys(question, planningTools).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (ambiguousFollowUp && decision.Intent != EngineerIntent.Unknown && PrimaryToolKey(decision.Intent, decision.PaceMode) is string contextualTool &&
                planningTools.ContainsKey(contextualTool))
                requiredTools.Add(contextualTool);
            planningRequest = AiRequestFactory.CreateQueryPlan(classificationQuestion, snapshot, language, planningTools,
                context.Count > 0 ? context : null,
                requestIntentHint,
                requiredTools.ToArray(),
                allowClassField: candidateIntents is null || candidateIntents.Contains(EngineerIntent.ClassFieldQuery) ||
                    decision.Intent == EngineerIntent.ClassFieldQuery || ClassFieldQueryService.ExplicitClassPositions(question).Count > 0 ||
                    Regex.IsMatch(question, @"leader|leading.*class|fastest|quickest|all cars|領先|领先|最快|全部車|全部车|所有車|所有车", RegexOptions.IgnoreCase) ||
                    context.LastOrDefault()?.TargetReference == "class_field_car");
            if (subjectClarification is not null)
                planningRequest = planningRequest with { SameClassCars = [], AllowedMetrics = [],
                    ClarificationCandidates = subjectClarification.Options };
            if (locallyResolved is not null)
                sentAllowedNumbers = planningRequest.AllowedNumbers.Values.SelectMany(numbers => numbers).ToArray();
            var detectionPayload = JsonSerializer.Serialize(planningRequest);
            var detectionTimer = Stopwatch.StartNew();
            try
            {
                modelRequestStarting?.Invoke();
                if (_provider is IStreamingAiProvider streamingProvider && locallyResolved is not null &&
                    streamedSentenceReady is not null && planningTools.Count == 1)
                {
                    var sentTool = planningTools.Values.Single();
                    var authoritativeResult = new ToolResult(
                        sentTool.ToolName,
                        sentTool.Fields,
                        [],
                        snapshot.Timestamp,
                        sentTool.Confidence,
                        sentTool.Warnings);
                    queryPlan = await streamingProvider.PlanQueryStreamingAsync(
                        planningRequest,
                        streamed =>
                        {
                            var validation = _numberValidator.Validate(streamed.Text, sentAllowedNumbers ?? [],
                                AiRequestFactory.CreateAllowedDriverNames(sentTool));
                            if (IsAnswerLanguageCompatible(streamed.Text, planningRequest.Language) &&
                                validation.IsValid && AdjacentCarNamingPolicy.Allows(question, streamed.Text, [sentTool]) &&
                                IsAuthoritativeActionConsistent(streamed.Text, authoritativeResult))
                            {
                                PublishModelExchange("ptt_question", "stream_first_sentence", detectionPayload,
                                    streamed.Text, "validated_early_audio",
                                    TimeSpan.FromMilliseconds(streamed.SentenceReadyMilliseconds));
                                streamedSentenceReady(streamed);
                            }
                            return ValueTask.CompletedTask;
                        },
                        cancellationToken);
                }
                else
                {
                queryPlan = await _provider.PlanQueryAsync(planningRequest, cancellationToken);
                }
                usedModel = true;
                if (queryPlan.Clarification is { } clarification)
                {
                    var failure = ValidateClarification(queryPlan, planningRequest, language);
                    PublishModelExchange("ptt_question", "clarification", detectionPayload,
                        JsonSerializer.Serialize(queryPlan), failure ?? "awaiting_clarification", detectionTimer.Elapsed);
                    if (failure is null)
                    {
                        ClearPttContext();
                        _clarification.Begin(clarification, snapshot, _utcNow());
                        return ClarificationReply(originalQuestion, clarification.Question, snapshot, sw.Elapsed, true);
                    }
                    // A malformed clarification cannot be interpreted as an answer or tool call.
                    throw new InvalidDataException(failure);
                }
                if (subjectClarification is not null)
                    throw new InvalidDataException("Provider guessed an unresolved car instead of asking for clarification");
                queryPlan = QueryToolScope.NormalizeSelection(queryPlan, planningTools);
                queryPlan = ResolveExplicitPairGapPlan(question, queryPlan, planningRequest, out var pairGapResolved);
                queryPlan = ClassFieldPlanBinding.Bind(question, queryPlan, planningRequest, out var followUpAugmented);
                classFieldPlanAugmented = pairGapResolved || followUpAugmented;
                selectedToolKeys = ResolveSelectedToolKeys(queryPlan, planningTools);
                if (queryPlan.SelectedTools is { Count: > 0 })
                {
                    var invalidTools = queryPlan.SelectedTools
                        .Where(key => !planningTools.ContainsKey(key))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    if (invalidTools.Length > 0)
                    {
                        queryPlanSelectionValid = false;
                        modelFailure = "Provider selected unsupported local tools: " + string.Join(", ", invalidTools);
                    }
                }
                var selectionFailure = ValidateQueryPlanSelection(question, queryPlan, planningRequest, selectedToolKeys);
                if (semanticIntentResolved && queryPlan.Intent != decision.Intent)
                    selectionFailure = "Provider changed the accepted E5 intent";
                if (selectionFailure is not null)
                {
                    queryPlanSelectionValid = false;
                    modelFailure = selectionFailure;
                }
                sentAllowedNumbers = SelectedAllowedNumbers(planningRequest, selectedToolKeys);
                var providerTrace = JsonSerializer.Serialize(new
                {
                    rawProviderResponse = queryPlan.RawResponse,
                    parsedPlan = queryPlan with { RawResponse = null }
                });
                PublishModelExchange("ptt_question", "query_and_answer", detectionPayload,
                    providerTrace, queryPlan.Intent == EngineerIntent.Unknown ? "schema_fallback" :
                    queryPlanSelectionValid ? "success" : "selection_fallback", detectionTimer.Elapsed);
                if (queryPlan.Intent == EngineerIntent.Unknown && localDecision.Intent != EngineerIntent.Unknown)
                {
                    decision = localDecision;
                    modelFailure = "Provider returned an unknown intent; local intent fallback used";
                }
                else if (!queryPlanSelectionValid)
                {
                    decision = localDecision;
                    if (decision.Intent == EngineerIntent.Unknown && QueryToolScope.ExplicitTools(question) is { Count: 1 } explicitTools &&
                        QueryToolScope.IntentForKey(explicitTools.Single()) is { } requested &&
                        PrimaryToolKey(requested, null) is { } requestedKey && planningTools.ContainsKey(requestedKey))
                        decision = new(requested, null, .7, "local-request-fallback");
                }
                else
                {
                    decision = locallyResolved is not null || semanticIntentResolved
                        ? decision with { Confidence = queryPlan.Confidence, Source = queryPlan.Source }
                        : new(queryPlan.Intent, queryPlan.PaceMode, queryPlan.Confidence, queryPlan.Source);
                    if (string.IsNullOrWhiteSpace(queryPlan.Answer) && !classFieldPlanAugmented)
                        modelFailure = "Provider returned an empty answer; local template fallback used";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PublishModelExchange("ptt_question", "query_and_answer", detectionPayload, ex.Message,
                    "provider_error", detectionTimer.Elapsed);
                decision = localDecision.Intent == EngineerIntent.Unknown
                    ? new(EngineerIntent.Unknown, null, 0, "provider-error")
                    : localDecision;
                modelFailure = $"{ex.GetType().Name}: {ex.Message}";
            }
        }
        if (subjectClarification is not null)
        {
            ClearPttContext();
            _clarification.Begin(subjectClarification, snapshot, _utcNow());
            return ClarificationReply(originalQuestion, subjectClarification.Question, snapshot, sw.Elapsed, false)
                with { ModelFailure = modelFailure };
        }
        var currentSnapshot = EffectiveLatestSnapshot(snapshot);
        if (reportReference is { } usedReference && !ReportRearStillMatches(usedReference.CarIndex, currentSnapshot))
            return ReportReferenceUnavailable(originalQuestion, currentSnapshot, language, sw.Elapsed);
        var localSituation = decision.Intent == EngineerIntent.SituationReport
            ? new SituationReportEngine(_strategy).Build(currentSnapshot, language) : null;
        var result = localSituation is not null ? SituationTool(localSituation, currentSnapshot, language) : playerGapQuery
            ? ClassFieldQueryService.ExecutePlayerGap(playerGapPosition, currentSnapshot, _utcNow())
            : decision.Intent == EngineerIntent.ClassFieldQuery && queryPlan is not null && queryPlanSelectionValid
            ? ClassFieldQueryService.Execute(queryPlan, currentSnapshot, _utcNow())
            : LocalExplicitQuery.TryExecute(question, currentSnapshot, _utcNow()) ?? _strategy.Execute(decision, currentSnapshot);
        result = TopSpeedQuery.Select(result, question);
        var answer = localSituation?.Answer ?? LocalTemplateAiProvider.Format(result, language);
        if (!classFieldPlanAugmented && queryPlanSelectionValid && queryPlan is not null && queryPlan.Intent != EngineerIntent.Unknown &&
            !string.IsNullOrWhiteSpace(queryPlan.Answer) && queryPlan.Answer.Length <= 320 &&
            !(result.Fields.TryGetValue("telemetry_stale", out var stale) && stale is true))
        {
            var currentSelectedTools = currentSnapshot.DataAge > TimeSpan.FromMilliseconds(500) || selectedToolKeys.Count == 0
                ? new Dictionary<string, AiToolResult>(StringComparer.OrdinalIgnoreCase)
                : SelectPlanningTools(BuildPlanningTools(currentSnapshot, language: language, question: question), selectedToolKeys);
            var currentAllowed = currentSnapshot.DataAge > TimeSpan.FromMilliseconds(500)
                ? []
                : decision.Intent == EngineerIntent.ClassFieldQuery
                    ? AiRequestFactory.CreateAllowedNumbers(result)
                    : currentSelectedTools.Count > 0
                        ? currentSelectedTools.Values.SelectMany(tool => AiRequestFactory.CreateAllowedNumbers(
                            new ToolResult(tool.ToolName, tool.Fields, [], currentSnapshot.Timestamp, tool.Confidence, tool.Warnings))).ToArray()
                        : AiRequestFactory.CreateAllowedNumbers(result);
            var allowed = currentSnapshot.DataAge <= TimeSpan.FromMilliseconds(500) && sentAllowedNumbers is not null
                ? currentAllowed.Concat(sentAllowedNumbers).ToArray()
                : currentAllowed;
            var allowedDriverNames = currentSnapshot.DataAge > TimeSpan.FromMilliseconds(500)
                ? []
                : currentSelectedTools.Values.Append(AiRequestFactory.ToAiToolResult(result))
                    .SelectMany(AiRequestFactory.CreateAllowedDriverNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var validation = _numberValidator.Validate(queryPlan.Answer, allowed, allowedDriverNames);
            var languageValid = IsAnswerLanguageCompatible(queryPlan.Answer, planningRequest?.Language ?? language);
            var authoritativeResults = currentSelectedTools.Values
                .Select(tool => new ToolResult(tool.ToolName, tool.Fields, [], currentSnapshot.Timestamp, tool.Confidence, tool.Warnings))
                .Append(result)
                .GroupBy(tool => tool.ToolName, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();
            if (!languageValid)
                modelFailure = $"Direct model answer rejected; expected {(language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "English" : "Simplified Chinese")} wording";
            else if (!AdjacentCarNamingPolicy.Allows(question, queryPlan.Answer, currentSelectedTools.Values.Append(AiRequestFactory.ToAiToolResult(result))))
                modelFailure = "Direct model answer rejected; unsolicited adjacent-car identity";
            else if (adjacentActionFollowUp && !DriverActionFollowUpPolicy.AddressesRequest(queryPlan.Answer))
                modelFailure = "Direct model answer repeated facts without addressing the driver action request";
            else if (validation.IsValid && authoritativeResults.All(tool => IsAuthoritativeActionConsistent(queryPlan.Answer, tool)))
                answer = queryPlan.Answer.Trim();
            else if (validation.IsValid)
                modelFailure = "Direct model answer contradicted the authoritative local strategy action";
            else
                modelFailure = "Direct model answer rejected; unsupported numbers: " + string.Join(", ", validation.RejectedNumbers);
        }
        if (modelFailure is not null && planningRequest?.RequiredTools is { Count: > 1 } required &&
            decision.Intent != EngineerIntent.ClassFieldQuery && currentSnapshot.DataAge <= TimeSpan.FromMilliseconds(500))
        {
            // A rejected model sentence must not discard another explicitly
            // requested dimension. Rebuild only the locally required facts.
            var fallbackTools = SelectPlanningTools(BuildPlanningTools(currentSnapshot, language: language, question: question), required);
            var parts = required.Where(fallbackTools.ContainsKey)
                .Select(key => LocalTemplateAiProvider.Format(fallbackTools[key], language)).Distinct().ToArray();
            if (parts.Length > 0) answer = string.Join(" ", parts);
        }
        if (adjacentActionFollowUp && (modelFailure is not null || queryPlan is null ||
            !DriverActionFollowUpPolicy.AddressesRequest(answer)))
            answer = DriverActionFollowUpPolicy.UnavailableAnswer(language);
        _lastReply = new(question, answer, decision, result, sw.Elapsed, usedModel) { ModelFailure = modelFailure };
        if (localSituation is not null) ClearPttContext();
        RememberPttTurn(decision, result, snapshot);
        return _lastReply;
    }

    private bool ReportRearStillMatches(int carIndex, RaceSnapshot snapshot)
    {
        if (snapshot.DataAge > TimeSpan.FromMilliseconds(500)) return false;
        if (_latestSnapshot?.Invoke() is { } live &&
            (SessionKey(live) != SessionKey(snapshot) || live.SessionId != snapshot.SessionId ||
             live.SubSessionId != snapshot.SubSessionId)) return false;
        var rear = _strategy.Execute(new(EngineerIntent.CarBehind, null, 1, "report-follow-up"), snapshot);
        return rear.Fields.TryGetValue("car_index", out var value) && value is not null &&
               Convert.ToInt32(value) == carIndex;
    }

    private static IntentDecision? DecisionForTool(string toolKey)
    {
        foreach (var intent in Enum.GetValues<EngineerIntent>())
            foreach (var mode in new PaceMode?[] { null, PaceMode.Push, PaceMode.Save })
                if (PrimaryToolKey(intent, mode) == toolKey)
                    return new(intent, mode, 1, "ptt-clarification");
        return null;
    }

    private static AiClarification SubjectClarification(string question, string language)
    {
        var text = question.ToLowerInvariant();
        var prefix = Regex.IsMatch(text, @"corner|\bturn(?:s|ing)?\b|彎|弯") ? "corners" :
            Regex.IsMatch(text, @"pace|faster|slower|quicker|快|慢|配速") ? "relative_pace" : "car";
        var english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        return new(english ? "Do you mean the car ahead or the car behind?" : "你指的是前車還是後車？",
            [new(english ? "car ahead" : "前車", prefix + "_ahead"),
             new(english ? "car behind" : "後車", prefix + "_behind")]);
    }

    private string? ValidateClarification(AiQueryPlan plan, AiQueryPlanRequest request, string language)
    {
        var clarification = plan.Clarification!;
        if (plan.Intent != EngineerIntent.Unknown || !string.IsNullOrWhiteSpace(plan.Answer) ||
            plan.UsedCars.Count > 0 || plan.SelectedTools is { Count: > 0 } || request.LocalIntentHint is not null)
            return "Clarification conflicted with an answer, selection or resolved intent";
        if (string.IsNullOrWhiteSpace(clarification.Question) || clarification.Question.Length > 160 ||
            !IsAnswerLanguageCompatible(clarification.Question, language) ||
            !_numberValidator.Validate(clarification.Question, []).IsValid ||
            Regex.IsMatch(clarification.Question, @"confirm|execute|prepare|box now|pit now|確認|确认|執行|执行|準備|准备|換上|换上", RegexOptions.IgnoreCase))
            return "Clarification must be a short fact-free question, not a service command";
        if (clarification.Options is null || clarification.Options.Count is < 2 or > 3 ||
            clarification.Options.Any(option => string.IsNullOrWhiteSpace(option.Label) || option.Label.Length > 40 ||
                !_numberValidator.Validate(option.Label, []).IsValid ||
                Regex.IsMatch(option.Label.Trim(), @"^(yes|no|ok|okay|confirm|cancel|好|好的|是|是的|对|對|確認|确认|取消)$", RegexOptions.IgnoreCase) ||
                !request.AvailableTools.ContainsKey(option.ToolKey ?? "") || DecisionForTool(option.ToolKey ?? "") is null) ||
            clarification.Options.Select(option => option.ToolKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != clarification.Options.Count ||
            clarification.Options.Select(option => option.Label.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != clarification.Options.Count)
            return "Clarification options did not match distinct available read-only tools";
        if (request.ClarificationCandidates is { } candidates &&
            !candidates.Select(option => option.ToolKey).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(clarification.Options.Select(option => option.ToolKey)))
            return "Clarification changed the requested metric or candidate subjects";
        return null;
    }

    private static EngineerReply ClarificationReply(string question, string answer, RaceSnapshot snapshot, TimeSpan elapsed, bool usedModel) =>
        new(question, answer, new(EngineerIntent.Unknown, null, 0, "ptt-clarification"),
            new("clarification", new Dictionary<string, object?>(), [], snapshot.Timestamp, 0, []), elapsed, usedModel);

    private static EngineerReply ReportReferenceUnavailable(string question, RaceSnapshot snapshot, string language, TimeSpan elapsed) =>
        new(question, language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? "I can't confirm the car from that report is still behind. Please specify the car."
                : "目前無法確認剛才播報的車仍是後車，請指明要比較哪輛車。",
            new(EngineerIntent.Unknown, null, 0, "report-follow-up"),
            new("report_follow_up_unavailable", new Dictionary<string, object?>(), [], snapshot.Timestamp, 0, []), elapsed, false);

    private static IReadOnlyList<string> ResolveSelectedToolKeys(
        AiQueryPlan plan,
        IReadOnlyDictionary<string, AiToolResult> availableTools)
    {
        var selected = (plan.SelectedTools ?? [])
            .Select(requested => availableTools.Keys.FirstOrDefault(key => key.Equals(requested, StringComparison.OrdinalIgnoreCase)))
            .Where(key => key is not null)
            .Select(key => key!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray();
        if (selected.Length > 0) return selected;
        if (availableTools.Count == 1) return [availableTools.Keys.Single()];
        var primary = PrimaryToolKey(plan.Intent, plan.PaceMode);
        var matching = primary is null
            ? null
            : availableTools.Keys.FirstOrDefault(key => key.Equals(primary, StringComparison.OrdinalIgnoreCase));
        return matching is null ? [] : [matching];
    }

    private static string? ValidateQueryPlanSelection(
        string question,
        AiQueryPlan plan,
        AiQueryPlanRequest request,
        IReadOnlyList<string> selectedToolKeys)
    {
        if (plan.Intent == EngineerIntent.Unknown) return null;
        if (plan.Intent == EngineerIntent.ClassFieldQuery && !IsGroundedClassFieldQuestion(question, plan, request.SameClassCars))
            return "Provider used ClassFieldQuery for a generic adjacent-car question";
        if (!request.AllowedIntents.Contains(plan.Intent.ToString(), StringComparer.Ordinal))
            return $"Provider selected intent outside this request: {plan.Intent}";
        if (plan.Intent == EngineerIntent.ClassFieldQuery)
        {
            if (selectedToolKeys.Count > 0)
                return "Provider mixed ClassFieldQuery with local selectedTools";
            if (plan.UsedCars.Count == 0)
                return ClassFieldQueryService.TryGetPlayerGapClassPosition(question, out var position) &&
                    !request.SameClassCars.Any(car => car.ClassPosition == position)
                    ? null : "Provider selected ClassFieldQuery without a local car selection";
            if (!IsGroundedClassFieldQuestion(question, plan, request.SameClassCars))
                return "Provider used ClassFieldQuery for a generic adjacent-car question";
            return null;
        }
        if (plan.UsedCars.Count > 0)
            return "Provider selected class-field cars for a non-ClassFieldQuery intent";
        var missingRequired = request.RequiredTools
            .Where(required => !selectedToolKeys.Contains(required, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (missingRequired.Length > 0)
            return "Provider omitted required local tools: " + string.Join(", ", missingRequired);
        var primaryTool = PrimaryToolKey(plan.Intent, plan.PaceMode);
        if (primaryTool is not null && request.AvailableTools.ContainsKey(primaryTool) &&
            !selectedToolKeys.Contains(primaryTool, StringComparer.OrdinalIgnoreCase))
            return $"Provider omitted the primary local tool {primaryTool} for {plan.Intent}";
        return null;
    }

    private static bool IsGroundedClassFieldQuestion(
        string question,
        AiQueryPlan plan,
        IReadOnlyList<AiClassCar> sameClassCars)
    {
        var text = question.Trim().ToLowerInvariant();
        // The only non-literal class-field exception is the narrow STT P1 pattern
        // accepted above for a full catalogue model request.
        if (IsSuspectedPositionTranscription(question)) return true;
        if (ClassFieldQueryService.ExplicitClassPositions(question).Count > 0) return true;
        if (ClassFieldQueryService.TryGetPairGapClassPositions(question, out _)) return true;
        if (ClassFieldQueryService.TryGetPlayerGapClassPosition(question, out _)) return true;
        if (Regex.IsMatch(text, @"lead(?:s|ing)\s+(?:our|the)\s+class|同[組组].*(?:誰|谁).*(?:領先|领先)", RegexOptions.IgnoreCase)) return true;
        if (ContainsAny(text, "class leader", "leader", "fastest", "all cars", "every car",
                "第一名", "第1名", "頭車", "头车", "領先車", "领先车", "最快", "所有車", "所有车", "全部車", "全部车") ||
            Regex.IsMatch(text, @"第\s*\d+\s*名", RegexOptions.CultureInvariant) ||
            Regex.IsMatch(text, @"第?\s*[一二兩两三四五六七八九十百]+\s*名", RegexOptions.CultureInvariant) ||
            Regex.IsMatch(text, @"(?<![a-z0-9])p\s*\d{1,3}(?!\d)", RegexOptions.CultureInvariant) ||
            Regex.IsMatch(text, @"(?:#|car\s*(?:number\s*)?|車號\s*|车号\s*)\d+", RegexOptions.CultureInvariant))
            return true;
        foreach (var selected in plan.UsedCars)
        {
            var car = sameClassCars.FirstOrDefault(candidate => candidate.CarIndex == selected.CarIndex);
            if (car is null) continue;
            if (!string.IsNullOrWhiteSpace(car.DriverName) &&
                text.Contains(car.DriverName.Trim().ToLowerInvariant(), StringComparison.Ordinal))
                return true;
        }
        return false;
    }


    private static AiQueryPlan ResolveExplicitPairGapPlan(
        string question,
        AiQueryPlan plan,
        AiQueryPlanRequest request,
        out bool resolved)
    {
        resolved = false;
        if (!ClassFieldQueryService.TryGetPairGapClassPositions(question, out var positions))
            return plan;
        var cars = positions
            .Select(position => request.SameClassCars.FirstOrDefault(car => car.ClassPosition == position))
            .ToArray();
        if (cars.Any(car => car is null)) return plan;
        resolved = true;
        return plan with
        {
            Intent = EngineerIntent.ClassFieldQuery,
            PaceMode = null,
            UsedCars = cars.Select(car => new AiCarFactSelection(car!.CarIndex,
                ["class_position", "gap_between_selected_cars"])).ToArray(),
            Answer = null,
            SelectedTools = []
        };
    }

    private static IReadOnlyList<string> ResolveRequiredToolKeys(
        string question, IReadOnlyDictionary<string, AiToolResult> availableTools)
    {
        if (availableTools.Count == 1) return [availableTools.Keys.Single()];
        var explicitRequests = QueryToolScope.ExplicitTools(question);
        // Bare topic mentions are hints; a requested corner comparison is an
        // explicit metric and must not silently become a whole-lap comparison.
        return explicitRequests.Count < 2 && !explicitRequests.Any(k => k is "corners_ahead" or "corners_behind")
            ? [] : explicitRequests.Where(availableTools.ContainsKey).Take(4).ToArray();
    }

    private static IReadOnlyList<AllowedNumber> SelectedAllowedNumbers(
        AiQueryPlanRequest request,
        IReadOnlyList<string> selectedToolKeys) =>
        selectedToolKeys
            .SelectMany(key => request.AllowedNumbers.TryGetValue(key, out var numbers) ? numbers : [])
            .ToArray();

    private static Dictionary<string, AiToolResult> SelectPlanningTools(
        IReadOnlyDictionary<string, AiToolResult> availableTools,
        IReadOnlyList<string> selectedToolKeys) =>
        selectedToolKeys
            .Select(key => (Key: availableTools.Keys.FirstOrDefault(candidate => candidate.Equals(key, StringComparison.OrdinalIgnoreCase)), Requested: key))
            .Where(item => item.Key is not null)
            .ToDictionary(item => item.Key!, item => availableTools[item.Key!], StringComparer.OrdinalIgnoreCase);

    private static bool IsCompoundToolQuestion(string question) => QueryToolScope.ExplicitTools(question).Count > 1;

    private static bool IsSuspectedPositionTranscription(string question)
    {
        var text = question.Trim();
        return Regex.IsMatch(text,
            @"(?:批問|批问)\s*(?:上一圈(?:圈速)?|圈速|lap(?:\s*time)?|last\s*lap)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string? PrimaryToolKey(EngineerIntent intent, PaceMode? paceMode) => intent switch
    {
        EngineerIntent.FuelStatus => "fuel",
        EngineerIntent.RefuelAmount => "refuel_amount",
        EngineerIntent.SessionRemaining => "session_remaining",
        EngineerIntent.SessionStatus => "session_status",
        EngineerIntent.PersonalSectorTrend => "personal_sector_trend",
        EngineerIntent.BrakeBias => "brake_bias",
        EngineerIntent.RearWing => "rear_wing",
        EngineerIntent.TopSpeed => "top_speed",
        EngineerIntent.IncidentStatus => "incident_status",
        EngineerIntent.SessionDebrief => "session_debrief",
        EngineerIntent.SituationReport => "situation_report",
        EngineerIntent.StintStatus => "stint_status",
        EngineerIntent.PaceTarget or EngineerIntent.LapDelta => paceMode switch
        {
            PaceMode.Push => "pace_push",
            PaceMode.Save => "pace_save",
            _ => "pace_race"
        },
        EngineerIntent.CarAhead => "car_ahead",
        EngineerIntent.CarBehind => "car_behind",
        EngineerIntent.RelativePaceAhead => "relative_pace_ahead",
        EngineerIntent.RelativePaceBehind => "relative_pace_behind",
        EngineerIntent.CanFinish => "can_finish",
        EngineerIntent.CanStayOut => "can_stay_out",
        EngineerIntent.ShouldDefend => "relative_pace_behind",
        EngineerIntent.ShouldPit => "should_pit",
        EngineerIntent.ClassPosition => "position",
        EngineerIntent.PitWindow => "pit_window",
        EngineerIntent.BoxNow => "box_now",
        EngineerIntent.Weather or EngineerIntent.TrackState => "weather",
        EngineerIntent.Wind => "wind",
        EngineerIntent.CornersAhead => "corners_ahead",
        EngineerIntent.CornersBehind => "corners_behind",
        EngineerIntent.TyreRecommendation => "tyres",
        EngineerIntent.TyrePaceComparison => "tyre_pace",
        EngineerIntent.TyreSwitchPace => "tyre_switch",
        EngineerIntent.Repairs or EngineerIntent.Damage => "repairs",
        EngineerIntent.EngineerIdentity => "identity",
        _ => null
    };

    private static bool IsAuthoritativeActionConsistent(string answer, ToolResult result)
    {
        if (RadioReplyStyle.ContainsTyrePermissionStatement(answer)) return false;
        if (!TopSpeedQuery.IsConsistent(answer, result)) return false;
        var text = answer.ToLowerInvariant();
        if (!ClassFieldQueryService.IsLapComparisonDirectionConsistent(answer, result)) return false;
        if (result.ToolName == "get_situation_report")
            return SituationReportActionPolicy.IsConsistent(answer, result.Fields);
        if (result.ToolName == "get_relative_wind" && result.Fields.GetValueOrDefault("wind_strength") is string strength)
        {
            if (strength == "weak" && Regex.IsMatch(text, @"\bstrong\b|強烈|强烈|強風|强风") &&
                !Regex.IsMatch(text, @"not strong|isn't strong|不強|不强")) return false;
            if (strength == "strong" && Regex.IsMatch(text, @"\bweak\b|微弱|偏弱")) return false;
        }
        if (result.ToolName is "get_brake_bias" or "get_rear_wing" or "get_vehicle_settings")
            return VehicleSettingsReader.IsAnswerConsistent(answer, result);
        if (IsRelativePaceResult(result) && Regex.IsMatch(answer,
                @"(?<![\p{L}\d])[-+]\d+(?:\.\d+)?\s*(?:seconds?|sec(?:onds?)?)\s*(?:per\s+lap|a\s+lap|each\s+lap)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;
        if (IsRelativePaceResult(result) && !IsRelativePaceDirectionConsistent(text, result))
            return false;
        if (result.ToolName == "compare_tyre_pace" &&
            result.Fields.GetValueOrDefault("comparison_is_faster") is bool comparisonFaster &&
            result.Fields.GetValueOrDefault("comparison_tyre_type") is string comparisonTyre)
        {
            var claim = Regex.Match(text, @"(?<tyre>wet(?:\s+tyres?|\s+tires?)?|wets|dry(?:\s+tyres?|\s+tires?)?|slicks?|雨胎|濕胎|湿胎|乾胎|干胎)(?:(?!\.(?:\s|$))[^。;!?]){0,60}?(?<direction>\bfaster\b|\bslower\b|快|慢)");
            if (claim.Success)
            {
                var subjectWet = Regex.IsMatch(claim.Groups["tyre"].Value, @"wet|雨|濕|湿");
                var subjectIsComparison = subjectWet == comparisonTyre.Equals("wet", StringComparison.OrdinalIgnoreCase);
                var claimsFaster = claim.Groups["direction"].Value is "faster" or "快";
                if (claimsFaster != (subjectIsComparison ? comparisonFaster : !comparisonFaster)) return false;
            }
        }
        if (result.ToolName is "compare_corners_ahead" or "compare_corners_behind" &&
            result.Fields.TryGetValue("status", out var cornerStatusValue) && cornerStatusValue is string cornerStatus)
        {
            if (ContainsAny(text, "per lap", "a lap", "each lap", "每圈"))
                return false;
            var admitsUnavailable = ContainsAny(text, "unavailable", "cannot", "can't", "not enough", "insufficient",
                "collecting", "no data", "無法", "不能", "不足", "收集中", "沒有資料", "没有数据", "未有資料", "未有数据") ||
                Regex.IsMatch(text, @"(?:沒有|没有|未有).{0,24}(?:資料|资料|數據|数据)");
            if (cornerStatus is "track_landmarks_unavailable" or "telemetry_stale" or "opponent_unavailable" or "collecting")
                return admitsUnavailable;
            if (cornerStatus == "requested_corner_unavailable")
                return admitsUnavailable || ContainsAny(text, "not available", "no mapping", "沒有這個", "没有这个");
            if (cornerStatus == "requested_corner_slower")
                return ContainsAny(text, "slower", "not faster", "比你慢", "沒有更快", "没有更快");
            if (cornerStatus == "requested_corner_similar")
                return ContainsAny(text, "similar", "under 0.15", "less than 0.15", "速度相近", "不到 0.15");
            if (cornerStatus == "no_faster_landmark")
                return ContainsAny(text, "no corner", "none", "not clearly faster", "沒有彎", "没有弯", "沒有任何", "没有任何");
        }
        if (result.ToolName == "get_tyre_recommendation" &&
            result.Fields.TryGetValue("recommended_tyre_type", out var tyreValue) && tyreValue is string recommendedTyre)
        {
            var recommendsWet = ContainsAny(text, "box for wet", "pit for wet", "switch to wet", "change to wet",
                "go wet", "use wet", "wet tyres are recommended", "wet tires are recommended", "換雨胎", "换雨胎", "使用雨胎", "進站換濕", "进站换湿");
            var recommendsDry = ContainsAny(text, "stay on dry", "remain on dry", "use dry", "dry tyres are recommended",
                "dry tires are recommended", "stay on slick", "remain on slick", "slicks are still", "繼續用乾胎", "继续用干胎", "使用乾胎", "使用干胎");
            if (recommendedTyre.Equals("dry", StringComparison.OrdinalIgnoreCase) && recommendsWet)
                return false;
            if (recommendedTyre.Equals("wet", StringComparison.OrdinalIgnoreCase) && recommendsDry)
                return false;
            if (result.Fields.TryGetValue("should_change", out var shouldChangeValue) && shouldChangeValue is false &&
                ContainsAny(text, "box for", "pit for", "switch to", "change to", "換胎", "换胎", "換雨胎", "换雨胎") &&
                !ContainsAny(text, "do not", "don't", "no need", "not recommended", "不用", "不要", "不需要"))
                return false;
        }
        if (result.ToolName == "get_refuel_amount")
        {
            var uncertainty = ContainsAny(text, "cannot", "can't", "unknown", "unavailable", "insufficient",
                "無法", "不能", "未知", "不足");
            if (!result.Fields.TryGetValue("recommended_refuel_liters", out var amountValue) || amountValue is null)
                return uncertainty;
            var amount = AiRequestFactory.CreateAllowedNumbers(result).Single(number => number.Id == "recommended_refuel_liters");
            var unsupportedImmediateCall = ContainsAny(text, "box this lap", "box now", "pit this lap",
                "今圈進站", "今圈进站", "現在進站", "现在进站");
            return AiNumberValidator.ContainsAllowedNumber(text, amount) && !unsupportedImmediateCall;
        }
        if (result.ToolName == "get_repairs" &&
            result.Fields.GetValueOrDefault("required_needed") is null &&
            result.Fields.GetValueOrDefault("optional_needed") is null)
            return !ContainsAny(text, "box this lap", "box now", "pit this lap", "進站", "进站", "入站") &&
                   ContainsAny(text, "unknown", "unavailable", "cannot confirm", "cannot be confirmed", "can't confirm", "無法", "未知", "沒有資料", "没有数据");
        if (result.ToolName == "get_fuel_status" &&
            ContainsAny(text, "save fuel", "saving fuel", "fuel saving", "conserve fuel", "start saving",
                "省油", "慳油", "节省燃油", "節省燃油"))
            return false;
        if (result.Fields.TryGetValue("decision", out var decisionValue) && decisionValue is string decision)
        {
            var uncertainty = ContainsAny(text, "cannot confirm", "can't confirm", "unknown", "not enough", "unavailable",
                "無法確認", "不能確認", "資料不足", "数据不足", "未知");
            var affirmativeText = Regex.Replace(text, @"不(?:足夠|足够)|cannot stay out|can't stay out|do not stay out|don't stay out|cannot finish|can't finish", "");
            var affirmative = ContainsAny(affirmativeText, "yes", "affirmative", "stay out", "can finish", "足夠", "足够", "可以完成", "多留一圈");
            var negative = ContainsAny(text, "negative, pit", "negative, box", "do not stay out", "don't stay out",
                "negative", "cannot stay out", "can't stay out", "cannot finish", "can't finish", "cannot make the finish", "can't make the finish", "fuel deficit", "fuel short", "fuel is short", "fall short", "不足", "短缺", "缺少", "不夠", "不够", "不要多留", "位置風險", "位置风险");
            var pit = ContainsAny(text, "pit this lap", "box this lap", "進站", "进站", "入站");
            return decision switch
            {
                "unknown" => uncertainty,
                "can_finish" or "stay_out" => affirmative && !negative,
                "cannot_finish" or "pit_for_fuel" or "position_at_risk" => negative && !affirmative,
                "pit_now" => pit,
                "already_pitting" => ContainsAny(text, "already", "pit road", "維修區", "维修区"),
                _ => true
            };
        }
        return true;
    }

    private static bool IsAnswerLanguageCompatible(string answer, string language)
    {
        var containsChinese = Regex.IsMatch(answer, @"[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]", RegexOptions.CultureInvariant);
        return language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? !containsChinese : containsChinese;
    }

    private static bool IsRelativePaceResult(ToolResult result) =>
        result.ToolName is "get_relative_pace_ahead" or "get_relative_pace_behind" or "get_car_ahead" or "get_car_behind";

    private static bool IsRelativePaceDirectionConsistent(string text, ToolResult result)
    {
        double? opponentGain = result.Fields.TryGetValue("opponent_gain_seconds_per_lap", out var gainValue) && gainValue is not null
            ? Convert.ToDouble(gainValue, CultureInfo.InvariantCulture)
            : result.Fields.TryGetValue("relative_pace_seconds_per_lap", out var relativeValue) && relativeValue is not null
                ? -Convert.ToDouble(relativeValue, CultureInfo.InvariantCulture)
                : null;
        if (opponentGain is null || Math.Abs(opponentGain.Value) < .0001) return true;
        var opponentSubject = @"(?:car\s+(?:ahead|behind|in\s+front)|front\s+car|rear\s+car|he|him|they|前車|前车|後車|后车|他|佢)";
        var claimsOpponentFaster = Regex.IsMatch(text, $@"{opponentSubject}.{{0,45}}\bfaster\b|\byou.{{0,30}}\bslower\b|pulling\s+away|closing\s+(?:in|up)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var claimsOpponentSlower = Regex.IsMatch(text, $@"{opponentSubject}.{{0,45}}\bslower\b|\byou.{{0,30}}\bfaster\b|falling\s+back|losing\s+\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return opponentGain > 0 ? !claimsOpponentSlower : !claimsOpponentFaster;
    }

    private static bool ContainsAny(string text, params string[] values) => values.Any(text.Contains);

    private IReadOnlyDictionary<string, AiToolResult> BuildPlanningTools(RaceSnapshot snapshot, IntentDecision? localDecision = null,
        IReadOnlySet<EngineerIntent>? candidateIntents = null, string language = "en", string question = "")
    {
        var specifications = new (string Key, EngineerIntent Intent, PaceMode? Mode)[]
        {
            ("fuel", EngineerIntent.FuelStatus, null),
            ("refuel_amount", EngineerIntent.RefuelAmount, null),
            ("session_remaining", EngineerIntent.SessionRemaining, null),
            ("session_status", EngineerIntent.SessionStatus, null),
            ("personal_sector_trend", EngineerIntent.PersonalSectorTrend, null),
            ("brake_bias", EngineerIntent.BrakeBias, null),
            ("rear_wing", EngineerIntent.RearWing, null),
            ("top_speed", EngineerIntent.TopSpeed, null),
            ("incident_status", EngineerIntent.IncidentStatus, null),
            ("session_debrief", EngineerIntent.SessionDebrief, null),
            ("situation_report", EngineerIntent.SituationReport, null),
            ("stint_status", EngineerIntent.StintStatus, null),
            ("pace_race", EngineerIntent.PaceTarget, PaceMode.Race), ("pace_push", EngineerIntent.PaceTarget, PaceMode.Push),
            ("pace_save", EngineerIntent.PaceTarget, PaceMode.Save), ("car_ahead", EngineerIntent.CarAhead, null),
            ("car_behind", EngineerIntent.CarBehind, null),
            ("relative_pace_ahead", EngineerIntent.RelativePaceAhead, null),
            ("relative_pace_behind", EngineerIntent.RelativePaceBehind, null),
            ("can_finish", EngineerIntent.CanFinish, null), ("can_stay_out", EngineerIntent.CanStayOut, null),
            ("should_pit", EngineerIntent.ShouldPit, null),
            ("position", EngineerIntent.ClassPosition, null),
            ("pit_window", EngineerIntent.PitWindow, null), ("box_now", EngineerIntent.BoxNow, null),
            ("weather", EngineerIntent.Weather, null), ("wind", EngineerIntent.Wind, null),
            ("corners_ahead", EngineerIntent.CornersAhead, null), ("corners_behind", EngineerIntent.CornersBehind, null),
            ("tyres", EngineerIntent.TyreRecommendation, null),
            ("tyre_pace", EngineerIntent.TyrePaceComparison, null), ("tyre_switch", EngineerIntent.TyreSwitchPace, null),
            ("repairs", EngineerIntent.Repairs, null),
            ("identity", EngineerIntent.EngineerIdentity, null)
        };
        var selectedKey = localDecision is null ? null : PrimaryToolKey(localDecision.Intent, localDecision.PaceMode);
        var selected = localDecision is null
            ? specifications.Where(item => candidateIntents is null || candidateIntents.Contains(item.Intent)).ToArray()
            : specifications.Where(item => item.Key.Equals(selectedKey, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected.Length == 0) selected = specifications;
        var decisions = selected.Select(item => localDecision is not null &&
                item.Intent == localDecision.Intent && item.Mode == localDecision.PaceMode
            ? localDecision
            : new IntentDecision(item.Intent, item.Mode, 1, "local-precompute")).ToArray();
        var results = _strategy.ExecuteManyPreservingModes(decisions, snapshot);
        return selected.ToDictionary(
            item => item.Key,
            item => AiRequestFactory.ToAiToolResult(item.Intent == EngineerIntent.SituationReport
                ? SituationTool(new SituationReportEngine(_strategy).Build(snapshot, language), snapshot, language)
                : TopSpeedQuery.Select(results[(item.Intent, item.Mode)], question)),
            StringComparer.OrdinalIgnoreCase);
    }

    private static ToolResult SituationTool(SituationReport report, RaceSnapshot snapshot, string language)
    {
        var tool = AiRequestFactory.CreateSituationReport(report, snapshot, language).ToolResult;
        return new(tool.ToolName, tool.Fields, [], snapshot.Timestamp, tool.Confidence, tool.Warnings);
    }

    private RaceSnapshot EffectiveLatestSnapshot(RaceSnapshot captured)
    {
        var latest = _latestSnapshot?.Invoke();
        var selected = latest is not null && SessionKey(latest) == SessionKey(captured) ? latest : captured;
        var elapsedAge = _utcNow() - selected.Timestamp;
        return selected with { DataAge = elapsedAge > selected.DataAge ? elapsedAge : selected.DataAge };
    }

    public void RecordExternalPttTurn(string transcript, RaceSnapshot snapshot)
    {
        var decision = _localRouter.Detect(transcript);
        if (decision.Intent == EngineerIntent.Cancel) { ClearPttContext(); return; }
        if (decision.Intent == EngineerIntent.Unknown && IsAmbiguousFollowUp(transcript))
            decision = ResolveFollowUp(CurrentConversationContext(snapshot).LastOrDefault(), transcript) ?? decision;
        if (decision.Intent == EngineerIntent.Unknown || decision.Intent == EngineerIntent.Repeat) return;
        var result = _strategy.Execute(decision, snapshot);
        RememberPttTurn(decision, result, snapshot);
    }

    public async Task<SituationReportWording> PhraseSituationReportAsync(
        SituationReport report,
        RaceSnapshot snapshot,
        bool useModelForWording,
        string language = "en",
        CancellationToken cancellationToken = default,
        string interactionMode = "button_report",
        Action<AiStreamSentence>? streamedSentenceReady = null)
    {
        if (!useModelForWording || _provider is LocalTemplateAiProvider || report.SelectedItems.Count == 0 ||
            report.SelectedItems.Any(item => item.EventType is "repeated_corner_abs" or "repeated_corner_offtrack" or "incident_limit_warning" or "wet_corner_offtracks" or "forward_incident"))
            return new(report.Answer, false, null, TimeSpan.Zero);

        var timer = Stopwatch.StartNew();
        var modelTimeout = interactionMode.StartsWith("automatic_report", StringComparison.OrdinalIgnoreCase)
            ? TimeSpan.FromSeconds(6)
            : TimeSpan.FromSeconds(2);
        string? candidate = null;
        try
        {
            var request = AiRequestFactory.CreateSituationReport(report, snapshot, language, interactionMode);
            var requestJson = JsonSerializer.Serialize(request);
            var authoritativeResult = new ToolResult(request.ToolResult.ToolName, request.ToolResult.Fields, [],
                snapshot.Timestamp, request.ToolResult.Confidence, request.ToolResult.Warnings);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(modelTimeout);
            if (_provider is IStreamingAiProvider streamingProvider && streamedSentenceReady is not null)
            {
                candidate = await streamingProvider.FormatAnswerStreamingAsync(
                    request,
                    streamed =>
                    {
                        if (!IsCompleteSituationReportAnswer(streamed.Text, request))
                            return ValueTask.CompletedTask;
                        var validation = _numberValidator.Validate(streamed.Text, request.AllowedNumbers,
                            AiRequestFactory.CreateAllowedDriverNames(request.ToolResult));
                        if (validation.IsValid && IsAuthoritativeActionConsistent(streamed.Text, authoritativeResult))
                        {
                            PublishModelExchange(interactionMode, "stream_first_sentence", requestJson,
                                streamed.Text, "validated_early_audio",
                                TimeSpan.FromMilliseconds(streamed.SentenceReadyMilliseconds));
                            streamedSentenceReady(streamed);
                        }
                        return ValueTask.CompletedTask;
                    },
                    timeout.Token);
            }
            else
            {
                candidate = await _provider.FormatAnswerAsync(request, timeout.Token);
            }
            var retriedIncompleteAnswer = false;
            if (!IsCompleteSituationReportAnswer(candidate, request))
            {
                retriedIncompleteAnswer = true;
                candidate = await _provider.FormatAnswerAsync(request, timeout.Token);
            }
            var validation = _numberValidator.Validate(candidate, request.AllowedNumbers,
                AiRequestFactory.CreateAllowedDriverNames(request.ToolResult));
            if (string.IsNullOrWhiteSpace(candidate))
            {
                PublishModelExchange(interactionMode, "answer_wording", requestJson, candidate,
                    "empty_response_local_fallback", timer.Elapsed);
                return new(report.Answer, false, "Provider returned an empty report answer", timer.Elapsed);
            }
            if (!IsCompleteSituationReportAnswer(candidate, request))
            {
                PublishModelExchange(interactionMode, "answer_wording", requestJson, candidate,
                    "incomplete_response_local_fallback", timer.Elapsed);
                return new(report.Answer, false, "Provider returned an incomplete report answer after retry", timer.Elapsed);
            }
            if (!validation.IsValid)
            {
                PublishModelExchange(interactionMode, "answer_wording", requestJson, candidate,
                    "number_rejected_local_fallback", timer.Elapsed);
                return new(report.Answer, false,
                    "Report answer rejected; unsupported numbers: " + string.Join(", ", validation.RejectedNumbers), timer.Elapsed);
            }
            if (!IsAuthoritativeActionConsistent(candidate, authoritativeResult))
            {
                PublishModelExchange(interactionMode, "answer_wording", requestJson, candidate,
                    "action_rejected_local_fallback", timer.Elapsed);
                return new(report.Answer, false, "Report answer added an unauthorized pit recommendation", timer.Elapsed);
            }
            PublishModelExchange(interactionMode, "answer_wording", requestJson, candidate,
                retriedIncompleteAnswer ? "success_after_incomplete_retry" : "success", timer.Elapsed);
            return new(candidate, true, null, timer.Elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            PublishModelExchange(interactionMode, "answer_wording", ReportRequestJson(report, snapshot, language, interactionMode), candidate,
                "timeout_local_fallback", timer.Elapsed);
            return new(report.Answer, false, $"Report model timed out after {modelTimeout.TotalSeconds:0} seconds", timer.Elapsed);
        }
        catch (Exception ex)
        {
            PublishModelExchange(interactionMode, "answer_wording", ReportRequestJson(report, snapshot, language, interactionMode), ex.Message,
                "provider_error_local_fallback", timer.Elapsed);
            return new(report.Answer, false, $"{ex.GetType().Name}: {ex.Message}", timer.Elapsed);
        }
    }

    private static bool IsCompleteSituationReportAnswer(string? answer, AiRequest request)
    {
        if (string.IsNullOrWhiteSpace(answer)) return false;
        var trimmed = answer.Trim();
        if (trimmed[^1] is not ('.' or '!' or '?' or '。' or '！' or '？')) return false;
        if (!IsAnswerLanguageCompatible(trimmed, request.Language)) return false;

        var requiredCarNumberFields = request.ToolResult.Fields
            .Where(field => field.Key.StartsWith("pit_candidate_", StringComparison.OrdinalIgnoreCase) &&
                            field.Key.EndsWith("_car_number", StringComparison.OrdinalIgnoreCase) ||
                            field.Key.Equals("pit_entry_car_number", StringComparison.OrdinalIgnoreCase) ||
                            field.Key.Equals("first_switch_car_number", StringComparison.OrdinalIgnoreCase))
            .Where(field => !string.IsNullOrWhiteSpace(field.Value?.ToString()))
            .Select(field => field.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        if (!requiredCarNumberFields.All(field => ContainsAllowedNumber(trimmed, request, field))) return false;

        var lower = trimmed.ToLowerInvariant();
        if (HasSelectedEvent(request, "rear_pressure") &&
            (!ContainsAny(lower, "behind", "rear car", "car behind", "back", "後車", "后车", "後方", "后方") ||
             !ContainsAny(lower, "closing", "gaining", "faster", "quicker", "逼近", "追近", "接近", "快"))) return false;

        if (HasSelectedEvent(request, "catching_ahead") &&
            (!ContainsAny(lower, "ahead", "front car", "car in front", "前車", "前方") ||
             !ContainsAny(lower, "slower", "catching", "closing", "gain", "push", "慢", "追近", "接近", "逼近"))) return false;

        if (HasSelectedEvent(request, "net_class_position") &&
            (!ContainsAllowedNumber(trimmed, request, "current_class_position") ||
             !ContainsAllowedNumber(trimmed, request, "estimated_net_class_position") ||
             !ContainsAny(lower, "net", "pit cycle", "淨排名", "净排名", "進站週期", "进站周期"))) return false;

        if (HasSelectedEvent(request, "opponent_position_loss"))
        {
            if (!ContainsAllowedNumber(trimmed, request, "positions_lost") ||
                !ContainsAny(lower, "issue", "problem", "lost", "dropped", "狀況", "状况", "掉", "丟失", "丢失")) return false;
            if (request.ToolResult.Fields.GetValueOrDefault("position_loss_car_number") is not null &&
                !ContainsAllowedNumber(trimmed, request, "position_loss_car_number")) return false;
        }

        if (HasSelectedEvent(request, "faster_class_traffic") &&
            (!ContainsAllowedNumber(trimmed, request, "faster_class_pack_size") ||
             !ContainsAllowedNumber(trimmed, request, "faster_class_arrival_within_laps") ||
             !ContainsAny(lower, "faster class", "faster-class", "traffic", "更快組別", "更快组别", "交通"))) return false;

        if (HasSelectedEvent(request, "rain_state"))
        {
            if (request.ToolResult.Fields.GetValueOrDefault("is_raining_on_track") is true &&
                !ContainsAny(lower, "rain", "raining", "下雨", "降雨", "雨勢", "雨势")) return false;
            var wetness = request.ToolResult.Fields.GetValueOrDefault("track_wetness")?.ToString();
            if (wetness?.Equals("mostly_dry", StringComparison.OrdinalIgnoreCase) == true &&
                !ContainsAny(lower, "mostly dry", "largely dry", "still dry", "大致乾燥", "大致干燥", "仍大致乾", "仍大致干")) return false;
            if (wetness?.Equals("very_lightly_wet", StringComparison.OrdinalIgnoreCase) == true &&
                !ContainsAny(lower, "very lightly wet", "lightly wet", "slightly wet", "微濕", "微湿", "輕微濕", "轻微湿")) return false;
        }

        if (HasSelectedEvent(request, "tyre_crossover"))
        {
            var tyreType = request.ToolResult.Fields.GetValueOrDefault("comparison_tyre_type")?.ToString();
            if (!TyreTypeMentioned(lower, tyreType) ||
                !ContainsAny(lower, "faster", "quicker", "快")) return false;
            if (!request.ToolResult.Fields.ContainsKey("track_wetness") &&
                ContainsAny(lower, "turning wet", "getting wet", "track is changing", "conditions are shifting",
                    "conditions shifting", "開始轉濕", "开始转湿", "正在轉濕", "正在转湿", "賽道轉濕", "赛道转湿")) return false;
            if (!request.ToolResult.Fields.ContainsKey("is_raining_on_track") &&
                ContainsAny(lower, "rain on track", "raining on track", "track has rain", "track有雨",
                    "賽道有雨", "赛道有雨", "賽道下雨", "赛道下雨")) return false;
        }

        var isTyreSwitchReport = HasSelectedEvent(request, "tyre_switch_pace");
        if (!isTyreSwitchReport) return true;

        if (!ContainsAny(lower, "first", "first in class", "first same-class", "最先", "第一", "首台", "最早")) return false;
        if (!TyreTypeMentioned(lower, request.ToolResult.Fields.GetValueOrDefault("from_tyre_type")?.ToString()) ||
            !TyreTypeMentioned(lower, request.ToolResult.Fields.GetValueOrDefault("to_tyre_type")?.ToString())) return false;

        var comparisonAvailable = request.ToolResult.Fields.GetValueOrDefault("comparison_available") is true;
        if (!comparisonAvailable)
            return ContainsAny(lower, "wait", "await", "pending", "no valid lap", "valid lap not", "等待", "尚無有效圈", "尚无有效圈", "還沒有有效圈", "还没有有效圈");

        return ContainsAllowedNumber(trimmed, request, "first_valid_lap_seconds") &&
               ContainsAllowedNumber(trimmed, request, "candidate_lap_delta_seconds_per_lap") &&
               ContainsAny(lower, "faster", "slower", "quicker", "pace", "快", "慢", "圈速", "圈速");
    }

    private static bool HasSelectedEvent(AiRequest request, string eventType) =>
        request.ToolResult.Fields.TryGetValue("selected_event_types", out var eventTypes) &&
        eventTypes is IEnumerable<string> values &&
        values.Contains(eventType, StringComparer.OrdinalIgnoreCase);

    private static bool ContainsAllowedNumber(string answer, AiRequest request, string field)
    {
        var allowed = request.AllowedNumbers.FirstOrDefault(number =>
            number.Id.Equals(field, StringComparison.OrdinalIgnoreCase));
        if (allowed is null) return false;
        return allowed.AcceptedForms.Any(form => Regex.IsMatch(answer,
            $@"(?<![\p{{L}}\d]){Regex.Escape(form)}(?![\p{{L}}\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    private static bool TyreTypeMentioned(string answer, string? tyreType) => tyreType?.ToLowerInvariant() switch
    {
        "dry" => ContainsAny(answer, "dry", "slick", "乾胎", "干胎"),
        "wet" => ContainsAny(answer, "wet", "rain tyre", "rain tire", "雨胎"),
        null or "" => false,
        var value => answer.Contains(value, StringComparison.OrdinalIgnoreCase)
    };

    public void RecordExternalExchange(string interactionMode, string stage, string provider, string requestJson,
        string? responseText, string outcome, TimeSpan elapsed) =>
        PublishModelExchange(interactionMode, stage, requestJson, responseText, outcome, elapsed, provider);

    private string ReportRequestJson(SituationReport report, RaceSnapshot snapshot, string language, string interactionMode)
    {
        try { return JsonSerializer.Serialize(AiRequestFactory.CreateSituationReport(report, snapshot, language, interactionMode)); }
        catch { return "{}"; }
    }

    private void PublishModelExchange(string interactionMode, string stage, string requestJson, string? responseText,
        string outcome, TimeSpan elapsed, string? provider = null)
    {
        try
        {
            ModelExchangeLogged?.Invoke(new(DateTimeOffset.UtcNow, interactionMode, stage, provider ?? _provider.Name,
                requestJson, responseText, outcome, elapsed.TotalMilliseconds));
        }
        catch { }
    }

    private IReadOnlyList<AiConversationTurn> CurrentConversationContext(RaceSnapshot snapshot)
    {
        var sessionKey = SessionKey(snapshot);
        if (_pttSessionKey is not null && !string.Equals(_pttSessionKey, sessionKey, StringComparison.Ordinal))
            ClearPttContext();
        _pttSessionKey = sessionKey;
        var cutoff = _utcNow() - TimeSpan.FromSeconds(45);
        while (_pttContext.TryPeek(out var oldest) &&
               (oldest.Timestamp < cutoff || snapshot.Lap < oldest.Lap || snapshot.Lap - oldest.Lap > 2))
            _pttContext.Dequeue();
        return _pttContext.Select(turn => turn.Contract).ToArray();
    }

    private void RememberPttTurn(IntentDecision decision, ToolResult result, RaceSnapshot snapshot)
    {
        var topic = Topic(decision.Intent);
        var suggestedTool = SuggestedToolKey(decision.Intent);
        if (topic is null || suggestedTool is null) return;
        _pttSessionKey = SessionKey(snapshot);
        var targetCarIndex = result.Fields.TryGetValue("opponent_car_index", out var opponentIndex) && opponentIndex is not null
            ? Convert.ToInt32(opponentIndex)
            : result.Fields.TryGetValue("car_index", out var carIndex) && carIndex is not null
                ? Convert.ToInt32(carIndex)
                : result.Fields.TryGetValue("car_1_index", out var selectedCarIndex) && selectedCarIndex is not null
                    ? Convert.ToInt32(selectedCarIndex)
                : (int?)null;
        var targetReference = decision.Intent switch
        {
            EngineerIntent.CarAhead or EngineerIntent.RelativePaceAhead or EngineerIntent.CornersAhead => "car_ahead",
            EngineerIntent.CarBehind or EngineerIntent.RelativePaceBehind or EngineerIntent.CornersBehind or
                EngineerIntent.CanStayOut or EngineerIntent.ShouldDefend => "car_behind",
            EngineerIntent.ClassFieldQuery => "class_field_car",
            _ => null
        };
        _pttContext.Enqueue(new(_utcNow(), snapshot.Lap,
            new(topic, decision.Intent.ToString(), result.ToolName, suggestedTool, targetCarIndex, targetReference,
                result.Fields.GetValueOrDefault("requested_metrics") is IEnumerable<string> metrics ? metrics.ToArray() : null)));
        while (_pttContext.Count > 3) _pttContext.Dequeue();
    }

    private void ClearPttContext()
    {
        _strategy.DriverFeedback.ClearPending();
        _clarification.Clear();
        _pttContext.Clear();
        _pttSessionKey = null;
    }

    private static IntentDecision? ResolveFollowUp(AiConversationTurn? prior, string question)
    {
        if (prior is null) return null;
        var asksNow = question.Contains("now", StringComparison.OrdinalIgnoreCase) ||
                      question.Contains("現在", StringComparison.OrdinalIgnoreCase) ||
                      question.Contains("而家", StringComparison.OrdinalIgnoreCase);
        var asksRelativePace = ContainsAny(question.ToLowerInvariant(), "faster", "quicker", "slower", "catch", "catching", "closing", "gaining",
            "reel", "hunt", "快", "慢", "追上", "追得上", "追到", "摸到", "趕上", "赶上", "追近", "逼近") ||
            LocalIntentRouter.IsDriverActionFollowUp(question);
        var asksDefend = ContainsAny(question.ToLowerInvariant(), "defend", "protect", "防守", "守住", "守位", "守一下");
        var asksStayOut = ContainsAny(question.ToLowerInvariant(), "stay out", "remain out", "one more lap", "多跑一圈", "多留一圈",
            "再跑一圈", "再留一圈", "賴在外面", "赖在外面", "留在外面");
        var asksTyreDecision = ContainsAny(question.ToLowerInvariant(), "tyre", "tire", "slick", "wets", "drys", "輪胎", "轮胎", "雨胎", "乾胎", "干胎",
            "套胎", "該換", "该换", "要換", "要换", "合適", "合适");
        if (asksDefend) return new(EngineerIntent.RelativePaceBehind, PaceMode.Race, .86, "ptt-context");
        if (asksStayOut) return new(EngineerIntent.CanStayOut, PaceMode.Race, .86, "ptt-context");
        if (prior.TargetReference is "car_ahead" or "car_behind" &&
            Regex.IsMatch(question, @"corner|\bturn(?:s|ing)?\b|彎|弯", RegexOptions.IgnoreCase))
            return new(prior.TargetReference == "car_behind" ? EngineerIntent.CornersBehind : EngineerIntent.CornersAhead,
                null, .9, "ptt-context");
        if (asksTyreDecision && prior.Topic is "weather" or "tyres")
            return new(EngineerIntent.TyreRecommendation, PaceMode.Race, .86, "ptt-context");
        var intent = prior.Topic switch
        {
            "tyre_switch" => EngineerIntent.TyreSwitchPace,
            "weather" or "tyres" => EngineerIntent.TyreRecommendation,
            "wind" => EngineerIntent.Wind,
            "corners_ahead" => EngineerIntent.CornersAhead,
            "corners_behind" => EngineerIntent.CornersBehind,
            "fuel" => EngineerIntent.FuelStatus,
            "refuel_amount" => EngineerIntent.RefuelAmount,
            "session_remaining" => EngineerIntent.SessionRemaining,
            "session_status" => EngineerIntent.SessionStatus,
            "brake_bias" => EngineerIntent.BrakeBias,
            "rear_wing" => EngineerIntent.RearWing,
            "top_speed" => EngineerIntent.TopSpeed,
            "incident_status" => EngineerIntent.IncidentStatus,
            "personal_sector_trend" => EngineerIntent.PersonalSectorTrend,
            "session_debrief" => EngineerIntent.SessionDebrief,
            "stint_status" => EngineerIntent.StintStatus,
            "pit" => asksNow ? EngineerIntent.BoxNow : EngineerIntent.PitWindow,
            "car_ahead" => asksRelativePace ? EngineerIntent.RelativePaceAhead : EngineerIntent.CarAhead,
            "car_behind" => asksRelativePace ? EngineerIntent.RelativePaceBehind : EngineerIntent.CarBehind,
            "relative_pace_ahead" => EngineerIntent.RelativePaceAhead,
            "relative_pace_behind" => EngineerIntent.RelativePaceBehind,
            "can_stay_out" => EngineerIntent.CanStayOut,
            "should_defend" => EngineerIntent.RelativePaceBehind,
            "class_field" => EngineerIntent.ClassFieldQuery,
            "pace" => EngineerIntent.PaceTarget,
            "repairs" => EngineerIntent.Repairs,
            _ => EngineerIntent.Unknown
        };
        return intent == EngineerIntent.Unknown ? null : new(intent, PaceMode.Race, .86, "ptt-context");
    }

    private static bool IsAmbiguousFollowUp(string question)
    {
        var value = question.Trim().ToLowerInvariant();
        string[] phrases =
        [
            "what should i do", "what do i do", "what now", "and now", "how about now", "what about that",
            "is he faster", "is he quicker", "is he catching", "is he closing", "what about him",
            "should i do", "then what", "is that okay", "現在怎麼辦", "现在怎么办", "我現在該怎麼辦",
            "我现在该怎么办", "他比較快嗎", "他比较快吗", "佢快啲嗎", "他在追近嗎", "他在追近吗",
            "那怎麼辦", "那怎么办", "而家點", "咁點", "點算", "怎麼辦", "怎么办", "然後呢", "然后呢", "現在呢", "现在呢"
        ];
        return phrases.Any(value.Contains);
    }

    private static string? Topic(EngineerIntent intent) => intent switch
    {
        EngineerIntent.Weather or EngineerIntent.TrackState => "weather",
        EngineerIntent.Wind => "wind",
        EngineerIntent.CornersAhead => "corners_ahead",
        EngineerIntent.CornersBehind => "corners_behind",
        EngineerIntent.TyreSwitchPace => "tyre_switch",
        EngineerIntent.TyreRecommendation or EngineerIntent.TyrePaceComparison => "tyres",
        EngineerIntent.FuelStatus => "fuel",
        EngineerIntent.RefuelAmount => "refuel_amount",
        EngineerIntent.SessionRemaining => "session_remaining",
        EngineerIntent.SessionStatus => "session_status",
        EngineerIntent.PersonalSectorTrend => "personal_sector_trend",
        EngineerIntent.BrakeBias => "brake_bias",
        EngineerIntent.RearWing => "rear_wing",
        EngineerIntent.TopSpeed => "top_speed",
        EngineerIntent.IncidentStatus => "incident_status",
        EngineerIntent.SessionDebrief => "session_debrief",
        EngineerIntent.StintStatus => "stint_status",
        EngineerIntent.PitWindow or EngineerIntent.BoxNow => "pit",
        EngineerIntent.CarAhead => "car_ahead",
        EngineerIntent.CarBehind => "car_behind",
        EngineerIntent.RelativePaceAhead => "relative_pace_ahead",
        EngineerIntent.RelativePaceBehind => "relative_pace_behind",
        EngineerIntent.CanFinish => "can_finish",
        EngineerIntent.CanStayOut => "can_stay_out",
        EngineerIntent.ShouldDefend => "relative_pace_behind",
        EngineerIntent.ShouldPit => "pit",
        EngineerIntent.ClassFieldQuery => "class_field",
        EngineerIntent.PaceTarget or EngineerIntent.LapDelta => "pace",
        EngineerIntent.Damage or EngineerIntent.Repairs => "repairs",
        _ => null
    };

    private static string? SuggestedToolKey(EngineerIntent intent) => intent switch
    {
        EngineerIntent.TyreSwitchPace => "tyre_switch",
        EngineerIntent.TyrePaceComparison => "tyres",
        EngineerIntent.Wind => "wind",
        EngineerIntent.CornersAhead => "corners_ahead",
        EngineerIntent.CornersBehind => "corners_behind",
        EngineerIntent.Weather or EngineerIntent.TrackState or EngineerIntent.TyreRecommendation => "tyres",
        EngineerIntent.FuelStatus => "fuel",
        EngineerIntent.RefuelAmount => "refuel_amount",
        EngineerIntent.SessionRemaining => "session_remaining",
        EngineerIntent.SessionStatus => "session_status",
        EngineerIntent.PersonalSectorTrend => "personal_sector_trend",
        EngineerIntent.BrakeBias => "brake_bias",
        EngineerIntent.RearWing => "rear_wing",
        EngineerIntent.TopSpeed => "top_speed",
        EngineerIntent.IncidentStatus => "incident_status",
        EngineerIntent.SessionDebrief => "session_debrief",
        EngineerIntent.StintStatus => "stint_status",
        EngineerIntent.PitWindow or EngineerIntent.BoxNow => "pit_window",
        EngineerIntent.CarAhead => "car_ahead",
        EngineerIntent.CarBehind => "car_behind",
        EngineerIntent.RelativePaceAhead => "relative_pace_ahead",
        EngineerIntent.RelativePaceBehind => "relative_pace_behind",
        EngineerIntent.CanFinish => "can_finish",
        EngineerIntent.CanStayOut => "can_stay_out",
        EngineerIntent.ShouldDefend => "relative_pace_behind",
        EngineerIntent.ShouldPit => "should_pit",
        EngineerIntent.ClassFieldQuery => "class_field",
        EngineerIntent.PaceTarget or EngineerIntent.LapDelta => "pace_race",
        EngineerIntent.Damage or EngineerIntent.Repairs => "repairs",
        _ => null
    };

    private static string SessionKey(RaceSnapshot snapshot) =>
        $"{(snapshot.IsSimulated ? "simulation" : "iracing")}\n{snapshot.TrackName}\n{snapshot.TrackConfigName}\n{snapshot.SessionName}\n{snapshot.SessionType}";

    private sealed record PttContextTurn(DateTimeOffset Timestamp, int Lap, AiConversationTurn Contract);
}

public sealed class JsonlTraceStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public JsonlTraceStore(string path) { _path = path; Directory.CreateDirectory(Path.GetDirectoryName(path)!); }
    public async Task AppendAsync(EngineerReply reply, CancellationToken cancellationToken = default)
    {
        var line = JsonSerializer.Serialize(new { recordedAt = DateTimeOffset.UtcNow, reply }) + Environment.NewLine;
        await _gate.WaitAsync(cancellationToken);
        try { await File.AppendAllTextAsync(_path, line, cancellationToken); }
        finally { _gate.Release(); }
    }
}

public sealed class ModelExchangeTraceStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public string Path => _path;
    public ModelExchangeTraceStore(string path)
    {
        _path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
    }

    public async Task AppendAsync(ModelExchangeTrace trace, CancellationToken cancellationToken = default)
    {
        var line = JsonSerializer.Serialize(trace) + Environment.NewLine;
        await _gate.WaitAsync(cancellationToken);
        try { await File.AppendAllTextAsync(_path, line, cancellationToken); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<ModelExchangeTrace>> ReadRecentAsync(int maximum = 200,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return [];
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var lines = await File.ReadAllLinesAsync(_path, cancellationToken);
            return lines.TakeLast(Math.Max(1, maximum))
                .Select(line =>
                {
                    try { return JsonSerializer.Deserialize<ModelExchangeTrace>(line); }
                    catch { return null; }
                })
                .Where(trace => trace is not null)
                .Cast<ModelExchangeTrace>()
                .ToArray();
        }
        finally { _gate.Release(); }
    }
}
