using System.Diagnostics;
using System.IO;
using RaceEngineer.Application;
using RaceEngineer.Core;

namespace RaceEngineer.App;

/// <summary>
/// Coordinates local/Windows speech, pre-audio, segmented synthesis and streamed-prefix playback.
/// UI details are reported through callbacks so the window does not own the speech pipeline.
/// </summary>
internal sealed class SpeechPlaybackCoordinator
{
    internal sealed class StreamedSpeechState
    {
        public AiStreamSentence? Prefix { get; set; }
        public Task<bool>? Playback { get; set; }
        public bool OnlineQuestion { get; set; }
    }

    private readonly RadioSpeechService _speech;
    private readonly RadioAcknowledgements _acknowledgements = new();
    private readonly LocalVoiceRuntime _localVoice;
    private readonly Func<string, string, string> _stage;
    private readonly Func<string, string> _localizeVoiceStage;
    private readonly Action<int, string, double?> _progress;
    private readonly Action<string> _appendEvidence;
    private readonly Action<string> _setStatus;

    public SpeechPlaybackCoordinator(
        RadioSpeechService speech,
        LocalVoiceRuntime localVoice,
        Func<string, string, string> stage,
        Func<string, string> localizeVoiceStage,
        Action<int, string, double?> progress,
        Action<string> appendEvidence,
        Action<string> setStatus)
    {
        _speech = speech;
        _localVoice = localVoice;
        _stage = stage;
        _localizeVoiceStage = localizeVoiceStage;
        _progress = progress;
        _appendEvidence = appendEvidence;
        _setStatus = setStatus;
    }

    public void ResetAcknowledgements() => _acknowledgements.Reset();

    public void WarmAcknowledgements(EngineerSettings settings)
    {
        if (!settings.EnablePreAudio || !settings.UseLocalVoiceRuntime || !_localVoice.IsReady)
        {
            ResetAcknowledgements();
            return;
        }
        var language = settings.VoiceLanguage;
        _ = _acknowledgements.WarmAsync(language, text =>
            _localVoice.SynthesizeAsync(text, language, radioMode: "full"));
    }

    public void OnSecondTurn(Task response, EngineerSettings settings, bool speak)
    {
        var language = settings.VoiceLanguage;
        ReportProgress(23, "正在确认…", "Checking…");
        if (!speak) return;
        _ = _acknowledgements.PlayWhilePendingAsync(response, language, settings.PreAudioDelayMilliseconds,
            () => settings.EnablePreAudio && settings.VoiceLanguage == language &&
                settings.UseLocalVoiceRuntime && _localVoice.IsReady,
            (phrase, audio, pending) =>
            {
                ReportProgress(24, phrase, phrase);
                return _speech.TryPlayAcknowledgementAsync(audio, pending);
            });
    }

