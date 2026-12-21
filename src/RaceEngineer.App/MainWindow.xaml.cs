using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RaceEngineer.Application;
using RaceEngineer.Core;

namespace RaceEngineer.App;

public partial class MainWindow : Window
{
    private readonly DemoTelemetrySource _demoTelemetry = new();
    private readonly AutoTelemetrySource _telemetry;
    private readonly TelemetryCaptureService _telemetryCapture;
    private readonly TelemetryRecordingService _telemetryRecorder;
    private readonly EngineerSettings _settings = new();
    private readonly RaceInteractionCoordinator _interactions;
    private readonly IRaceArchives _archives;
    private readonly PitBenchmarkManager _pitBenchmarks;
    private readonly RadioSpeechService _speech = new();
    private readonly VoiceServerClient _voiceServer = new();
    private readonly LocalVoiceRuntime _localVoice = new();
    private readonly ExternalProviderRuntime _externalProviders = new();
    private readonly SpeechPlaybackCoordinator _speechPlayback;
    private readonly EngineerSettingsStore _settingsStore;
    private readonly InteractionGate _interactionGate = new();
    private readonly DriverInteractionController _driverInteractions;
    private readonly SituationReportController _situationReports;
    private readonly RadioConversationHistory _conversationHistory = new();
    private readonly RadioSubtitleOverlay _subtitleOverlay;
    private readonly string _dataDirectory;
    private readonly ModelExchangeTraceStore _modelTraceStore;
    private readonly DispatcherTimer _timer;
    private GlobalPttHook? _pttHook;
    private GlobalPttHook? _reportHook;
    private RaceSnapshot? _latest;
    private UiStrings _strings = UiLocalization.Get(UiLocalization.Chinese);
    private RequestLogWindow? _requestLogWindow;
    private bool _subtitleLayoutEditing;
    private bool _voiceStarting;
    private RaceSnapshot? _demoSnapshotBeforeEnable;
    private VoiceStartupDiagnostic? _voiceStartupFailure;

