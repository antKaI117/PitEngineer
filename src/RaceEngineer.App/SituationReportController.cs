using System.Diagnostics;
using RaceEngineer.Application;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal sealed record SituationReportView(
    Func<UiStrings> Strings,
    Func<string, string, string> Stage,
    Action<string> SetTranscript,
    Action<string> SetAnswer,
    Action<string, string> SetAutomaticAnswer,
    Action<string> ShowSubtitle,
    Action<string> SetEvidence,
    Action<string> AppendEvidence,
    Action<string> SetStatus,
    Action<int, string, double> SetProgress,
    Action<bool> SetReportButtonEnabled,
    Action<bool> SetTestButtonEnabled);

internal sealed class SituationReportController
{
    private readonly EngineerSettings _settings;
    private readonly RaceInteractionCoordinator _interactions;
    private readonly SpeechPlaybackCoordinator _speech;
    private readonly InteractionGate _gate;
    private readonly Func<RaceSnapshot?> _latestSnapshot;
    private readonly Func<bool> _pttActive;
    private readonly SituationReportView _view;

    public SituationReportController(
        EngineerSettings settings,
        RaceInteractionCoordinator interactions,
        SpeechPlaybackCoordinator speech,
        InteractionGate gate,
        Func<RaceSnapshot?> latestSnapshot,
        Func<bool> pttActive,
        SituationReportView view)
    {
        _settings = settings;
        _interactions = interactions;
        _speech = speech;
        _gate = gate;
        _latestSnapshot = latestSnapshot;
        _pttActive = pttActive;
        _view = view;
    }

    public async Task RunLiveCheckAsync()
    {
        if (_pttActive() || !_gate.TryEnter()) return;
        _view.SetTestButtonEnabled(false);
        _view.SetStatus(_view.Strings().Processing);
        _view.SetTranscript(IsEnglishUi ? "CHECK LIVE AUTO REPORT" : "检查即时自动播报");
        _view.SetAnswer(_view.Strings().CheckingTelemetry);
        try
        {
            var snapshot = FreshSnapshot(_latestSnapshot());
            if (snapshot is null)
            {
                _view.SetAnswer(_view.Strings().NoTelemetryOrQuestion);
                return;
            }
            var timer = Stopwatch.StartNew();
            var streamed = new SpeechPlaybackCoordinator.StreamedSpeechState();
            var prepared = await PrepareAsync(snapshot, automatic: true, "automatic_report_live_check", streamed);
            if (prepared.Report.SelectedItems.Count == 0)
            {
                _view.SetAnswer(IsEnglishVoice
                    ? "No live automatic-report event meets the threshold."
                    : "目前没有即时事件达到自动播报门槛。");
                _view.SetEvidence($"automatic_live_check · live telemetry · no selected event · {timer.Elapsed.TotalMilliseconds:0.0} ms");
                return;
            }
            Present(prepared, "automatic_live_check · live telemetry", timer.Elapsed);
            _view.SetProgress(25, _view.Stage("即时自动播报检查", "Live automatic report check"), timer.Elapsed.TotalMilliseconds);
            await CompleteSpeechAsync(prepared.Wording.Answer, streamed);
        }
        catch (Exception ex)
        {
            _view.SetAnswer(_view.Strings().RequestFailed);
            _view.SetEvidence($"automatic_live_check · {ex.Message}");
        }
        finally
        {
            _gate.Exit();
            _view.SetTestButtonEnabled(true);
            _view.SetStatus(_view.Strings().PttReady);
        }
    }

    public async Task RunAutomaticAsync(RaceSnapshot snapshot)
    {
        if (!_settings.EnableAutomaticReports || _pttActive() || !_gate.TryEnter()) return;
        try
        {
            var timer = Stopwatch.StartNew();
            var streamed = new SpeechPlaybackCoordinator.StreamedSpeechState();
            var prepared = await PrepareAsync(snapshot, automatic: true, "automatic_report", streamed);
            if (prepared.Report.SelectedItems.Count == 0) return;
            _view.SetTranscript(_view.Strings().AutomaticReports);
            Present(prepared, $"automatic_report · phase {prepared.Report.RacePhase}", timer.Elapsed,
                automaticEventKey: AutomaticEventKey(prepared.Report.SelectedItems));
            _view.SetProgress(25, _view.Stage("自动播报已触发", "Automatic report triggered"), timer.Elapsed.TotalMilliseconds);
            await CompleteSpeechAsync(prepared.Wording.Answer, streamed);
        }
        catch (Exception ex)
        {
            _view.SetEvidence($"automatic_report · {ex.Message}");
        }
        finally
        {
            _gate.Exit();
            _view.SetStatus(_view.Strings().PttReady);
        }
    }