    public async Task SpeakAsync(
        string answer,
        EngineerSettings settings,
        string localVoiceUnavailable,
        string ttsFallback,
        string singleRadioMode = "full",
        bool allowPreAudio = true)
    {
        if (!settings.UseLocalVoiceRuntime)
        {
            var windowsTimer = Stopwatch.StartNew();
            ReportProgress(75, "Windows 语音合成", "Windows speech synthesis");
            await _speech.SpeakAsync(ChineseRadioText.Format(answer, settings.VoiceLanguage));
            ReportProgress(100, "完成", "Complete", windowsTimer.Elapsed.TotalMilliseconds);
            return;
        }
        if (!_localVoice.IsReady)
        {
            var message = localVoiceUnavailable + "English TTS is still starting or failed to start.";
            _appendEvidence($" · {message}");
            _setStatus(message);
            ReportProgress(100, "本机语音未就绪", "Local voice not ready");
            _speech.PlayCue(PttAudioCue.Error);
            return;
        }

        var localReplyPaths = new List<string>();
        var totalTimer = Stopwatch.StartNew();
        try
        {
            var segments = UsesMoss(settings) ? new[] { answer } : SpeechTextSegments.SplitForPlayback(answer);
            var firstMode = segments.Count == 1 ? singleRadioMode : singleRadioMode == "close" ? "middle" : "open";
            var firstAudioTask = SynthesizeSegmentAsync(segments[0], 0, segments.Count, firstMode, settings);
            var preAudioTask = allowPreAudio ? PlayPreAudioIfSlowAsync(firstAudioTask, settings, preferCopy: false) : Task.CompletedTask;
            var firstAudio = await firstAudioTask;
            await preAudioTask;
            var firstPath = await WriteReplySegmentAsync(firstAudio);
            localReplyPaths.Add(firstPath);
            _appendEvidence($" · {_localVoice.EnglishVoiceStatus} · Radio FX · {_localVoice.SchedulingStatus}");

            if (segments.Count == 1)
            {
                ReportProgress(96, "播放语音", "Playing audio");
                await _speech.PlayWavAsync(firstPath);
            }
            else
            {
                ReportProgress(56, "播放第一段并生成第二段", "Playing part 1 while generating part 2");
                var secondAudioTask = SynthesizeSegmentAsync(segments[1], 1, segments.Count, "close", settings);
                await _speech.PlayWavAsync(firstPath);
                var secondAudio = await secondAudioTask;
                var secondPath = await WriteReplySegmentAsync(secondAudio);
                localReplyPaths.Add(secondPath);
                ReportProgress(94, "播放第二段", "Playing part 2");
                await _speech.PlayWavAsync(secondPath);
            }
            ReportProgress(100, "完成", "Complete", totalTimer.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            var message = ttsFallback + ex.Message;
            _appendEvidence($" · {message}");
            _setStatus(message);
            ReportProgress(100, "失败", "Failed", totalTimer.Elapsed.TotalMilliseconds);
            _speech.PlayCue(PttAudioCue.Error);
        }
        finally
        {
            foreach (var path in localReplyPaths) DeleteTemporary(path);
        }
    }

    public async Task PlayPreAudioIfSlowAsync(Task pendingTask, EngineerSettings settings, bool preferCopy)
    {
        if (!settings.EnablePreAudio || pendingTask.IsCompleted) return;
        var delay = TimeSpan.FromMilliseconds(Math.Clamp(settings.PreAudioDelayMilliseconds, 250, 5000));
        var delayTask = Task.Delay(delay);
        if (await Task.WhenAny(pendingTask, delayTask) != delayTask || pendingTask.IsCompleted) return;

        var candidates = preferCopy
            ? new[] { settings.PreAudioCopyPath, settings.PreAudioCheckingPath, settings.PreAudioOkPath }
            : new[] { settings.PreAudioOkPath, settings.PreAudioCheckingPath, settings.PreAudioCopyPath }
                .OrderBy(_ => Random.Shared.Next())
                .ToArray();
        var path = candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
        if (path is null) return;

        ReportProgress(28, "播放预录提示音", "Playing pre-audio filler", delay.TotalMilliseconds);
        await _speech.TryPlayWavAsync(path);
    }

    public void BeginStreamedSpeech(
        StreamedSpeechState state,
        AiStreamSentence streamed,
        EngineerSettings settings,
        bool enabled = true)
    {
        if (!enabled || UsesMoss(settings) || !streamed.HasMore || state.Prefix is not null ||
            !settings.UseLocalVoiceRuntime || !_localVoice.IsReady)
            return;
        state.Prefix = streamed;
        state.Playback = PlayStreamedPrefixAsync(streamed, settings);
    }

    public async Task CompleteStreamedSpeechAsync(
        string answer,
        StreamedSpeechState state,
        EngineerSettings settings,
        string localVoiceUnavailable,
        string ttsFallback)
    {
        if (state.Prefix is null || state.Playback is null)
        {
            await SpeakAsync(answer, settings, localVoiceUnavailable, ttsFallback, allowPreAudio: !state.OnlineQuestion);
            return;
        }

        var prefixPlayed = await state.Playback;
        if (!prefixPlayed)
        {
            await SpeakAsync(answer, settings, localVoiceUnavailable, ttsFallback, allowPreAudio: !state.OnlineQuestion);
            return;
        }
        if (!answer.StartsWith(state.Prefix.Text, StringComparison.Ordinal))
        {
            _appendEvidence(" · streamed first sentence used; rejected remainder suppressed");
            ReportProgress(100, "完成（已抑制未验证的后续内容）", "Complete (unvalidated remainder suppressed)");
            return;
        }

        var remainder = answer[state.Prefix.Text.Length..].TrimStart();
        if (!string.IsNullOrWhiteSpace(remainder))
            await SpeakAsync(remainder, settings, localVoiceUnavailable, ttsFallback, "close");
    }

    private async Task<byte[]> SynthesizeSegmentAsync(
        string text,
        int index,
        int count,
        string radioMode,
        EngineerSettings settings)
    {
        var start = count == 1 ? 35 : index == 0 ? 30 : 58;
        var end = count == 1 ? 90 : index == 0 ? 55 : 90;
        var progress = new Progress<LocalVoiceProgress>(item =>
        {
            var ratio = Math.Clamp((item.Percent - 35) / 55d, 0, 1);
            var mapped = (int)Math.Round(start + ((end - start) * ratio));
            var suffix = count > 1 ? $" ({index + 1}/{count})" : "";
            _progress(mapped, _localizeVoiceStage(item.Stage) + suffix, item.ElapsedMilliseconds);
        });
        return await _localVoice.SynthesizeAsync(ChineseRadioText.Format(text, settings.VoiceLanguage), settings.VoiceLanguage, progress, radioMode);
    }

    private async Task<bool> PlayStreamedPrefixAsync(AiStreamSentence streamed, EngineerSettings settings)
    {
        string? path = null;
        try
        {
            ReportProgress(28, "Poe 首句已验证，提前合成", "Poe first sentence verified; early synthesis",
                streamed.SentenceReadyMilliseconds);
            var audio = await SynthesizeSegmentAsync(streamed.Text, 0, 2, "open", settings);
            path = await WriteReplySegmentAsync(audio);
            ReportProgress(54, "提前播放第一句", "Playing streamed first sentence",
                streamed.SentenceReadyMilliseconds);
            await _speech.PlayWavAsync(path);
            return true;
        }
        catch (Exception ex)
        {
            _appendEvidence($" · streamed speech fallback: {ex.Message}");
            return false;
        }
        finally
        {
            if (path is not null) DeleteTemporary(path);
        }
    }

    private void ReportProgress(int percent, string chinese, string english, double? elapsedMilliseconds = null) =>
        _progress(percent, _stage(chinese, english), elapsedMilliseconds);

    private static bool UsesMoss(EngineerSettings settings) =>
        settings.LocalChineseTtsEngine == "moss" &&
        !settings.VoiceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> WriteReplySegmentAsync(byte[] audio)
    {
        var path = Path.Combine(Path.GetTempPath(), "iRacingRaceEngineer", $"local-reply-{Guid.NewGuid():N}.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, audio);
        return path;
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
