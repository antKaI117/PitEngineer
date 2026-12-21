using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RaceEngineer.Core;

namespace RaceEngineer.App;

/// <summary>Maps settings to WPF controls; persistence and defaults live in EngineerSettingsStore.</summary>
public partial class MainWindow
{
    private bool EnglishOnlyPackage => PackagedVoiceAssets.IsEnglishOnly(AppContext.BaseDirectory);

    private void BrowseChinesePiperClick(object sender, RoutedEventArgs e)
    {
        if (EnglishOnlyPackage) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Piper ONNX model (*.onnx)|*.onnx",
            CheckFileExists = true,
            Title = Stage("选择中文 Piper 模型", "Choose a Chinese Piper model")
        };
        if (File.Exists(LocalPiperChineseBox.Text.Trim()))
            dialog.FileName = LocalPiperChineseBox.Text.Trim();
        if (dialog.ShowDialog(this) != true) return;
        LocalPiperChineseBox.Text = dialog.FileName;
        SelectChinesePiperClick(sender, e);
    }

    private void SelectChinesePiperClick(object sender, RoutedEventArgs e)
    {
        if (EnglishOnlyPackage) return;
        var path = LocalPiperChineseBox.Text.Trim();
        if (!PiperVoiceModel.IsAvailable(path))
        {
            ChinesePiperHelpText.Text = Stage(
                "无法选择：需要有效的 .onnx 文件和同目录下的 .onnx.json 配置文件。",
                "Cannot select: both the .onnx model and its adjacent .onnx.json configuration are required.");
            return;
        }
        SelectByTag(ChineseTtsEngineBox, "piper");
        ChinesePiperHelpText.Text = Stage(
            "已选择 Piper。请点击“应用语音设置”，等待预热后再试听；英文语音不变。",
            "Piper selected. Apply voice settings, wait for warmup, then test the voices. English voice is unchanged.");
    }

    private async void TestVoicesClick(object sender, RoutedEventArgs e)
    {
        if (!_localVoice.IsReady)
        {
            RadioStatus.Text = Stage("请先应用语音设置并等待预热完成。", "Apply voice settings and wait for warmup first.");
            return;
        }
        if (!_interactionGate.TryEnter()) return;
        TestVoicesButton.IsEnabled = false;
        var path = Path.Combine(Path.GetTempPath(), "race-voice-test-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var englishOnly = EnglishOnlyPackage;
            foreach (var language in englishOnly ? new[] { "en" } : new[] { "zh-CN", "en" })
            {
                RadioStatus.Text = Stage("正在试听语音；不使用遥测或 AI。", "Testing voices; no telemetry or AI.");
                var text = language == "en" ? "English voice test. Radio ready." : "中文与 English 语音测试，无线电准备就绪。";
                var audio = await _localVoice.SynthesizeAsync(text, language);
                await File.WriteAllBytesAsync(path, audio);
                await _speech.PlayWavAsync(path);
            }
            RadioStatus.Text = englishOnly
                ? Stage("英文语音试听完成。", "English voice test completed.")
                : Stage("中英文语音试听完成。", "Both voice tests completed.");
        }
        catch (Exception ex) { RadioStatus.Text = Stage("语音试听失败：", "Voice test failed: ") + ex.Message; }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            TestVoicesButton.IsEnabled = true;
            _interactionGate.Exit();
        }
    }

    private void ApplySettingsToUi()
    {
        _settingsStore.ApplyDefaults(_settings);
        PopulateRadioHotkeys();
        SelectByTag(LanguageBox, _settings.Language);
        SelectByTag(CornerReferenceBox, _settings.UseCornerTurnNumbers ? "turn_number" : "name");
        SelectByTag(SttLanguageBox, _settings.SttLanguage);
        SelectByTag(TtsLanguageBox, _settings.VoiceLanguage);
        SelectByTag(ChineseTtsEngineBox, _settings.LocalChineseTtsEngine);
        TtsLanguageBox.IsEnabled = ChineseTtsEngineBox.IsEnabled = LocalPiperChineseBox.IsEnabled = !EnglishOnlyPackage;
        SelectByContent(ProviderBox, _settings.Provider);
        BaseUrlBox.Text = _settings.BaseUrl; ModelBox.Text = _settings.Model; ApiKeyBox.Password = _settings.ApiKey; AiWordingCheck.IsChecked = _settings.UseModelForWording;
        SttUrlBox.Text = _settings.TranscriptionBaseUrl; SttModelBox.Text = _settings.TranscriptionModel;
        UseLocalVoiceCheck.IsChecked = _settings.UseLocalVoiceRuntime; LocalRuntimePathBox.Text = _settings.LocalVoiceRuntimePath;
        SelectByTag(LocalSttEngineBox, _settings.LocalSttEngine);
        SelectWhisperModel(_settings.LocalWhisperModel); LocalPiperExeBox.Text = _settings.LocalPiperExecutable;
        SelectByTag(LocalWhisperBeamSizeBox, Math.Clamp(_settings.LocalWhisperBeamSize, 1, 5).ToString(CultureInfo.InvariantCulture));
        LocalPiperChineseBox.Text = _settings.LocalPiperChineseModel; LocalPiperEnglishBox.Text = _settings.LocalPiperEnglishModel;
        LocalKokoroModelBox.Text = _settings.LocalKokoroModel; LocalKokoroVoiceBox.Text = _settings.LocalKokoroVoice;
        LocalKokoroTokenizerBox.Text = _settings.LocalKokoroTokenizer; LocalFfmpegBox.Text = _settings.LocalFfmpegExecutable;
        PreferEcoresCheck.IsChecked = _settings.PreferIntelEfficiencyCores; PreAudioCheck.IsChecked = _settings.EnablePreAudio;
        PreAudioDelayBox.Text = _settings.PreAudioDelayMilliseconds.ToString(CultureInfo.InvariantCulture);
        PreAudioOkBox.Text = _settings.PreAudioOkPath; PreAudioCheckingBox.Text = _settings.PreAudioCheckingPath; PreAudioCopyBox.Text = _settings.PreAudioCopyPath;
        AutoReportCheck.IsChecked = _settings.EnableAutomaticReports; SubtitleOverlayCheck.IsChecked = _settings.EnableSubtitleOverlay;
        EnablePitCommandsCheck.IsChecked = _settings.EnablePitCommands;
        UseVoiceServerCheck.IsChecked = _settings.UseVoiceServer; VoiceServerUrlBox.Text = _settings.VoiceServerBaseUrl;
        AllowInsecureVoiceServerCheck.IsChecked = _settings.AllowInsecureRemoteVoiceServer;
        ApplyLanguage();
        UpdateLocalSttControls();
        ApplyProvider();
    }

    private void ApplyProvider()
    {
        _settings.Provider = (ProviderBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Local";
        _settings.BaseUrl = BaseUrlBox.Text.Trim(); _settings.Model = ModelBox.Text.Trim(); _settings.ApiKey = ApiKeyBox.Password;
        _settings.UseModelForWording = AiWordingCheck.IsChecked == true;
        _settings.TranscriptionBaseUrl = SttUrlBox.Text.Trim(); _settings.TranscriptionModel = SttModelBox.Text.Trim();
        _settings.TranscriptionApiKey = SttKeyBox.Password; _settings.UseLocalVoiceRuntime = UseLocalVoiceCheck.IsChecked == true;
        if (SttLanguageBox.SelectedItem is ComboBoxItem sttLanguage)
            _settings.SttLanguage = sttLanguage.Tag?.ToString() ?? "auto";
        _settings.LocalVoiceRuntimePath = LocalRuntimePathBox.Text.Trim();
        _settings.LocalChineseTtsEngine = (ChineseTtsEngineBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "piper";
        _settings.LocalSttEngine = (LocalSttEngineBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "faster-whisper";
        _settings.LocalWhisperModel = ResolveWhisperModelSelection();
        if (LocalWhisperBeamSizeBox.SelectedItem is ComboBoxItem beam && int.TryParse(beam.Tag?.ToString(), out var size))
            _settings.LocalWhisperBeamSize = Math.Clamp(size, 1, 5);
        _settings.LocalPiperExecutable = LocalPiperExeBox.Text.Trim(); _settings.LocalPiperChineseModel = LocalPiperChineseBox.Text.Trim();
        _settings.LocalPiperEnglishModel = LocalPiperEnglishBox.Text.Trim(); _settings.LocalKokoroModel = LocalKokoroModelBox.Text.Trim();
        _settings.LocalKokoroVoice = LocalKokoroVoiceBox.Text.Trim(); _settings.LocalKokoroTokenizer = LocalKokoroTokenizerBox.Text.Trim();
        _settings.LocalFfmpegExecutable = LocalFfmpegBox.Text.Trim(); _settings.EnablePreAudio = PreAudioCheck.IsChecked == true;
        _settings.EnableAutomaticReports = AutoReportCheck.IsChecked == true;
        _settings.EnableSubtitleOverlay = SubtitleOverlayCheck.IsChecked == true;
        _settings.EnablePitCommands = EnablePitCommandsCheck.IsChecked == true;
        if (int.TryParse(PreAudioDelayBox.Text.Trim(), out var delay)) _settings.PreAudioDelayMilliseconds = Math.Clamp(delay, 250, 5000);
        _settings.PreAudioOkPath = PreAudioOkBox.Text.Trim(); _settings.PreAudioCheckingPath = PreAudioCheckingBox.Text.Trim();
        _settings.PreAudioCopyPath = PreAudioCopyBox.Text.Trim(); _settings.PreferIntelEfficiencyCores = PreferEcoresCheck.IsChecked == true;
        _settings.UseVoiceServer = UseVoiceServerCheck.IsChecked == true && !_settings.UseLocalVoiceRuntime;
        _settings.AllowInsecureRemoteVoiceServer = AllowInsecureVoiceServerCheck.IsChecked == true;
        if (_settings.UseLocalVoiceRuntime) UseVoiceServerCheck.IsChecked = false;
        _settings.VoiceServerBaseUrl = VoiceServerUrlBox.Text.Trim(); _settings.VoiceServerToken = VoiceServerTokenBox.Password;
        // Normalize after copying all UI values: the installed manifest owns the STT path.
        _settingsStore.ApplyDefaults(_settings);
        var poeKeyRequired = string.Equals(_settings.Provider, "Poe", StringComparison.OrdinalIgnoreCase) &&
                             string.IsNullOrWhiteSpace(_settings.ApiKey);
        var provider = poeKeyRequired
            ? _interactions.CreateLocalProvider()
            : _externalProviders.CreateModelProvider(_settings, _interactions.CreateLocalProvider);
        _interactions.SetProvider(provider);
        FooterStatus.Text = poeKeyRequired
            ? Stage($"Poe {_settings.Model} 已配置 · 请输入本次运行 API Key 后应用设置",
                $"Poe {_settings.Model} configured · enter the session API key and apply settings")
            : string.Format(_strings.ModelStatus, provider.Name) +
              (_settings.EnablePitCommands ? Stage(" · 已启用需确认的轮胎指令", " · confirmed tyre commands enabled") : Stage(" · 维修站指令已停用", " · pit commands disabled"));
        _settingsStore.Save(_settings);
    }

    internal EngineerSettings ApplySettingsForPackageDiagnostics()
    {
        ApplySettingsToUi();
        return _settings;
    }

    private void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        var name = (ProviderBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        ApiKeyBox.Clear();
        if (AiProviderPresets.Find(name) is { } preset)
        {
            BaseUrlBox.Text = preset.BaseUrl;
            ModelBox.Text = preset.Model;
        }
        else
        {
            BaseUrlBox.Clear();
            ModelBox.Clear();
        }
        UpdateProviderHelp();
    }

    private void UpdateProviderHelp()
    {
        var provider = (ProviderBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        ProviderHelpText.Text = provider switch
        {
            "Qwen" => Stage(
                "千问使用百炼 OpenAI 兼容接口，默认北京地域。Key 必须与地域匹配；新加坡或业务空间专属地址请修改基础 URL。模型名称可编辑。默认模型关闭思考。",
                "Qwen uses Model Studio's OpenAI-compatible API (Beijing default). Match the key region; edit the URL for Singapore or workspace endpoints. Model is editable; default model disables thinking."),
            "Gemini" => Stage(
                "使用 Google AI Studio 的 Gemini API Key 和 OpenAI 兼容地址，不是 Vertex AI 接口。默认 Flash-Lite 使用最低思考档；模型可编辑。",
                "Use a Google AI Studio Gemini API key and the OpenAI-compatible URL, not Vertex AI. Default Flash-Lite uses minimal reasoning; model is editable."),
            "DeepSeek" => Stage(
                "使用 DeepSeek 官方 API Key，默认 Flash 关闭思考以降低延迟。基础 URL 和模型名称均可编辑。",
                "Use a DeepSeek API key. Default Flash disables thinking for latency; URL and model are editable."),
            _ => Stage(
                "切换供应商会清空 Key；请重新填写并应用模型。Key 仅用于本次运行。使用 OpenAI 兼容 Chat Completions；高级参数并非全部通用。",
                "Switching providers clears the session key. Enter the matching key and apply. Uses OpenAI-compatible Chat Completions; advanced parameters vary.")
        };
    }

    private async void ApplyModelClick(object sender, RoutedEventArgs e) { ApplyProvider(); await RestartLocalVoiceRuntimeAsync(); }
    private async void ApplyVoiceSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_voiceStarting) return;
        ApplyVoiceSettingsButton.IsEnabled = false;
        try
        {
            ApplyVoiceSettingsFromUi();
            _settingsStore.Save(_settings);
            await RestartLocalVoiceRuntimeAsync();
        }
        finally
        {
            ApplyVoiceSettingsButton.IsEnabled = true;
        }
    }

    private void ApplyVoiceSettingsFromUi()
    {
        _settings.UseLocalVoiceRuntime = UseLocalVoiceCheck.IsChecked == true;
        _settings.LocalSttEngine = (LocalSttEngineBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "faster-whisper";
        _settings.SttLanguage = (SttLanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        _settings.VoiceLanguage = (TtsLanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true
            ? UiLocalization.English
            : UiLocalization.Chinese;
        _settings.LocalVoiceRuntimePath = LocalRuntimePathBox.Text.Trim();
        _settings.LocalChineseTtsEngine = (ChineseTtsEngineBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "piper";
        _settings.LocalWhisperModel = ResolveWhisperModelSelection();
        if (LocalWhisperBeamSizeBox.SelectedItem is ComboBoxItem beam && int.TryParse(beam.Tag?.ToString(), out var size))
            _settings.LocalWhisperBeamSize = Math.Clamp(size, 1, 5);
        _settings.LocalPiperExecutable = LocalPiperExeBox.Text.Trim();
        _settings.LocalPiperChineseModel = LocalPiperChineseBox.Text.Trim();
        _settings.LocalPiperEnglishModel = LocalPiperEnglishBox.Text.Trim();
        _settings.LocalKokoroModel = LocalKokoroModelBox.Text.Trim();
        _settings.LocalKokoroVoice = LocalKokoroVoiceBox.Text.Trim();
        _settings.LocalKokoroTokenizer = LocalKokoroTokenizerBox.Text.Trim();
        _settings.LocalFfmpegExecutable = LocalFfmpegBox.Text.Trim();
        _settings.EnablePreAudio = PreAudioCheck.IsChecked == true;
        if (int.TryParse(PreAudioDelayBox.Text.Trim(), out var delay))
            _settings.PreAudioDelayMilliseconds = Math.Clamp(delay, 250, 5000);
        _settings.PreAudioOkPath = PreAudioOkBox.Text.Trim();
        _settings.PreAudioCheckingPath = PreAudioCheckingBox.Text.Trim();
        _settings.PreAudioCopyPath = PreAudioCopyBox.Text.Trim();
        _settings.PreferIntelEfficiencyCores = PreferEcoresCheck.IsChecked == true;
        _settings.UseVoiceServer = UseVoiceServerCheck.IsChecked == true && !_settings.UseLocalVoiceRuntime;
        _settings.AllowInsecureRemoteVoiceServer = AllowInsecureVoiceServerCheck.IsChecked == true;
        if (_settings.UseLocalVoiceRuntime) UseVoiceServerCheck.IsChecked = false;
        _settings.VoiceServerBaseUrl = VoiceServerUrlBox.Text.Trim();
        _settings.VoiceServerToken = VoiceServerTokenBox.Password;
        _settingsStore.ApplyDefaults(_settings);
    }
    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || LanguageBox.SelectedItem is not ComboBoxItem item) return;
        _settings.Language = item.Tag?.ToString() ?? UiLocalization.Chinese; ApplyLanguage(); _settingsStore.Save(_settings);
    }
    private void CornerReferenceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || CornerReferenceBox.SelectedItem is not ComboBoxItem item) return;
        _settings.UseCornerTurnNumbers = string.Equals(
            item.Tag?.ToString(), "turn_number", StringComparison.OrdinalIgnoreCase);
        _interactions.SetCornerReferencePreference(_settings.UseCornerTurnNumbers);
        _settingsStore.Save(_settings);
    }
    private void TtsLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || TtsLanguageBox.SelectedItem is not ComboBoxItem item) return;
        _settings.VoiceLanguage = item.Tag?.ToString()?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ? UiLocalization.English : UiLocalization.Chinese;
        _speechPlayback.WarmAcknowledgements(_settings);
        _settingsStore.Save(_settings);
    }
    private void SttLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || SttLanguageBox.SelectedItem is not ComboBoxItem item) return;
        _settings.SttLanguage = item.Tag?.ToString() ?? "auto";
        _settingsStore.Save(_settings);
    }
    private void LocalSttEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LocalWhisperModelBox is null || LocalWhisperBeamSizeBox is null) return;
        UpdateLocalSttControls();
        if (!IsLoaded || LocalSttEngineBox.SelectedItem is not ComboBoxItem item) return;
        _settings.LocalSttEngine = item.Tag?.ToString() ?? "faster-whisper";
        _settingsStore.Save(_settings);
    }
    private void AutoReportChanged(object sender, RoutedEventArgs e) { if (IsLoaded) { _settings.EnableAutomaticReports = AutoReportCheck.IsChecked == true; _settingsStore.Save(_settings); } }
    private void SubtitleOverlayChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _settings.EnableSubtitleOverlay = SubtitleOverlayCheck.IsChecked == true;
        if (!_settings.EnableSubtitleOverlay)
        {
            SaveSubtitleOverlayLayout();
            _subtitleOverlay.HideSubtitle();
            ApplySubtitleLayoutLanguage();
        }
        _settingsStore.Save(_settings);
    }
    private void PitCommandsChanged(object sender, RoutedEventArgs e) { if (IsLoaded) { _settings.EnablePitCommands = EnablePitCommandsCheck.IsChecked == true; ApplyPitCommandLanguage(); _settingsStore.Save(_settings); } }
    private void PreAudioChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _settings.EnablePreAudio = PreAudioCheck.IsChecked == true;
        _speechPlayback.WarmAcknowledgements(_settings);
        _settingsStore.Save(_settings);
    }

    private void ApplyLanguage()
    {
        var previous = _strings;
        _strings = UiLocalization.Get(_settings.Language);
        _strings = _strings with
        {
            HoldToAsk = ReplaceRadioKeyHints(_strings.HoldToAsk),
            PttReady = ReplaceRadioKeyHints(_strings.PttReady),
            HoldToTalk = ReplaceRadioKeyHints(_strings.HoldToTalk),
            SituationReport = ReplaceRadioKeyHints(_strings.SituationReport),
            ReportRequested = ReplaceRadioKeyHints(_strings.ReportRequested),
            QuestionToolTip = ReplaceRadioKeyHints(_strings.QuestionToolTip)
        };
        RadioHotkeysTitle.Text = IsEnglishUi ? "RADIO SHORTCUTS" : "无线电快捷键";
        PttHotkeyLabel.Text = IsEnglishUi ? "Push-to-talk (hold)" : "按住说话（PTT）";
        ReportHotkeyLabel.Text = IsEnglishUi ? "Situation report (press)" : "赛况报告（按一次）";
        RadioHotkeysHelp.Text = IsEnglishUi
            ? "Single keyboard keys. Changes save immediately. Choose keys that do not conflict with iRacing; bound keys are captured globally. Steering-wheel buttons are not configured here."
            : "支持键盘单键，选择后自动保存并立即生效。请避开 iRacing 常用按键；绑定键会被全局捕获。此处暂不设置方向盘按钮。";
        ResetRadioHotkeysButton.Content = IsEnglishUi ? "RESET TO F9 / F10" : "恢复默认 F9 / F10";
        Title = IsEnglishUi ? "Race Engineer — iRacing" : "AI 赛道工程师 — iRacing";
        SubtitleText.Text = _strings.Subtitle; UpdateDemoToggle();
        DemoSourceLabel.Text = IsEnglishUi ? "Test data source" : "测试数据来源";
        GeneratedDemoOption.Content = IsEnglishUi ? "Generated demo" : "生成 Demo（原有数据）";
        RecordedDemoOption.Content = IsEnglishUi ? "Real recording — Nurburgring VLN (1x)" : "真实录制 — 纽北 VLN（1x）";
        DemoSourceHelpText.Text = IsEnglishUi
            ? "Used with simulation fallback, before live iRacing connects. The final recording (23:14–00:42) plays about 87 minutes at 1x using 4 Hz strategy snapshots. Switching rebuilds history; switch away and back to restart. Live telemetry takes priority."
            : "启用模拟备援且未连接 iRacing 时使用。最后一份录制（23:14–00:42）约 87 分钟，以原速播放 4 Hz 策略快照。切换后重新累积分析历史；切走再切回可重新播放。实时遥测优先。";
        LapLabel.Text = _strings.Lap; FuelLabel.Text = _strings.Fuel; LastLapLabel.Text = _strings.LastLap;
        PositionLabel.Text = _strings.ClassPosition; TrackLabel.Text = _strings.Track; AgeLabel.Text = _strings.DataAge;
        DriverRadioLabel.Text = IsEnglishUi ? "RADIO HISTORY" : "无线电纪录"; QuestionBox.ToolTip = _strings.QuestionToolTip;
        RadioHistoryCaption.Text = IsEnglishUi ? "Your conversation with the pit wall." : "与工程师的每一次通话。";
        RadioControlTitle.Text = IsEnglishUi ? "Team radio" : "车队无线电";
        RadioControlHint.Text = IsEnglishUi ? "Hold. Speak. Release." : "按住、说话、放开。";
        RadioEmptyTitle.Text = IsEnglishUi ? "A clear channel." : "频道已清空";
        RadioEmptyHint.Text = ReplaceRadioKeyHints(IsEnglishUi ? "Hold F9 to speak to your engineer." : "按住 F9，与你的工程师通话。");
        ClearConversationButton.Content = IsEnglishUi ? "CLEAR" : "清除";
        ClearConversationButton.ToolTip = IsEnglishUi ? "Clear this session's radio conversation" : "清除此执行阶段的无线电对话";
        HistoryCountSuffixText.Text = IsEnglishUi ? " messages" : " 则消息";
        LatestDetailsExpander.Header = IsEnglishUi ? "Latest technical details" : "最新技术详情";
        if (QuestionBox.Text == previous.SampleQuestion || IsKnownSample(QuestionBox.Text)) QuestionBox.Text = _strings.SampleQuestion;
        YouLabel.Text = _strings.You; EngineerLabel.Text = _strings.Engineer;
        if (TranscriptText.Text == previous.HoldToAsk || IsKnownHoldText(TranscriptText.Text)) TranscriptText.Text = _strings.HoldToAsk;
        if (AnswerText.Text == previous.Ready || IsKnownReadyText(AnswerText.Text)) AnswerText.Text = _strings.Ready;
        RadioStatus.Text = _strings.PttReady; SendTextButton.Content = _strings.SendText; PttButton.Content = _strings.HoldToTalk;
        RenderVoiceStartupFailure();
        SettingsButton.Content = IsEnglishUi ? "⚙  SETTINGS" : "⚙  设置";
        SettingsButton.ToolTip = IsEnglishUi ? "Open settings" : "开启设置";
        SettingsTitleText.Text = IsEnglishUi ? "SETTINGS" : "设置";
        SettingsSubtitleText.Text = IsEnglishUi ? "Configure the app outside the driving view" : "在驾驶画面之外调整程式设置";
        CloseSettingsButton.Content = IsEnglishUi ? "←  BACK TO RADIO" : "←  返回无线电";
        GeneralTab.Header = IsEnglishUi ? "General" : "一般";
        VoiceTab.Header = IsEnglishUi ? "Voice" : "语音";
        AiProviderTab.Header = IsEnglishUi ? "AI Provider" : "AI 供应商";
        OverlayTab.Header = IsEnglishUi ? "Overlay" : "Overlay";
        DiagnosticsTab.Header = IsEnglishUi ? "Advanced / Diagnostics" : "高级／诊断";
        HistoryButton.Content = IsEnglishUi ? "History" : "赛事历史";
        UiLanguageLabel.Text = IsEnglishUi ? "Interface language" : "界面语言";
        PersonalPreferencesLabel.Text = IsEnglishUi ? "PERSONAL PREFERENCES" : "个人偏好";
        CornerReferenceLabel.Text = IsEnglishUi ? "Corner reference in reports" : "播报中的弯道称呼";
        CornerNameOption.Content = IsEnglishUi ? "Corner name — Niki Lauda" : "使用弯名 — Niki Lauda";
        CornerTurnOption.Content = IsEnglishUi ? "Turn number — Turn 1" : "使用 Turn 编号 — Turn 1";
        CornerReferenceHelpText.Text = IsEnglishUi
            ? "Applies to session corner comparisons. If a Turn number is unavailable, the corner name is used."
            : "应用于 session 弯道比较；没有可靠 Turn 编号时会自动使用弯名。";
        DiagnosticsTitleText.Text = IsEnglishUi ? "DIAGNOSTICS" : "诊断工具";
        DiagnosticsHelpText.Text = IsEnglishUi
            ? "Logs and test tools are kept out of the driving view."
            : "Log 与测试工具集中在此，不占用驾驶画面。";
        SendTextButton.ToolTip = IsEnglishUi ? "Send message (Enter)" : "传送消息（Enter）";
        ReportButton.Content = _strings.SituationReport; AutoReportTestButton.Content = IsEnglishUi ? "CHECK LIVE AUTO" : "检查即时自动播报";
        PitBenchmarkButton.Content = Stage("记录进站损失", "Record Pit Loss");
        PitBenchmarkButton.ToolTip = Stage("在真实 iRacing 练习中，完成有效干净圈后、进站前点击。", "In live iRacing practice, click after a valid clean lap and before entering the pits.");
        RequestLogButton.Content = _strings.RequestLog;
        SttTestModeButton.Content = _driverInteractions.IsSttTestMode
            ? (IsEnglishUi ? "STT TEST: ON" : "STT 测试：已开启")
            : (IsEnglishUi ? "TEST STT ONLY" : "专用 STT 测试");
        SttTestHelpText.Text = ReplaceRadioKeyHints(IsEnglishUi
            ? "Use the radio page text box as the expected phrase. F9 runs STT and semantic Top-3 only; telemetry, Poe and TTS are skipped."
            : "无线电主页的输入框作为预期文字。F9 只执行 STT 和语义 Top-3，不会使用遥测、Poe 或 TTS。");
        LocalVoiceLabel.Text = _strings.LocalVoice; UseLocalVoiceCheck.Content = _strings.UseLocalVoice;
        LocalSttEngineLabel.Text = IsEnglishUi ? "STT engine" : "STT 引擎";
        UpdateProviderHelp();
        ApplyVoiceSettingsButton.Content = IsEnglishUi ? "APPLY VOICE SETTINGS" : "应用语音设置";
        SttLanguageLabel.Text = _strings.SttLanguage;
        TtsLanguageLabel.Text = EnglishOnlyPackage
            ? Stage("语音回答（仅英文版）", "Spoken replies (English-only edition)") : _strings.TtsLanguage;
        if (EnglishOnlyPackage) TestVoicesButton.Content = Stage("试听英文语音", "Test English voice");
        LocalRuntimePathLabel.Text = _strings.LocalRuntimePath;
        LocalWhisperModelLabel.Text = IsEnglishUi ? "Faster Whisper model (fallback)" : "Faster Whisper 模型（备用）";
        LocalPiperExeLabel.Text = _strings.LocalPiperExecutable; LocalPiperChineseLabel.Text = _strings.LocalPiperChinese;
        BrowseChinesePiperButton.Content = IsEnglishUi ? "BROWSE…" : "浏览…";
        SelectChinesePiperButton.Content = IsEnglishUi ? "USE THIS MODEL" : "使用此模型";
        ChinesePiperHelpText.Text = IsEnglishUi
            ? "This path is used only when Chinese TTS is Piper. Select the model, apply voice settings, then test. Both .onnx and .onnx.json files are required."
            : "仅在中文 TTS 选择 Piper 时使用此路径。选择模型后请应用语音设置，再试听；需要 .onnx 和 .onnx.json 两个文件。";
        LocalKokoroModelLabel.Text = _strings.LocalKokoroModel; LocalKokoroVoiceLabel.Text = _strings.LocalKokoroVoice;
        LocalKokoroTokenizerLabel.Text = _strings.LocalKokoroTokenizer; LocalFfmpegLabel.Text = _strings.LocalFfmpeg;
        PreferEcoresCheck.Content = _strings.PreferEcores; LocalVoiceHelpText.Text = _strings.LocalVoiceHelp;
        PreAudioLabel.Text = _strings.PreAudio; PreAudioCheck.Content = _strings.UsePreAudio; PreAudioDelayLabel.Text = _strings.PreAudioDelay;
        PreAudioOkLabel.Text = _strings.PreAudioOk; PreAudioCheckingLabel.Text = _strings.PreAudioChecking; PreAudioCopyLabel.Text = _strings.PreAudioCopy;
        PreAudioHelpText.Text = _strings.PreAudioHelp; AutoReportLabel.Text = _strings.AutomaticReports;
        AutoReportCheck.Content = _strings.UseAutomaticReports;
        AutoReportHelpText.Text = _strings.AutomaticReportsHelp + (IsEnglishUi
            ? " Repeated events update their existing Radio History item; a changed state creates a new item."
            : " 相同事件会更新 Radio History 原消息；状态等级改变时才新增。 ");
        SubtitleOverlayLabel.Text = IsEnglishUi ? "RADIO SUBTITLES" : "无线电字幕";
        SubtitleOverlayCheck.Content = IsEnglishUi ? "Show engineer replies over iRacing" : "在 iRacing 画面上显示工程师回复";
        SubtitleOverlayHelpText.Text = IsEnglishUi
            ? "Normally mouse-through. Enter layout mode to drag it or use the mouse wheel to scale it. Borderless or windowed iRacing is recommended."
            : "正常显示时鼠标可穿透；进入布局模式后可拖动，并用滚轮缩放。建议 iRacing 使用无边框或窗口模式。";
        SubtitleOverlayPreviewButton.Content = IsEnglishUi ? "PREVIEW SUBTITLE" : "预览字幕";
        ApplySubtitleLayoutLanguage();
        ApplyPitCommandLanguage();
        ModelProviderLabel.Text = _strings.ModelProvider; ProviderLabel.Text = _strings.Provider; BaseUrlLabel.Text = _strings.BaseUrl;
        ModelNameLabel.Text = _strings.ModelName; ApiKeyLabel.Text = _strings.ApiKey; AiWordingCheck.Content = _strings.UseModelWording;
        ApplyModelButton.Content = _strings.ApplyModel; SpeechToTextLabel.Text = _strings.SpeechToText; SttBaseUrlLabel.Text = _strings.SttBaseUrl;
        SttModelLabel.Text = _strings.TranscriptionModel; SttHelpText.Text = _strings.SttFallbackHelp;
        VoiceServerLabel.Text = _strings.VoiceServer; UseVoiceServerCheck.Content = _strings.UseVoiceServer;
        VoiceServerUrlLabel.Text = _strings.VoiceServerUrl; VoiceServerTokenLabel.Text = _strings.SharedToken; VoiceServerHelpText.Text = _strings.VoiceServerHelp;
        AllowInsecureVoiceServerCheck.Content = IsEnglishUi ? "Allow insecure remote HTTP (LAN development only)" : "允许不安全的远端 HTTP（仅限局域网开发测试）";
        ConnectionText.Text = _latest is null ? _strings.WaitingForTelemetry : (_latest.IsSimulated
            ? _demoTelemetry.ReplayEnabled ? Stage("真实录制回放 · 1x", "Recorded replay · 1x") : _strings.SimulationActive
            : _strings.IRacingConnected);
        if (_latest is not null) TrackValue.Text = WetnessDisplay(_latest.Weather.TrackWetness);
        UpdateTelemetryRecordingUi();
    }

    private void ApplySubtitleLayoutLanguage()
    {
        SubtitleOverlayLayoutButton.Content = _subtitleLayoutEditing
            ? (IsEnglishUi ? "SAVE SUBTITLE LAYOUT" : "保存字幕布局")
            : (IsEnglishUi ? "ADJUST POSITION / SIZE" : "调整位置／大小");
        SubtitleOverlayResetButton.Content = IsEnglishUi ? "RESET LAYOUT" : "重置布局";
    }

    private void ApplyPitCommandLanguage()
    {
        PitCommandsLabel.Text = IsEnglishUi ? "PIT COMMANDS" : "维修站指令";
        EnablePitCommandsCheck.Content = IsEnglishUi ? "Allow confirmed voice commands to prepare next-stop tyres" : "允许经二次确认的语音指令准备下次进站轮胎";
        PitCommandsHelpText.Text = IsEnglishUi
            ? "Off by default. Say prepare wet or dry tyres, then confirm. Live iRacing only; every attempt is written to the audit log."
            : "默认关闭。先说准备雨胎或干胎，再说确认。只限真实 iRacing session；每次操作都会写入稽核纪录。";
        FooterStatus.Text = _settings.EnablePitCommands
            ? Stage("本地计算已启用 · 已启用需确认的轮胎指令", "Local calculations active · confirmed tyre commands enabled")
            : Stage("本地计算已启用 · 维修站指令已停用", "Local calculations active · pit commands disabled");
    }

    private static void SelectByTag(ComboBox box, string value)
    {
        foreach (ComboBoxItem item in box.Items) if (item.Tag?.ToString() == value) { box.SelectedItem = item; return; }
    }

    private void UpdateLocalSttControls()
    {
        var whisper = (LocalSttEngineBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "faster-whisper";
        LocalWhisperModelBox.IsEnabled = whisper;
        LocalWhisperBeamSizeBox.IsEnabled = whisper;
    }

    private void SelectWhisperModel(string configured)
    {
        var name = Path.GetFileName(configured.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var known = name.StartsWith("faster-whisper-", StringComparison.OrdinalIgnoreCase)
            ? name["faster-whisper-".Length..]
            : configured;
        SelectByTag(LocalWhisperModelBox, known.ToLowerInvariant());
        if (LocalWhisperModelBox.SelectedItem is null) LocalWhisperModelBox.Text = configured;
    }

    private string ResolveWhisperModelSelection()
    {
        var selection = (LocalWhisperModelBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
            ?? LocalWhisperModelBox.Text.Trim();
        if (selection is not ("small" or "base")) return selection;
        try
        {
            var runtimeDirectory = Path.GetDirectoryName(Path.GetFullPath(LocalRuntimePathBox.Text.Trim()));
            if (runtimeDirectory is not null)
                return Path.Combine(runtimeDirectory, "models", $"faster-whisper-{selection}");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
        return selection;
    }
    private static void SelectByContent(ComboBox box, string value)
    {
        foreach (ComboBoxItem item in box.Items) if (item.Content?.ToString() == value) { box.SelectedItem = item; return; }
    }
    private static bool IsKnownSample(string value) => value == UiLocalization.Get(UiLocalization.Chinese).SampleQuestion || value == UiLocalization.Get(UiLocalization.English).SampleQuestion;
    private static bool IsKnownHoldText(string value) => value == UiLocalization.Get(UiLocalization.Chinese).HoldToAsk || value == UiLocalization.Get(UiLocalization.English).HoldToAsk;
    private static bool IsKnownReadyText(string value) => value == UiLocalization.Get(UiLocalization.Chinese).Ready || value == UiLocalization.Get(UiLocalization.English).Ready;
}
