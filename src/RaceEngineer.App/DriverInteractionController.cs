using System.Diagnostics;
using System.IO;
using System.Text.Json;
using RaceEngineer.Application;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal sealed record DriverInteractionView(
    Func<UiStrings> Strings,
    Func<string, string, string> Stage,
    Func<string> ExpectedSttText,
    Action<string> SetTranscript,
    Action<string> SetAnswer,
    Action<string> ShowSubtitle,
    Action<string> SetEvidence,
    Action<string> AppendEvidence,
    Action<string> SetStatus,
    Action<bool> SetPttRecording,
    Action<LocalTranscriptionResult> SetSttDiagnostic,
    Action<int, string, double> SetProgress);

internal sealed class DriverInteractionController : IDisposable
{
    private static readonly TimeSpan PttReleaseHangover = TimeSpan.FromMilliseconds(250);
    private readonly EngineerSettings _settings;
    private readonly RaceInteractionCoordinator _interactions;
    private readonly Func<RaceSnapshot?> _latestSnapshot;
    private readonly LocalVoiceRuntime _localVoice;
    private readonly SpeechPlaybackCoordinator _speechPlayback;
    private readonly RadioSpeechService _speech;
    private readonly VoiceServerClient _voiceServer;
    private readonly ExternalProviderRuntime _externalProviders;
    private readonly PitTireCommandCoordinator _pitTireCommands;
    private readonly IIracingPitCommandSender _pitCommandSender;
    private readonly PitCommandAuditStore _pitCommandAudit;
    private readonly JsonlTraceStore _trace;
    private readonly InteractionGate _gate;
    private readonly DriverInteractionView _view;
    private WaveInRecorder? _recorder;
    private LocalStreamingTranscriptionSession? _streamingStt;
    private string? _wavPath;
    private CancellationTokenSource? _pttLimit;

    public DriverInteractionController(
        EngineerSettings settings,
        RaceInteractionCoordinator interactions,
        Func<RaceSnapshot?> latestSnapshot,
        LocalVoiceRuntime localVoice,
        SpeechPlaybackCoordinator speechPlayback,
        RadioSpeechService speech,
        VoiceServerClient voiceServer,
        ExternalProviderRuntime externalProviders,
        PitTireCommandCoordinator pitTireCommands,
        IIracingPitCommandSender pitCommandSender,
        PitCommandAuditStore pitCommandAudit,
        JsonlTraceStore trace,
        InteractionGate gate,
        DriverInteractionView view)
    {
        _settings = settings;
        _interactions = interactions;
        _latestSnapshot = latestSnapshot;
        _localVoice = localVoice;
        _speechPlayback = speechPlayback;
        _speech = speech;
        _voiceServer = voiceServer;
        _externalProviders = externalProviders;
        _pitTireCommands = pitTireCommands;
        _pitCommandSender = pitCommandSender;
        _pitCommandAudit = pitCommandAudit;
        _trace = trace;
        _gate = gate;
        _view = view;
    }

    public bool IsPttDown { get; private set; }
    public bool IsSttTestMode { get; private set; }

    public bool SetSttTestMode(bool enabled)
    {
        if (IsPttDown || _gate.IsBusy) return false;
        IsSttTestMode = enabled;
        _view.SetStatus(enabled
            ? _view.Stage("专用 STT 测试已开启 · 输入预期文字后按住 F9", "STT-only test on · enter expected text, then hold F9")
            : _view.Strings().PttReady);
        return true;
    }

    public async Task AskTypedAsync(string question)
    {
        if (IsPttDown || !_gate.TryEnter()) return;
        try { await AskAsync(question); }
        finally { _gate.Exit(); }
    }