    public MainWindow()
    {
        _telemetry = new(new IracingSharedMemorySource(), _demoTelemetry);
        InitializeComponent();
        ConversationHistoryList.ItemsSource = _conversationHistory.Entries;
        _subtitleOverlay = new RadioSubtitleOverlay();
        _speechPlayback = new(_speech, _localVoice, Stage, LocalizeVoiceStage,
            (percent, stage, elapsed) => UpdateVoiceProgress(percent, stage, elapsed ?? 0),
            message => EvidenceText.Text += message,
            message => RadioStatus.Text = message);
        _dataDirectory = EngineerSettingsStore.ResolveDataDirectory();
        var history = new RaceEngineer.Persistence.RaceDatabase(Path.Combine(_dataDirectory, "race-history"));
        _archives = history;
        _interactions = new(GetLatestSnapshot, database: history);
        _telemetryRecorder = new(Path.Combine(_dataDirectory, "telemetry-recordings"));
        _telemetryCapture = new(_telemetry, snapshot =>
        {
            _interactions.ObserveHighFrequency(snapshot);
            _telemetryRecorder.Observe(snapshot);
        });
        _settingsStore = new(_dataDirectory);
        _settingsStore.LoadInto(_settings);
        _interactions.SetCornerReferencePreference(_settings.UseCornerTurnNumbers);
        _settings.ApiKey = SessionSecretLoader.LoadPoeApiKey();
        _subtitleOverlay.ApplyLayout(_settings.SubtitleOverlayLeft, _settings.SubtitleOverlayTop,
            _settings.SubtitleOverlayWidth, _settings.SubtitleOverlayScale);
        _pitBenchmarks = new(new JsonPitBenchmarkStore(Path.Combine(_dataDirectory, "pit_benchmarks.json")));
        var trace = new JsonlTraceStore(Path.Combine(_dataDirectory, "traces.jsonl"));
        _modelTraceStore = new(Path.Combine(_dataDirectory, "model-exchanges.jsonl"));
        _interactions.ModelExchangeLogged += ModelExchangeLogged;

        _driverInteractions = new(_settings, _interactions, GetLatestSnapshot, _localVoice,
            _speechPlayback, _speech, _voiceServer, _externalProviders,
            new PitTireCommandCoordinator(), new IracingPitCommandSender(),
            new PitCommandAuditStore(Path.Combine(_dataDirectory, "pit-command-audit.jsonl")),
            trace, _interactionGate,
            new(() => _strings, Stage,
                () => QuestionBox.Text,
                SetTranscriptText,
                SetAnswerText,
                ShowRadioSubtitle,
                text => EvidenceText.Text = text,
                text => EvidenceText.Text += text,
                text => RadioStatus.Text = text,
                recording => PttButton.Background = new SolidColorBrush(recording
                    ? Color.FromRgb(165, 53, 39) : Color.FromRgb(217, 85, 64)),
                UpdateSttDiagnostic,
                UpdateVoiceProgress));
        _situationReports = new(_settings, _interactions, _speechPlayback, _interactionGate,
            GetLatestSnapshot, () => _driverInteractions.IsPttDown,
            new(() => _strings, Stage,
                SetTranscriptText,
                SetAnswerText,
                SetAutomaticAnswerText,
                ShowRadioSubtitle,
                text => EvidenceText.Text = text,
                text => EvidenceText.Text += text,
                text => RadioStatus.Text = text,
                UpdateVoiceProgress,
                enabled => ReportButton.IsEnabled = enabled,
                enabled => AutoReportTestButton.IsEnabled = enabled));
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, PollTelemetry, Dispatcher);
        Loaded += OnLoaded;
        Closing += DrainBeforeClose;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySettingsToUi();
        if (_conversationHistory.Entries.Count == 0)
            AddConversationEntry(false, _strings.Engineer, _strings.Ready);
        _pttHook = new GlobalPttHook(_settings.PttVirtualKey);
        _pttHook.Pressed += () => Dispatcher.BeginInvoke(() => { if (!_voiceStarting) _driverInteractions.StartPtt(); });
        _pttHook.Released += () => Dispatcher.BeginInvoke(async () => await _driverInteractions.StopPttAsync());
        try { _pttHook.Install(); } catch (Exception ex) { RadioStatus.Text = _strings.GlobalPttUnavailable + ex.Message; }
        _reportHook = new GlobalPttHook(_settings.ReportVirtualKey);
        _reportHook.Pressed += () => Dispatcher.BeginInvoke(async () =>
        {
            if (!_voiceStarting) await _situationReports.RunButtonReportAsync();
        });
        try { _reportHook.Install(); } catch (Exception ex) { RadioStatus.Text = _strings.GlobalReportUnavailable + ex.Message; }
        _telemetryCapture.Start();
        _timer.Start();
        await RestartLocalVoiceRuntimeAsync();
    }

    private void PollTelemetry(object? sender, EventArgs e)
    {
        UpdateDemoToggle();
        if (_replaySeeking) return;
        UpdateTelemetryRecordingUi();
        var snapshot = GetLatestSnapshot();
        UpdateReplayBar(snapshot);
        if (snapshot is null || !_telemetryCapture.LastReadSucceeded)
        {
            _interactions.Disconnect();
            ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(249, 112, 102));
            ConnectionText.Text = _strings.WaitingForIRacing;
            return;
        }
        _latest = snapshot;
        _interactions.Observe(snapshot);
        var benchmark = _pitBenchmarks.Observe(snapshot);
        if (benchmark is not null) HandlePitBenchmarkUpdate(benchmark);
        ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(54, 211, 153));
        ConnectionText.Text = snapshot.IsSimulated
            ? _demoTelemetry.ReplayEnabled ? Stage("真实录制回放 · 1x", "Recorded replay · 1x") : _strings.SimulationActive
            : _strings.IRacingConnected;
        ConnectionText.Text += _interactions.DatabaseWarning is string warning
            ? $" · SQLite: {warning}" : " · SQLite";
        LapValue.Text = snapshot.Lap.ToString();
        FuelValue.Text = snapshot.FuelLiters is double fuel ? $"{fuel:0.0} L" : "—";
        LastLapValue.Text = snapshot.LastLapSeconds is double lap ? FormatLap(lap) : "—";
        PositionValue.Text = snapshot.ClassPosition?.ToString() ?? "—";
        TrackValue.Text = WetnessDisplay(snapshot.Weather.TrackWetness);
        AgeValue.Text = $"{snapshot.DataAge.TotalMilliseconds:0} ms";
        if (!_voiceStarting && _settings.EnableAutomaticReports && !_driverInteractions.IsPttDown && !_interactionGate.IsBusy &&
            !(snapshot.IsSimulated && _demoTelemetry.ReplayEnabled && _demoTelemetry.Playback.Paused))
            _ = _situationReports.RunAutomaticAsync(snapshot);
    }

    private void PitBenchmarkClick(object sender, RoutedEventArgs e)
    {
        var english = IsEnglishUi;
        SetTranscriptText(english ? "PIT BENCHMARK" : "维修站 Benchmark");
        var result = _pitBenchmarks.Start(GetLatestSnapshot());
        SetAnswerText(result.Code switch
        {
            "armed" => english ? "Benchmark armed. Pit this lap, then complete sector one at race pace." : "Benchmark 已准备。今圈进站，出站后以比赛速度完成 Sector 1。",
            "practice_only" => english ? "Pit benchmark recording is only available in practice." : "Pit benchmark 只能在练习赛记录。",
            "clean_lap_required" => english ? "Complete a valid clean lap before recording a pit benchmark." : "请先完成一个有效干净圈，再记录 Pit benchmark。",
            "sector_data_unavailable" => english ? "Track sector data is unavailable, so the benchmark cannot start." : "目前没有赛道 Sector 数据，无法开始 benchmark。",
            "already_on_pit_road" => english ? "Start the benchmark before entering pit road." : "请在进入 Pit Lane 前开始 benchmark。",
            "telemetry_stale" => english ? "Telemetry is stale. Benchmark not started." : "遥测数据已过期，未开始 benchmark。",
            "real_iracing_required" => english ? "A real iRacing practice session is required." : "需要真实 iRacing 练习赛，Demo 数据不能记录。",
            _ => english ? "No live iRacing telemetry is available." : "目前没有可用的 iRacing 遥测。"
        });
        EvidenceText.Text = $"pit_benchmark · {result.Code}" +
            (_pitBenchmarks.BestBaselineSeconds is double baseline ? $" · baseline {baseline:0.000} s" : "");
    }

    private void HandlePitBenchmarkUpdate(PitBenchmarkUpdate update)
    {
        var english = IsEnglishUi;
        if (update.Code == "baseline_ready")
            RadioStatus.Text = Stage("进站基准已准备 · 进站前点击「记录进站损失」", "Pit benchmark ready · click Record Pit Loss before entering");
        else if (update.Code == "enter_pits_this_lap")
            SetAnswerText(english ? "Benchmark running. Pit this lap." : "Benchmark 记录中，今圈进站。");
        else if (update.Code == "completed" && update.Record is not null)
        {
            SetTranscriptText(english ? "PIT BENCHMARK COMPLETE" : "Pit benchmark 完成");
            SetAnswerText(_pitBenchmarks.LastSaveSucceeded
                ? english ? $"Pit-stop loss recorded: {update.Record.TimeLoss:0.0} seconds." : $"已记录进站损失：{update.Record.TimeLoss:0.0} 秒。"
                : english ? $"Pit-stop loss calculated as {update.Record.TimeLoss:0.0} seconds, but the file could not be saved." : $"进站损失为 {update.Record.TimeLoss:0.0} 秒，但无法保存文件。");
            EvidenceText.Text = $"pit_benchmark · {update.Record.TrackName} · fuel {update.Record.FuelLitres} L · " +
                (_pitBenchmarks.LastSaveSucceeded ? "saved" : "save failed");
            if (!_interactionGate.IsBusy) _ = SpeakReplyAsync(AnswerText.Text);
        }
        else if (update.Code is "invalid_time_loss" or "recording_conditions_lost" or "session_reset")
        {
            SetAnswerText(english ? "Pit benchmark cancelled because the recorded stop was not valid." : "这次停站数据无效，Pit benchmark 已取消。");
            EvidenceText.Text = $"pit_benchmark · {update.Code}";
        }
    }

    private void RequestLogClick(object sender, RoutedEventArgs e)
    {
        if (_requestLogWindow is null)
        {
            _requestLogWindow = new(_modelTraceStore, _settings.Language) { Owner = this };
            _requestLogWindow.Closed += (_, _) => _requestLogWindow = null;
            _requestLogWindow.Show();
        }
        else
        {
            if (_requestLogWindow.WindowState == WindowState.Minimized) _requestLogWindow.WindowState = WindowState.Normal;
            _requestLogWindow.Activate();
        }
    }

    private async void ModelExchangeLogged(ModelExchangeTrace trace)
    {
        try
        {
            await _modelTraceStore.AppendAsync(trace);
            if (_requestLogWindow is not null)
                await Dispatcher.InvokeAsync(() => _requestLogWindow?.Add(trace));
        }
        catch { }
    }

    private async void SendTextClick(object sender, RoutedEventArgs e) => await _driverInteractions.AskTypedAsync(QuestionBox.Text);
    private async void QuestionBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        await _driverInteractions.AskTypedAsync(QuestionBox.Text);
    }
    private void ClearConversationClick(object sender, RoutedEventArgs e)
    {
        _conversationHistory.Clear();
        _interactions.ClearDriverConversation();
        HistoryCountText.Text = "0";
    }

    private void SetTranscriptText(string text)
    {
        TranscriptText.Text = text;
        // Automatic reports originate from the engineer, not the driver. The final
        // engineer message is still added by SetAnswerText.
        if (text == _strings.AutomaticReports) return;
        AddConversationEntry(true, IsEnglishUi ? "DRIVER" : "车手", text);
    }

    private void SetAnswerText(string text)
    {
        var transient = IsTransientAnswer(text);
        text = ChineseRadioText.Format(text, _settings.VoiceLanguage);
        AnswerText.Text = text;
        if (transient) return;
        AddConversationEntry(false, IsEnglishUi ? "ENGINEER" : "工程师", text);
    }

    private void SetAutomaticAnswerText(string eventKey, string text)
    {
        var transient = IsTransientAnswer(text);
        text = ChineseRadioText.Format(text, _settings.VoiceLanguage);
        AnswerText.Text = text;
        if (transient) return;
        var entry = _conversationHistory.AddOrUpdateAutomatic(
            eventKey, IsEnglishUi ? "ENGINEER" : "工程师", text);
        if (entry is null) return;
        HistoryCountText.Text = _conversationHistory.Entries.Count.ToString();
        ConversationHistoryList.ScrollIntoView(entry);
    }

    private bool IsTransientAnswer(string text) =>
        text == _strings.CheckingTelemetry ||
        text == _strings.ReportReady ||
        text.Contains("checking telemetry", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("正在检查遥测", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("building situation report", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("正在生成战况", StringComparison.OrdinalIgnoreCase);

    private void AddConversationEntry(bool isDriver, string speaker, string text)
    {
        var entry = _conversationHistory.Add(isDriver, speaker, text);
        if (entry is null) return;
        HistoryCountText.Text = _conversationHistory.Entries.Count.ToString();
        ConversationHistoryList.ScrollIntoView(entry);
    }
    private async void ReportClick(object sender, RoutedEventArgs e) => await _situationReports.RunButtonReportAsync();
    private async void AutoReportTestClick(object sender, RoutedEventArgs e) => await _situationReports.RunLiveCheckAsync();
    private void SettingsButtonClick(object sender, RoutedEventArgs e)
    {
        DrivePage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
    }

    private void CloseSettingsClick(object sender, RoutedEventArgs e) => ShowDrivePage();

    private void ShowDrivePage()
    {
        SettingsPage.Visibility = Visibility.Collapsed;
        DrivePage.Visibility = Visibility.Visible;
    }
    private void SubtitleOverlayPreviewClick(object sender, RoutedEventArgs e) => ShowRadioSubtitle(
        IsEnglishUi
            ? "Radio subtitles are ready. This message will disappear automatically."
            : "无线电字幕已准备好，这条消息会自动消失。");

    private void SubtitleOverlayLayoutClick(object sender, RoutedEventArgs e)
    {
        if (!_subtitleLayoutEditing)
        {
            if (SubtitleOverlayCheck.IsChecked != true) SubtitleOverlayCheck.IsChecked = true;
            _subtitleOverlay.BeginLayoutEdit(IsEnglishUi);
            _subtitleLayoutEditing = true;
        }
        else
        {
            SaveSubtitleOverlayLayout();
        }
        ApplySubtitleLayoutLanguage();
    }

    private void SubtitleOverlayResetClick(object sender, RoutedEventArgs e)
    {
        _subtitleOverlay.ResetLayout();
        if (_subtitleLayoutEditing)
        {
            _subtitleOverlay.CancelLayoutEdit();
            _subtitleLayoutEditing = false;
            ApplySubtitleLayoutLanguage();
        }
        _settings.SubtitleOverlayLeft = null;
        _settings.SubtitleOverlayTop = null;
        _settings.SubtitleOverlayWidth = null;
        _settings.SubtitleOverlayScale = 1;
        _settingsStore.Save(_settings);
        if (!_subtitleLayoutEditing) ShowRadioSubtitle(IsEnglishUi
            ? "Radio subtitle layout reset."
            : "无线电字幕布局已重置。");
    }

    private void SaveSubtitleOverlayLayout()
    {
        if (!_subtitleLayoutEditing) return;
        var layout = _subtitleOverlay.EndLayoutEdit();
        _settings.SubtitleOverlayLeft = layout.Left;
        _settings.SubtitleOverlayTop = layout.Top;
        _settings.SubtitleOverlayWidth = layout.Width;
        _settings.SubtitleOverlayScale = layout.Scale;
        _settingsStore.Save(_settings);
        _subtitleLayoutEditing = false;
    }

    private void ShowRadioSubtitle(string message)
    {
        message = ChineseRadioText.Format(message, _settings.VoiceLanguage);
        if (!_settings.EnableSubtitleOverlay) return;
        _subtitleOverlay.ShowSubtitle(message, _settings.VoiceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase));
    }
    private void SttTestModeClick(object sender, RoutedEventArgs e)
    {
        var enabled = !_driverInteractions.IsSttTestMode;
        if (!_driverInteractions.SetSttTestMode(enabled)) return;
        SttTestModeButton.Content = enabled
            ? (IsEnglishUi ? "STT TEST: ON" : "STT 测试：已开启")
            : (IsEnglishUi ? "TEST STT ONLY" : "专用 STT 测试");
        SttTestModeButton.Background = new SolidColorBrush(enabled
            ? Color.FromRgb(22, 125, 91)
            : Color.FromRgb(66, 93, 120));
        if (enabled)
        {
            ShowDrivePage();
            TranscriptText.Text = ReplaceRadioKeyHints(IsEnglishUi ? "Enter the phrase you will say above, then hold F9." : "请先在左侧输入你将要说的句子，然后按住 F9。");
            AnswerText.Text = IsEnglishUi ? "Only STT and semantic Top-3 will run." : "只会执行 STT 和语义 Top-3。";
            EvidenceText.Text = "No telemetry / Poe / TTS";
            QuestionBox.Focus();
            QuestionBox.SelectAll();
        }
    }
    private void PttDown(object sender, MouseButtonEventArgs e) { PttButton.CaptureMouse(); _driverInteractions.StartPtt(); }
    private async void PttUp(object sender, MouseButtonEventArgs e) { PttButton.ReleaseMouseCapture(); await _driverInteractions.StopPttAsync(); }
    private async void PttMouseLeave(object sender, MouseEventArgs e) { if (_driverInteractions.IsPttDown && e.LeftButton == MouseButtonState.Released) await _driverInteractions.StopPttAsync(); }
    private void DemoToggleClick(object sender, RoutedEventArgs e)
    {
        if (_interactionGate.IsBusy || _driverInteractions.IsPttDown)
        {
            RadioStatus.Text = Stage("请在通话结束后切换 Demo。", "Switch Demo after the radio interaction finishes.");
            return;
        }
        var enable = !_telemetry.SimulationEnabled;
        if (enable && !_telemetry.CanUseSimulation) return;
        if (enable) _demoSnapshotBeforeEnable = _telemetryCapture.Latest;
        _telemetry.SimulationEnabled = enable;
        if (_latest?.IsSimulated == true) _latest = null;
        if (!enable && !_telemetry.IsConnected) _interactions.Disconnect();
        _interactions.ClearDriverConversation();
        if (GetLatestSnapshot() is null)
        {
            LapValue.Text = FuelValue.Text = LastLapValue.Text = PositionValue.Text = TrackValue.Text = AgeValue.Text = "—";
            ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(249, 112, 102));
            ConnectionText.Text = _strings.WaitingForIRacing;
            UpdateReplayBar(null);
        }
        UpdateDemoToggle();
    }

    private void UpdateDemoToggle()
    {
        var enabled = _telemetry.SimulationEnabled;
        DemoToggleButton.Content = enabled ? Stage("关闭 Demo", "Disable Demo") : Stage("开启 Demo", "Enable Demo");
        DemoToggleButton.IsEnabled = enabled || _telemetry.CanUseSimulation;
        DemoToggleButton.ToolTip = enabled
            ? Stage("停止使用模拟数据。", "Stop using simulated data.")
            : _telemetry.CanUseSimulation
                ? Stage("没有真实 iRacing 遥测时使用模拟数据。", "Use simulated data while iRacing telemetry is unavailable.")
                : Stage("本次运行已连接 iRacing，不能切换为模拟数据。", "iRacing was connected in this app session; Demo is unavailable.");
    }

    private void DemoSourceChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsLoaded || DemoSourceBox is null) return;
        if (_interactionGate.IsBusy || _driverInteractions.IsPttDown)
        {
            DemoSourceBox.SelectedIndex = _demoTelemetry.ReplayEnabled ? 1 : 0;
            RadioStatus.Text = Stage("请在通话结束后切换测试数据。", "Switch test data after the radio interaction finishes.");
            return;
        }
        try
        {
            _demoTelemetry.SelectReplay(DemoSourceBox.SelectedIndex == 1);
            RadioStatus.Text = Stage("已切换测试数据；分析历史将重新建立。", "Test data switched; analysis history will rebuild.");
        }
        catch (Exception ex)
        {
            DemoSourceBox.SelectedIndex = _demoTelemetry.ReplayEnabled ? 1 : 0;
            RadioStatus.Text = Stage("无法开启录制回放：", "Cannot open recorded replay: ") + ex.Message;
        }
    }

    private void UpdateVoiceProgress(int percent, string stage, double elapsedMilliseconds = 0)
    {
        VoiceProgressBar.Value = Math.Clamp(percent, 0, 100);
        VoiceProgressText.Text = stage;
        VoiceProgressTiming.Text = elapsedMilliseconds > 0 ? $"{elapsedMilliseconds:0} ms" : "";
    }

    private void UpdateSttDiagnostic(LocalTranscriptionResult result)
    {
        var model = Path.GetFileName(result.Model.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Replace("faster-whisper-", "", StringComparison.OrdinalIgnoreCase);
        var language = string.IsNullOrWhiteSpace(result.DetectedLanguage) ? "?" : result.DetectedLanguage;
        var confidence = result.Confidence is double value ? $" · {value:P0}" : "";
        var mode = result.Streaming
            ? (IsEnglishUi ? "streaming" : "串流")
            : (IsEnglishUi ? "full audio" : "整段音频");
        var total = result.StreamingTotalElapsedMilliseconds is double totalMs
            ? $" · {(IsEnglishUi ? "PTT total" : "PTT 總計")} {totalMs:0} ms"
            : "";
        LastSttDiagnosticText.Text = IsEnglishUi
            ? $"Last STT: {result.Engine} / {model} · {mode} · final {result.ElapsedMilliseconds:0} ms{total} / {result.AudioDurationMilliseconds:0} ms audio · {language}{confidence} · {result.CpuThreads} threads"
            : $"最近 STT：{result.Engine} / {model} · {mode} · 收尾 {result.ElapsedMilliseconds:0} ms{total} / 音频 {result.AudioDurationMilliseconds:0} ms · {language}{confidence} · {result.CpuThreads} 线程";
    }

    private string LocalizeVoiceStage(string stage) => stage switch
    {
        "TTS synthesis" => Stage("语音合成", "TTS synthesis"),
        "Kokoro synthesis" => Stage("Kokoro 语音合成", "Kokoro synthesis"),
        "Piper synthesis" => Stage("Piper 语音合成", "Piper synthesis"),
        "Radio FX processing" => Stage("无线电效果处理", "Radio FX processing"),
        "Radio FX complete" => Stage("无线电效果完成", "Radio FX complete"),
        _ => stage
    };

    private string Stage(string chinese, string english) => ReplaceRadioKeyHints(IsEnglishUi ? english : chinese);
    private bool IsEnglishUi => _settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    private static string FormatLap(double seconds) => $"{(int)(seconds / 60)}:{seconds % 60:00.000}";
    private string WetnessDisplay(TrackWetnessState? state) => state switch
    {
        TrackWetnessState.Dry or TrackWetnessState.MostlyDry => _strings.Dry,
        >= TrackWetnessState.VeryLightlyWet => _strings.Wet,
        _ => "—"
    };

    private async Task RestartLocalVoiceRuntimeAsync()
    {
        if (_voiceStarting) return;
        _speechPlayback.ResetAcknowledgements();
        if (!_settings.UseLocalVoiceRuntime)
        {
            _localVoice.Stop();
            _voiceStartupFailure = null;
            RenderVoiceStartupFailure();
            return;
        }
        _voiceStarting = true;
        var total = Stopwatch.StartNew();
        var stageTime = Stopwatch.StartNew();
        var stage = VoiceStartupStage.AssetVerification;
        void SetStage(VoiceStartupStage next)
        {
            stage = next;
            stageTime.Restart();
            UpdateVoiceProgress(next switch
            {
                VoiceStartupStage.RuntimeStart => 52, VoiceStartupStage.WorkerStart => 55,
                VoiceStartupStage.WorkerConfigure => 60, VoiceStartupStage.TtsWarmup => 68,
                VoiceStartupStage.SttWarmup => 78, VoiceStartupStage.SemanticWarmup => 92, _ => 5
            }, VoiceStartupStageLabel(next));
        }
        SendTextButton.IsEnabled = PttButton.IsEnabled = ReportButton.IsEnabled = false;
        UpdateVoiceProgress(5, Stage("加载本机语音模型", "Loading local voice models"));
        RadioStatus.Text = _strings.Processing;
        try
        {
            await PackagedVoiceAssets.VerifyAsync(AppContext.BaseDirectory,
                percent => UpdateVoiceProgress(Math.Max(5, percent / 2), Stage("检查离线模型文件", "Verifying offline voice assets")));
            SetStage(VoiceStartupStage.RuntimeStart);
            await _localVoice.StartAsync(_settings, startupProgress: SetStage);
            if (!_localVoice.IsReady) throw new IOException("Speech worker not ready.");
            _speechPlayback.WarmAcknowledgements(_settings);
            _voiceStartupFailure = null;
            RenderVoiceStartupFailure();
            RadioStatus.Text = $"{_strings.LocalVoiceReady} · {_localVoice.SchedulingStatus}";
            UpdateVoiceProgress(0, Stage("准备就绪", "Ready"));
        }
        catch (Exception ex)
        {
            _voiceStartupFailure = VoiceStartupDiagnostic.Capture(stage, ex, stageTime.Elapsed, total.Elapsed);
            RenderVoiceStartupFailure();
            UpdateVoiceProgress(100, Stage("加载失败", "Startup failed"), total.Elapsed.TotalMilliseconds);
            await _voiceStartupFailure.TrySaveAsync(_dataDirectory);
        }
        finally
        {
            _voiceStarting = false;
            SendTextButton.IsEnabled = PttButton.IsEnabled = ReportButton.IsEnabled = true;
        }
    }

    private string VoiceStartupStageLabel(VoiceStartupStage stage) => stage switch
    {
        VoiceStartupStage.AssetVerification => Stage("检查离线模型文件", "Verify offline voice assets"),
        VoiceStartupStage.RuntimeStart => Stage("启动本地语音", "Start local speech runtime"),
        VoiceStartupStage.WorkerStart => Stage("启动语音进程", "Start speech workers"),
        VoiceStartupStage.WorkerConfigure => Stage("配置语音进程", "Configure speech worker"),
        VoiceStartupStage.TtsWarmup => Stage("预热语音合成", "Warm up speech synthesis"),
        VoiceStartupStage.SttWarmup => Stage("加载 faster-whisper", "Load faster-whisper"),
        VoiceStartupStage.SemanticWarmup => Stage("预热 E5", "Warm up E5"),
        _ => Stage("加载本地语音", "Load local voice")
    };

    private void RenderVoiceStartupFailure()
    {
        VoiceStartupError.Visibility = _voiceStartupFailure is null ? Visibility.Collapsed : Visibility.Visible;
        if (_voiceStartupFailure is not { } failure) { VoiceStartupError.Text = ""; return; }
        var reason = failure.Reason switch
        {
            "timeout" => Stage("等待超时", "timed out"),
            "file_missing" => Stage("文件缺失", "file missing"),
            "access_denied" => Stage("无法访问文件", "access denied"),
            "invalid_data" => Stage("文件或响应无效", "invalid file or response"),
            "process_error" => Stage("进程启动错误", "process error"),
            "io_or_worker_error" => Stage("文件或语音进程错误", "file or worker error"),
            _ => Stage("未知错误", "unexpected error")
        };
        VoiceStartupError.Text = Stage(
            $"本机语音启动失败：{VoiceStartupStageLabel(failure.Stage)} · {reason}（{failure.StageMilliseconds / 1000.0:0.0} 秒）",
            $"Local voice startup failed: {VoiceStartupStageLabel(failure.Stage)} · {reason} ({failure.StageMilliseconds / 1000.0:0.0}s)");
    }

    private RaceSnapshot? GetLatestSnapshot()
    {
        var snapshot = _telemetryCapture?.Latest ?? _latest;
        if (snapshot is null) return null;
        if (snapshot.IsSimulated && (!_telemetry.SimulationEnabled || !_telemetry.CanUseSimulation ||
            ReferenceEquals(snapshot, _demoSnapshotBeforeEnable))) return null;
        var age = DateTimeOffset.UtcNow - snapshot.Timestamp;
        return snapshot with { DataAge = age > snapshot.DataAge ? age : snapshot.DataAge };
    }

    private async void TelemetryRecordingClick(object sender, RoutedEventArgs e)
    {
        TelemetryRecordingButton.IsEnabled = false;
        try
        {
            if (_telemetryRecorder.IsArmed)
                await _telemetryRecorder.StopAsync();
            else
                _telemetryRecorder.Start();
            UpdateTelemetryRecordingUi();
        }
        finally
        {
            TelemetryRecordingButton.IsEnabled = true;
        }
    }

    private void UpdateTelemetryRecordingUi()
    {
        var armed = _telemetryRecorder.IsArmed;
        RecordingDot.Visibility = armed ? Visibility.Visible : Visibility.Collapsed;
        RecordingText.Visibility = armed ? Visibility.Visible : Visibility.Collapsed;
        RecordingText.Text = _telemetryRecorder.HasStartedWriting
            ? Stage("正在录制真实遥测", "Recording real telemetry")
            : Stage("录制已准备，等待 iRacing", "Recorder armed, waiting for iRacing");
        TelemetryRecordingButton.Content = armed
            ? Stage("停止并保存遥测", "STOP & SAVE TELEMETRY")
            : Stage("开始录制真实遥测", "RECORD REAL TELEMETRY");
        TelemetryRecordingStatusText.Text = _telemetryRecorder.LastError is string error
            ? Stage($"录制器写入失败：{error}。遥测读取仍继续，请停止录制并检查磁碟。",
                $"Recorder write failed: {error}. Telemetry capture is still running; stop recording and check the disk.")
            : armed
            ? Stage($"已写入 {_telemetryRecorder.PositionFrames:N0} 个 60 Hz 位置影格、{_telemetryRecorder.StrategyFrames:N0} 个 4 Hz 完整快照；丢弃 {_telemetryRecorder.DroppedFrames:N0}。",
                $"Written {_telemetryRecorder.PositionFrames:N0} 60 Hz position frames and {_telemetryRecorder.StrategyFrames:N0} 4 Hz strategy snapshots; dropped {_telemetryRecorder.DroppedFrames:N0}.")
            : _telemetryRecorder.SessionDirectory is string directory
                ? Stage($"已保存至：{directory}", $"Saved to: {directory}")
                : Stage("只会记录真实 iRacing；demo 数据、语音、API Key 与车手身分数据不会写入。",
                    "Only real iRacing is recorded; demo data, audio, API keys and driver identity data are excluded.");
    }

    private bool _closing;
    private bool _drained;
    private async void DrainBeforeClose(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_drained) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        IsEnabled = false;
        _timer.Stop();
        await Dispatcher.Yield();
        _pttHook?.Dispose();
        _reportHook?.Dispose();
        _driverInteractions.Dispose();
        _requestLogWindow?.Close();
        SaveSubtitleOverlayLayout();
        _subtitleOverlay.Shutdown();
        _speechPlayback.ResetAcknowledgements();
        _localVoice.Dispose();
        _voiceServer.Dispose();
        _externalProviders.Dispose();
        await _telemetryCapture.DisposeAsync();
        await _interactions.DisposeAsync();
        await _telemetryRecorder.DisposeAsync();
        _drained = true;
        Close();
    }
}