    public async Task RunButtonReportAsync()
    {
        if (_pttActive() || !_gate.TryEnter()) return;
        _view.SetReportButtonEnabled(false);
        _view.SetStatus(_view.Strings().ReportReady);
        _view.SetTranscript(_view.Strings().ReportRequested);
        _view.SetAnswer(_view.Strings().CheckingTelemetry);
        _view.SetProgress(15, _view.Stage("本地战况权重分析", "Local situation scoring"), 0);
        try
        {
            var snapshot = FreshSnapshot(_latestSnapshot());
            if (snapshot is null)
            {
                _view.SetAnswer(_view.Strings().NoTelemetryOrQuestion);
                return;
            }
            var timer = Stopwatch.StartNew();
            var streamed = new SpeechPlaybackCoordinator.StreamedSpeechState();
            var prepared = await PrepareAsync(snapshot, automatic: false, "button_report", streamed);
            Present(prepared, $"situation_report · phase {prepared.Report.RacePhase}", timer.Elapsed, includeWarnings: true);
            _view.SetProgress(25, _view.Stage("战况分析完成", "Situation scoring complete"), timer.Elapsed.TotalMilliseconds);
            await CompleteSpeechAsync(prepared.Wording.Answer, streamed);
        }
        catch (Exception ex)
        {
            _view.SetAnswer(_view.Strings().RequestFailed);
            _view.SetEvidence(ex.Message);
        }
        finally
        {
            _gate.Exit();
            _view.SetReportButtonEnabled(true);
            _view.SetStatus(_view.Strings().PttReady);
        }
    }

    private Task<PreparedSituationReport> PrepareAsync(
        RaceSnapshot snapshot,
        bool automatic,
        string interactionMode,
        SpeechPlaybackCoordinator.StreamedSpeechState streamed) =>
        _interactions.PrepareSituationReportAsync(
            snapshot,
            _settings.UseModelForWording,
            _settings.VoiceLanguage,
            automatic,
            interactionMode,
            streamedSentenceReady: sentence =>
            {
                _view.ShowSubtitle(sentence.Text);
                _speech.BeginStreamedSpeech(streamed, sentence, _settings);
            });

    private void Present(PreparedSituationReport prepared, string evidencePrefix, TimeSpan elapsed,
        bool includeWarnings = false, string? automaticEventKey = null)
    {
        if (automaticEventKey is null) _view.SetAnswer(prepared.Wording.Answer);
        else _view.SetAutomaticAnswer(automaticEventKey, prepared.Wording.Answer);
        _view.ShowSubtitle(prepared.Wording.Answer);
        _interactions.RecordPresentedReport(prepared.Report, prepared.SourceSnapshot);
        var selected = prepared.Report.SelectedItems.Count == 0
            ? "stable fallback"
            : string.Join(", ", prepared.Report.SelectedItems.Select(item => $"{item.EventType} {item.Score:0.0}"));
        _view.SetEvidence($"{evidencePrefix} · {selected} · {elapsed.TotalMilliseconds:0.0} ms");
        if (prepared.Wording.UsedCloudModel)
            _view.AppendEvidence($" · {_settings.Provider} response used · model {prepared.Wording.ModelLatency.TotalMilliseconds:0} ms");
        else if (!string.IsNullOrWhiteSpace(prepared.Wording.ModelFailure))
            _view.AppendEvidence($" · {_settings.Provider} fallback: {prepared.Wording.ModelFailure}");
        if (includeWarnings && prepared.Report.Warnings.Count > 0)
            _view.AppendEvidence(" · " + string.Join("; ", prepared.Report.Warnings));
    }

    private static string AutomaticEventKey(IReadOnlyList<SituationReportItem> items)
    {
        return string.Join("+", items.Select(item => item.EventType switch
        {
            "rain_state" => $"{item.EventType}:{Math.Round(item.Metric)}",
            "same_class_pit_window" => $"{item.EventType}:{Math.Round(item.Metric)}",
            "net_class_position" or "opponent_position_loss" => $"{item.EventType}:{Math.Round(item.Metric)}",
            "tyre_crossover" or "tyre_switch_pace" => $"{item.EventType}:{Fact(item, "switch_direction")}:{Fact(item, "to_tyre_type")}:{Fact(item, "recommended_tyre_type")}",
            _ => item.EventType
        }));
    }

    private static string Fact(SituationReportItem item, string name) =>
        item.Facts.TryGetValue(name, out var value) ? value?.ToString() ?? "" : "";

    private Task CompleteSpeechAsync(string answer, SpeechPlaybackCoordinator.StreamedSpeechState state) =>
        _speech.CompleteStreamedSpeechAsync(answer, state, _settings,
            _view.Strings().LocalVoiceUnavailable, _view.Strings().TtsFallback);

    private bool IsEnglishUi => _settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    private bool IsEnglishVoice => _settings.VoiceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static RaceSnapshot? FreshSnapshot(RaceSnapshot? snapshot)
    {
        if (snapshot is null) return null;
        var age = DateTimeOffset.UtcNow - snapshot.Timestamp;
        return snapshot with { DataAge = age > snapshot.DataAge ? age : snapshot.DataAge };
    }
}