    private async Task<EngineerReply?> AskAsync(string question, RaceSnapshot? capturedSnapshot = null, bool speakReply = true)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            _view.SetAnswer(_view.Strings().NoTelemetryOrQuestion);
            return null;
        }
        question = RacingTranscriptNormalizer.Normalize(question);
        _view.SetTranscript(question);
        var snapshot = capturedSnapshot ?? _latestSnapshot();
        if (snapshot is null)
        {
            _view.SetAnswer(_settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? "No telemetry is available. Speech recognition succeeded, but the question was not submitted."
                : "目前没有可用的遥测数据。语音识别成功，但问题未提交。");
            return null;
        }
        var commandSnapshot = _latestSnapshot() ?? snapshot;
        if (await HandlePitTireCommandAsync(question, commandSnapshot, speakReply))
        {
            _interactions.ClearClarification();
            return null;
        }
        _view.SetAnswer(_view.Strings().CheckingTelemetry);
        try
        {
            var streamedSpeech = new SpeechPlaybackCoordinator.StreamedSpeechState();
            var analysisTimer = Stopwatch.StartNew();
            double? localAnalysisMilliseconds = null;
            LocalIntentClassification? semanticClassification = null;
            SetProgress(15, "本地遥测分析", "Local telemetry analysis");
            var ruleDecision = _interactions.DetectLocalIntent(question);
            IntentDecision? semanticDecision = null;
            var online = _settings.UseModelForWording && _interactions.OnlineQueryEnabled;
            streamedSpeech.OnlineQuestion = online;
            if (!online && _interactions.ShouldConsultSemanticIntent(question, ruleDecision) && _localVoice.SemanticIntentAvailable)
            {
                SetProgress(16, "本地语意分类", "Local semantic intent");
                try
                {
                    semanticClassification = await _localVoice.ClassifyIntentAsync(question);
                    var candidates = semanticClassification.Candidates
                        .Select(candidate => Enum.TryParse<EngineerIntent>(candidate.Intent, true, out var intent)
                            ? new SemanticIntentCandidate(intent, candidate.Score)
                            : new SemanticIntentCandidate(EngineerIntent.Unknown, candidate.Score))
                        .Where(candidate => candidate.Intent != EngineerIntent.Unknown)
                        .ToArray();
                    semanticDecision = _interactions.ResolveSemanticIntent(
                        question, ruleDecision, candidates, semanticClassification.Accepted);
                }
                catch (Exception ex) { Debug.WriteLine($"Semantic intent fallback: {ex.Message}"); }
            }
            var resolvedDecision = online ? ruleDecision : semanticDecision ??
                _interactions.FinalizeIntentDecision(question, ruleDecision, _settings.UseModelForWording);
            var reply = await _interactions.AnswerDriverQuestionAsync(
                question, snapshot, _settings.UseModelForWording, _settings.VoiceLanguage,
                modelRequestStarting: () =>
                {
                    localAnalysisMilliseconds = analysisTimer.Elapsed.TotalMilliseconds;
                    SetProgress(20, "等待模型回复", "Waiting for model response", localAnalysisMilliseconds.Value);
                },
                resolvedDecision: resolvedDecision,
                streamedSentenceReady: streamed =>
                {
                    _view.ShowSubtitle(streamed.Text);
                    _speechPlayback.BeginStreamedSpeech(streamedSpeech, streamed, _settings, speakReply);
                },
                secondTurnStarted: response => _speechPlayback.OnSecondTurn(response, _settings, speakReply));
            localAnalysisMilliseconds ??= analysisTimer.Elapsed.TotalMilliseconds;
            SetProgress(25, "分析完成", "Analysis complete", analysisTimer.Elapsed.TotalMilliseconds);
            _view.SetAnswer(reply.Answer);
            _view.ShowSubtitle(reply.Answer);
            var evidence = $"{reply.ToolResult.ToolName} · {_view.Strings().Confidence} {reply.ToolResult.Confidence:P0} · {reply.TotalLatency.TotalMilliseconds:0} ms" +
                $" · local {localAnalysisMilliseconds.Value:0.0} ms" +
                (semanticClassification is not null
                    ? $" · semantic {FormatSemanticCandidates(semanticClassification, semanticDecision)} {semanticClassification.ElapsedMilliseconds:0.0} ms"
                    : "") +
                (reply.ToolResult.Warnings.Count > 0 ? " · " + string.Join("; ", reply.ToolResult.Warnings) : "");
            _view.SetEvidence(evidence);
            if (!string.IsNullOrWhiteSpace(reply.ModelFailure))
                _view.AppendEvidence($" · {_settings.Provider} fallback: {reply.ModelFailure}");
            else if (reply.UsedCloudModel)
                _view.AppendEvidence($" · {_settings.Provider} response used");
            await _trace.AppendAsync(reply);
            if (speakReply)
                await CompleteSpeechAsync(reply.Answer, streamedSpeech);
            return reply;
        }
        catch (Exception ex)
        {
            _view.SetAnswer(_view.Strings().RequestFailed);
            _view.SetEvidence(ex.Message);
            return null;
        }
    }

    public void StartPtt()
    {
        if (IsPttDown || _gate.IsBusy) return;
        IsPttDown = true;
        _view.SetPttRecording(true);
        _view.SetStatus(_view.Strings().Recording);
        _wavPath = Path.Combine(Path.GetTempPath(), "iRacingRaceEngineer", $"ptt-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.wav");
        try
        {
            _speech.PlayCue(PttAudioCue.Listening);
            _recorder = new WaveInRecorder();
            if (_settings.UseLocalVoiceRuntime && _localVoice.SupportsStreamingStt)
            {
                try
                {
                    _streamingStt = _localVoice.BeginStreamingTranscription(_settings.SttLanguage);
                    _recorder.AudioCaptured += _streamingStt.AcceptAudio;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Streaming STT startup fallback: {ex.Message}");
                    _streamingStt?.Dispose();
                    _streamingStt = null;
                }
            }
            _recorder.Start();
            _pttLimit?.Dispose();
            _pttLimit = new CancellationTokenSource();
            _ = EnforcePttLimitAsync(_pttLimit.Token);
        }
        catch (Exception ex)
        {
            IsPttDown = false;
            _recorder?.Dispose();
            _recorder = null;
            _streamingStt?.Dispose();
            _streamingStt = null;
            _speech.PlayCue(PttAudioCue.Error);
            _view.SetStatus(_view.Strings().MicrophoneError + ex.Message);
        }
    }

    public async Task StopPttAsync()
    {
        if (!IsPttDown) return;
        IsPttDown = false;
        if (!_gate.TryEnter()) return;
        var pttLimit = _pttLimit;
        _pttLimit = null;
        pttLimit?.Cancel();
        pttLimit?.Dispose();
        _view.SetPttRecording(false);
        _view.SetStatus(_view.Strings().Processing);
        var question = "";
        var sttTest = IsSttTestMode;
        string? serverFailure = null;
        string? replyWavPath = null;
        try
        {
            var captured = FreshSnapshot(_latestSnapshot());
            if (_recorder is not null && _wavPath is not null)
            {
                // Keep the microphone open briefly after key-up. Drivers naturally
                // release F9 on the final syllable, while Windows audio drivers may
                // still hold that syllable in their capture buffer.
                await Task.Delay(PttReleaseHangover);
                _recorder.Stop(_wavPath);
                if (_streamingStt is not null) _recorder.AudioCaptured -= _streamingStt.AcceptAudio;
                _recorder.Dispose();
                _recorder = null;
                _speech.PlayCue(PttAudioCue.Processing);
                if (_settings.UseLocalVoiceRuntime)
                {
                    try
                    {
                        var timer = Stopwatch.StartNew();
                        SetProgress(5, "语音识别", "Speech recognition");
                        LocalTranscriptionResult transcription;
                        if (_streamingStt is not null)
                        {
                            try { transcription = await _streamingStt.FinishAsync(); }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"Streaming STT finalization fallback: {ex.Message}");
                                transcription = await _localVoice.TranscribeAsync(_wavPath, _settings.SttLanguage);
                            }
                            finally
                            {
                                _streamingStt.Dispose();
                                _streamingStt = null;
                            }
                        }
                        else transcription = await _localVoice.TranscribeAsync(_wavPath, _settings.SttLanguage);
                        question = transcription.Text;
                        _view.SetSttDiagnostic(transcription);
                        SetProgress(12, "语音识别完成", "Speech recognition complete", transcription.ElapsedMilliseconds);
                        _interactions.RecordExternalExchange(
                            sttTest ? "stt_test" : "ptt_question",
                            "speech_to_text",
                            $"Local {transcription.Engine} {ModelName(transcription.Model)}",
                            JsonSerializer.Serialize(new
                            {
                                requestedLanguage = _settings.SttLanguage,
                                transcription.AudioDurationMilliseconds,
                                transcription.CpuThreads,
                                transcription.BeamSize,
                                transcription.ModelWasLoaded,
                                transcription.Streaming,
                                transcription.StreamingTotalElapsedMilliseconds
                            }),
                            JsonSerializer.Serialize(new
                            {
                                transcript = transcription.Text,
                                transcription.DetectedLanguage,
                                transcription.LanguageProbability,
                                transcription.Confidence
                            }),
                            "success",
                            TimeSpan.FromMilliseconds(transcription.ElapsedMilliseconds > 0
                                ? transcription.ElapsedMilliseconds
                                : timer.Elapsed.TotalMilliseconds));
                        if (sttTest)
                        {
                            await ShowSttTestResultAsync(transcription);
                            return;
                        }
                    }
                    catch (LocalVoiceRuntimeRestartRequiredException ex)
                    {
                        var recoveryStatus = "Voice runtime restart failed.";
                        try
                        {
                            _view.SetStatus(_view.Strings().Processing);
                            await _localVoice.StartAsync(_settings);
                            _speechPlayback.WarmAcknowledgements(_settings);
                            recoveryStatus = $"Voice runtime restarted · {_localVoice.SchedulingStatus}";
                        }
                        catch (Exception restartException)
                        {
                            recoveryStatus += $" {restartException.Message}";
                        }
                        ShowSttFailure(ex.Message, recoveryStatus);
                        return;
                    }
                    catch (Exception ex)
                    {
                        ShowSttFailure(ex.Message, _localVoice.SchedulingStatus);
                        return;
                    }
                    if (await AskAsync(question, captured, speakReply: true) is null)
                        _speech.PlayCue(PttAudioCue.Error);
                    return;
                }
                if (_settings.UseVoiceServer && captured is not null)
                {
                    string? payload = null;
                    var timer = Stopwatch.StartNew();
                    try
                    {
                        var requestId = $"race-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}"[..34];
                        var telemetry = _interactions.BuildVoiceQuery(requestId, captured, _settings.VoiceLanguage);
                        payload = JsonSerializer.Serialize(telemetry);
                        var responseTask = _voiceServer.QueryAsync(_wavPath, telemetry, _settings.VoiceServerBaseUrl,
                            _settings.VoiceServerToken, _settings.AllowInsecureRemoteVoiceServer);
                        var preAudioTask = _speechPlayback.PlayPreAudioIfSlowAsync(responseTask, _settings, preferCopy: true);
                        var response = await responseTask;
                        await preAudioTask;
                        _interactions.RecordExternalExchange("ptt_question", "dual_pc_voice_server", "Voice Server",
                            payload, JsonSerializer.Serialize(new { response.RequestId, response.Transcript, response.EngineerText, response.TotalLatencyMs }),
                            "success", timer.Elapsed);
                        replyWavPath = Path.Combine(Path.GetTempPath(), "iRacingRaceEngineer", $"reply-{response.RequestId}.wav");
                        await File.WriteAllBytesAsync(replyWavPath, response.WaveAudio);
                        _view.SetTranscript(string.IsNullOrWhiteSpace(response.Transcript) ? _view.Strings().TranscriptUnavailable : response.Transcript);
                        var engineerText = string.IsNullOrWhiteSpace(response.EngineerText)
                            ? _view.Strings().ServerAudioReply
                            : response.EngineerText;
                        _view.SetAnswer(engineerText);
                        _view.ShowSubtitle(engineerText);
                        _view.SetEvidence($"Voice Server · {response.RequestId}" + (response.TotalLatencyMs is double ms ? $" · {ms:0} ms" : ""));
                        if (!string.IsNullOrWhiteSpace(response.Transcript))
                            _interactions.RecordExternalPttTurn(response.Transcript, captured);
                        await _speech.PlayWavAsync(replyWavPath);
                        return;
                    }
                    catch (Exception ex)
                    {
                        _interactions.RecordExternalExchange("ptt_question", "dual_pc_voice_server", "Voice Server",
                            payload ?? "{}", ex.Message, "error_local_fallback", timer.Elapsed);
                        serverFailure = ex.Message;
                    }
                }
                if (!string.IsNullOrWhiteSpace(_settings.TranscriptionBaseUrl))
                {
                    try { question = await _externalProviders.CreateTranscriptionProvider(_settings).TranscribeAsync(_wavPath); }
                    catch (Exception ex) { ShowSttFailure(ex.Message, serverFailure ?? ""); return; }
                }
                else
                {
                    ShowSttFailure(_view.Strings().LocalVoiceUnavailable, serverFailure ?? "");
                    return;
                }
            }
            if (await AskAsync(question, captured) is null) _speech.PlayCue(PttAudioCue.Error);
            if (serverFailure is not null)
                _view.AppendEvidence($" · {_view.Strings().VoiceServerFallback}: {serverFailure}");
        }
        finally
        {
            _recorder?.Dispose();
            _recorder = null;
            _streamingStt?.Dispose();
            _streamingStt = null;
            _gate.Exit();
            _view.SetStatus(IsSttTestMode
                ? _view.Stage("专用 STT 测试已开启 · 可再次按住 F9", "STT-only test on · hold F9 to test again")
                : _view.Strings().PttReady);
            DeleteTemporary(_wavPath);
            DeleteTemporary(replyWavPath);
            _wavPath = null;
        }
    }

    private async Task<bool> HandlePitTireCommandAsync(string question, RaceSnapshot snapshot, bool speakReply)
    {
        var command = _pitTireCommands.Handle(question, snapshot, _settings.EnablePitCommands,
            _settings.VoiceLanguage, DateTimeOffset.UtcNow);
        if (!command.Handled) return false;
        var answer = command.Answer;
        var outcome = command.Outcome;
        var sent = false;
        if (command.Execute && command.CompoundId is int compoundId)
        {
            var english = _settings.VoiceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);
            var authorized = await _pitCommandAudit.AppendAsync(new(DateTimeOffset.UtcNow,
                "execution_authorized", command.Category?.ToString(), command.CompoundId, false));
            if (!authorized)
            {
                answer = english ? "Tyre command cancelled because the audit record could not be written." : "无法写入稽核纪录，轮胎指令已取消。";
                outcome = "audit_failed_command_suppressed";
            }
            else
            {
                sent = _pitCommandSender.PrepareTires(compoundId);
                await Task.Delay(350);
                var latest = _latestSnapshot();
                var confirmed = sent && latest is { IsSimulated: false } && latest.PitTireCompoundId == compoundId;
                (answer, outcome) = !sent
                    ? (english ? "Tyre command failed. The pit selection was not changed." : "轮胎指令发送失败，维修站选择没有更改。", "send_failed")
                    : confirmed
                        ? (english ? "Confirmed. Tyre compound selected and four tyres requested for the next stop." : "已确认。下次进站的轮胎 compound 与四条轮胎服务已选好。", "telemetry_confirmed")
                        : (english ? "Command sent, but iRacing has not confirmed the tyre selection yet." : "指令已发送，但 iRacing 尚未确认轮胎选择。", "sent_unconfirmed");
            }
        }
        _view.SetTranscript(question);
        _view.SetAnswer(answer);
        _view.ShowSubtitle(answer);
        _view.SetEvidence($"pit_tire_command · {outcome}" +
            (command.CompoundId is int id ? $" · TireIndex {id}" : ""));
        _ = await _pitCommandAudit.AppendAsync(new(DateTimeOffset.UtcNow, outcome,
            command.Category?.ToString(), command.CompoundId, sent));
        if (speakReply) await SpeakAsync(answer);
        return true;
    }

    private async Task EnforcePttLimitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken);
            await StopPttAsync();
        }
        catch (OperationCanceledException) { }
    }

    private void ShowSttFailure(string error, string evidence)
    {
        _view.SetTranscript(_view.Strings().TranscriptUnavailable);
        _view.SetAnswer(_view.Strings().SttFailure + error);
        _view.SetEvidence(evidence);
        SetProgress(0, "语音识别失败，可重新按 F9", "Speech recognition failed — ready to retry");
        _speech.PlayCue(PttAudioCue.Error);
    }

    private async Task ShowSttTestResultAsync(LocalTranscriptionResult transcription)
    {
        var expected = _view.ExpectedSttText().Trim();
        var actual = transcription.Text.Trim();
        var similarity = CharacterSimilarity(expected, actual);
        LocalIntentClassification? semantic = null;
        IntentDecision? resolved = null;
        string? semanticError = null;
        if (_localVoice.SemanticIntentAvailable && !string.IsNullOrWhiteSpace(actual))
        {
            try
            {
                semantic = await _localVoice.ClassifyIntentAsync(actual);
                var rule = _interactions.DetectLocalIntent(actual);
                var candidates = semantic.Candidates
                    .Select(candidate => Enum.TryParse<EngineerIntent>(candidate.Intent, true, out var intent)
                        ? new SemanticIntentCandidate(intent, candidate.Score)
                        : new SemanticIntentCandidate(EngineerIntent.Unknown, candidate.Score))
                    .Where(candidate => candidate.Intent != EngineerIntent.Unknown)
                    .ToArray();
                resolved = _interactions.ResolveSemanticIntent(actual, rule, candidates, semantic.Accepted);
                _interactions.RecordExternalExchange(
                    "stt_test",
                    "semantic_top3",
                    "Local multilingual-e5-small",
                    JsonSerializer.Serialize(new { transcript = actual }),
                    JsonSerializer.Serialize(new
                    {
                        semantic.Candidates,
                        semantic.Margin,
                        selected = resolved.Intent.ToString(),
                        accepted = resolved.Intent != EngineerIntent.Unknown
                    }),
                    "success",
                    TimeSpan.FromMilliseconds(semantic.ElapsedMilliseconds));
            }
            catch (Exception ex)
            {
                semanticError = ex.Message;
            }
        }

        var english = _settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        _view.SetTranscript(string.IsNullOrWhiteSpace(actual)
            ? (english ? "No transcript returned" : "未返回转录文字")
            : actual);
        _view.SetAnswer(expected.Length == 0
            ? (english ? "STT test complete." : "STT 测试完成。")
            : english
                ? $"STT test complete — {similarity:P0} character match."
                : $"STT 测试完成 · 字符匹配率 {similarity:P0}。");

        var model = ModelName(transcription.Model);
        var language = string.IsNullOrWhiteSpace(transcription.DetectedLanguage) ? "?" : transcription.DetectedLanguage;
        var confidence = transcription.Confidence is double value ? $"{value:P0}" : "?";
        var total = transcription.StreamingTotalElapsedMilliseconds ?? transcription.ElapsedMilliseconds;
        var evidence = $"STT only · no telemetry / Poe / TTS · {transcription.Engine} {model} · " +
                       $"audio {transcription.AudioDurationMilliseconds:0} ms · STT {total:0} ms · " +
                       $"language {language} · confidence {confidence} · beam {transcription.BeamSize}";
        if (expected.Length > 0) evidence += $" · expected: {expected}";
        if (semantic is not null) evidence += $" · semantic {FormatSemanticCandidates(semantic, resolved)} {semantic.ElapsedMilliseconds:0.0} ms";
        else if (semanticError is not null) evidence += $" · semantic unavailable: {semanticError}";
        _view.SetEvidence(evidence);
        SetProgress(100, "STT 测试完成", "STT test complete", total);
    }

    private static double CharacterSimilarity(string expected, string actual)
    {
        var left = NormalizeForComparison(expected);
        var right = NormalizeForComparison(actual);
        if (left.Length == 0) return right.Length == 0 ? 1 : 0;
        if (right.Length == 0) return 0;
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return Math.Clamp(1d - (double)previous[right.Length] / Math.Max(left.Length, right.Length), 0, 1);
    }

    private static string NormalizeForComparison(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(character => char.ToLowerInvariant(ToSimplifiedForComparison(character))).ToArray());

    private static char ToSimplifiedForComparison(char value) => value switch
    {
        '餘' => '余', '勢' => '势', '況' => '况', '賽' => '赛', '狀' => '状', '個' => '个',
        '車' => '车', '現' => '现', '麼' => '么', '還' => '还', '頭' => '头', '離' => '离',
        '這' => '这', '數' => '数', '濕' => '湿', '氣' => '气', '號' => '号', '組' => '组',
        '別' => '别', '後' => '后', '進' => '进', '應' => '应', '該' => '该', '夠' => '够',
        _ => value
    };

    private Task SpeakAsync(string answer) => _speechPlayback.SpeakAsync(answer, _settings,
        _view.Strings().LocalVoiceUnavailable, _view.Strings().TtsFallback);

    private Task CompleteSpeechAsync(string answer, SpeechPlaybackCoordinator.StreamedSpeechState state) =>
        _speechPlayback.CompleteStreamedSpeechAsync(answer, state, _settings,
            _view.Strings().LocalVoiceUnavailable, _view.Strings().TtsFallback);

    private void SetProgress(int percent, string chinese, string english, double elapsed = 0) =>
        _view.SetProgress(percent, _view.Stage(chinese, english), elapsed);

    private static string ModelName(string model)
    {
        var name = Path.GetFileName(model.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.StartsWith("faster-whisper-", StringComparison.OrdinalIgnoreCase)
            ? name["faster-whisper-".Length..]
            : name;
    }

    private static string FormatSemanticCandidates(LocalIntentClassification classification, IntentDecision? selected)
    {
        if (classification.Candidates.Count == 0)
            return $"{(classification.Accepted ? classification.Intent : "Unknown")} {classification.Score:P0}/{classification.Margin:0.000}";
        var candidates = string.Join(", ", classification.Candidates.Take(3)
            .Select(candidate => $"{candidate.Intent} {candidate.Score:P0}"));
        return $"top-3 [{candidates}] · margin {classification.Margin:0.000}" +
               (selected?.Intent is not null and not EngineerIntent.Unknown ? $" · selected {selected.Intent}" : " · ambiguous");
    }

    private static RaceSnapshot? FreshSnapshot(RaceSnapshot? snapshot)
    {
        if (snapshot is null) return null;
        var age = DateTimeOffset.UtcNow - snapshot.Timestamp;
        return snapshot with { DataAge = age > snapshot.DataAge ? age : snapshot.DataAge };
    }

    private static void DeleteTemporary(string? path)
    {
        try { if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        _pttLimit?.Cancel();
        _pttLimit?.Dispose();
        _recorder?.Dispose();
        _streamingStt?.Dispose();
        DeleteTemporary(_wavPath);
    }
}
