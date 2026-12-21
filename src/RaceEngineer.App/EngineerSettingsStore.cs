using System.IO;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal sealed class EngineerSettingsStore
{
    private readonly string _path;
    private readonly string _dataDirectory;
    private readonly string _baseDirectory;

    public EngineerSettingsStore(string dataDirectory, string? baseDirectory = null)
    {
        _dataDirectory = dataDirectory;
        _path = Path.Combine(dataDirectory, "settings.json");
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    public static string ResolveDataDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("RACE_ENGINEER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        if (PackagedVoiceAssets.Exists(AppContext.BaseDirectory))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                PackagedVoiceAssets.IsEnglishOnly(AppContext.BaseDirectory) ? "iRacingRaceEngineer-EnglishTTS" : "iRacingRaceEngineer");

        // A development build may be started through start-app.ps1, dotnet run, or
        // directly from bin/Debug. Keep all three entry points on the same local
        // settings and trace directory when the repository's .local-data already
        // exists. Packaged builds have no solution marker and continue to use the
        // normal per-user LocalAppData directory.
        var developmentDataDirectory = FindDevelopmentDataDirectory(AppContext.BaseDirectory);
        return developmentDataDirectory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iRacingRaceEngineer");
    }

    internal static string? FindDevelopmentDataDirectory(string startDirectory)
    {
        try
        {
            var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));
            for (var depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
            {
                if (!File.Exists(Path.Combine(directory.FullName, "iRacingRaceEngineer.sln"))) continue;
                var localData = Path.Combine(directory.FullName, ".local-data");
                if (Directory.Exists(localData) || File.Exists(Path.Combine(localData, "settings.json")))
                    return localData;
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        return null;
    }

    public void LoadInto(EngineerSettings target)
    {
        var loadedSettings = false;
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<EngineerSettings>(File.ReadAllText(_path));
                if (loaded is not null) { CopySafe(loaded, target); loadedSettings = true; }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        ApplyDefaults(target);
        RadioHotkeys.Normalize(target);
        if (PackagedVoiceAssets.Exists(_baseDirectory) && target.PackagedVoiceDefaultsVersion < 1)
        {
            // Repair legacy unconfigured profiles once, not on every startup or
            // Apply voice settings. Never replace a configured external STT route.
            if (!target.UseVoiceServer && string.IsNullOrWhiteSpace(target.TranscriptionBaseUrl))
            {
                target.UseLocalVoiceRuntime = true;
                if (!PackagedVoiceAssets.IsEnglishOnly(_baseDirectory))
                {
                    if (!loadedSettings || (target.LocalChineseTtsEngine != "moss" && !PiperVoiceModel.IsAvailable(target.LocalPiperChineseModel)))
                        target.LocalChineseTtsEngine = "melo";
                    // Keep existing language, microphone, hotkeys and model-provider choices.
                    if (!loadedSettings) target.VoiceLanguage = target.Language;
                }
            }
            target.PackagedVoiceDefaultsVersion = 1;
        }
    }

    public void Save(EngineerSettings source)
    {
        var safe = new EngineerSettings();
        CopySafe(source, safe);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(safe, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void ApplyDefaults(EngineerSettings settings)
    {
        PackagedVoiceAssets.Apply(settings, _baseDirectory);
        if (!PackagedVoiceAssets.Exists(_baseDirectory) && settings.LocalSttEngine == "faster-whisper"
            && Path.IsPathRooted(settings.LocalWhisperModel)
            && !Directory.Exists(settings.LocalWhisperModel))
            settings.LocalWhisperModel = "small";
        if (settings.LocalChineseTtsEngine == "melo" && !PackagedVoiceAssets.Exists(_baseDirectory))
        {
            var local = FindDevelopmentDataDirectory(_baseDirectory);
            if (local is not null)
            {
                var python = Path.Combine(local, "melo-env", "Scripts", "python.exe");
                if (!File.Exists(settings.LocalMeloPython) && File.Exists(python)) settings.LocalMeloPython = python;
                if (!Directory.Exists(settings.LocalMeloSource)) settings.LocalMeloSource = Path.Combine(local, "MeloTTS");
                if (!Directory.Exists(settings.LocalMeloData)) settings.LocalMeloData = Path.Combine(local, "melo-data");
            }
        }
        if (string.IsNullOrWhiteSpace(settings.PreAudioOkPath)) settings.PreAudioOkPath = Path.Combine(_dataDirectory, "pre-audio", "ok.wav");
        if (string.IsNullOrWhiteSpace(settings.PreAudioCheckingPath)) settings.PreAudioCheckingPath = Path.Combine(_dataDirectory, "pre-audio", "checking.wav");
        if (string.IsNullOrWhiteSpace(settings.PreAudioCopyPath)) settings.PreAudioCopyPath = Path.Combine(_dataDirectory, "pre-audio", "copy-checking.wav");
        settings.PreAudioDelayMilliseconds = Math.Clamp(settings.PreAudioDelayMilliseconds, 250, 5000);
        ApplyVoiceModelDefaults(settings);
    }

    private static void ApplyVoiceModelDefaults(EngineerSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.LocalVoiceRuntimePath)) return;
        try
        {
            var runtimeDirectory = Path.GetDirectoryName(Path.GetFullPath(settings.LocalVoiceRuntimePath));
            if (runtimeDirectory is null) return;
            var models = Path.Combine(runtimeDirectory, "models");
            settings.LocalSttEngine = string.IsNullOrWhiteSpace(settings.LocalSttEngine)
                ? (Directory.Exists(Path.Combine(models,
                    "sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05"))
                    ? "sherpa-onnx"
                    : "faster-whisper")
                : NormalizeLocalSttEngine(settings.LocalSttEngine);
            SetFirstExistingWhenMissing(settings.LocalPiperChineseModel,
                value => settings.LocalPiperChineseModel = value,
                Path.Combine(models, "zh_CN-huayan-medium.onnx"),
                Path.Combine(models, "zh_CN-chaowen-medium.onnx"));
            SetFirstExistingWhenMissing(settings.LocalPiperEnglishModel,
                value => settings.LocalPiperEnglishModel = value,
                Path.Combine(models, "en_US-kusal-medium.onnx"),
                Path.Combine(models, "en_US-joe-medium.onnx"),
                Path.Combine(models, "en_GB-alan-medium.onnx"),
                Path.Combine(models, "en_US-norman-medium.onnx"),
                Path.Combine(models, "en_US-danny-low.onnx"));
            var kokoro = Path.Combine(models, "kokoro-v1.0-bm-george");
            if (string.IsNullOrWhiteSpace(settings.LocalKokoroModel)) settings.LocalKokoroModel = Path.Combine(kokoro, "model_q8f16.onnx");
            if (string.IsNullOrWhiteSpace(settings.LocalKokoroVoice)) settings.LocalKokoroVoice = Path.Combine(kokoro, "bm_george.bin");
            if (string.IsNullOrWhiteSpace(settings.LocalKokoroTokenizer)) settings.LocalKokoroTokenizer = Path.Combine(kokoro, "tokenizer.json");
        }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
    }

    private static void SetFirstExistingWhenMissing(string current, Action<string> assign, params string[] candidates)
    {
        if (!string.IsNullOrWhiteSpace(current) && File.Exists(current)) return;
        var match = candidates.FirstOrDefault(File.Exists);
        if (match is not null) assign(match);
    }

    private static void CopySafe(EngineerSettings source, EngineerSettings target)
    {
        target.Provider = source.Provider; target.BaseUrl = source.BaseUrl; target.Model = source.Model;
        target.UseModelForWording = source.UseModelForWording;
        target.Language = source.Language?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ? "en" : "zh-CN";
        target.SttLanguage = NormalizeSttLanguage(source.SttLanguage);
        target.VoiceLanguage = source.VoiceLanguage?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ? "en" : "zh-CN";
        target.PttVirtualKey = source.PttVirtualKey;
        target.ReportVirtualKey = source.ReportVirtualKey; target.TranscriptionBaseUrl = source.TranscriptionBaseUrl;
        target.TranscriptionModel = source.TranscriptionModel; target.UseLocalVoiceRuntime = source.UseLocalVoiceRuntime;
        target.PackagedVoiceDefaultsVersion = source.PackagedVoiceDefaultsVersion;
        target.LocalVoiceRuntimePath = source.LocalVoiceRuntimePath; target.LocalSttEngine = source.LocalSttEngine;
        target.LocalWhisperModel = source.LocalWhisperModel;
        target.LocalWhisperBeamSize = Math.Clamp(source.LocalWhisperBeamSize, 1, 5);
        target.LocalPiperExecutable = source.LocalPiperExecutable; target.LocalPiperChineseModel = source.LocalPiperChineseModel;
        target.LocalChineseTtsEngine = source.LocalChineseTtsEngine is "melo" or "moss" ? source.LocalChineseTtsEngine : "piper";
        target.LocalMeloPython = source.LocalMeloPython; target.LocalMeloSource = source.LocalMeloSource;
        target.LocalMeloData = source.LocalMeloData;
        target.LocalPiperEnglishModel = source.LocalPiperEnglishModel; target.LocalKokoroModel = source.LocalKokoroModel;
        target.LocalKokoroVoice = source.LocalKokoroVoice; target.LocalKokoroTokenizer = source.LocalKokoroTokenizer;
        target.LocalFfmpegExecutable = source.LocalFfmpegExecutable; target.EnablePreAudio = source.EnablePreAudio;
        target.EnableAutomaticReports = source.EnableAutomaticReports;
        target.UseCornerTurnNumbers = source.UseCornerTurnNumbers;
        target.EnableSubtitleOverlay = source.EnableSubtitleOverlay;
        target.SubtitleOverlayLeft = IsFinite(source.SubtitleOverlayLeft) ? source.SubtitleOverlayLeft : null;
        target.SubtitleOverlayTop = IsFinite(source.SubtitleOverlayTop) ? source.SubtitleOverlayTop : null;
        target.SubtitleOverlayWidth = IsFinite(source.SubtitleOverlayWidth)
            ? Math.Clamp(source.SubtitleOverlayWidth!.Value, 420, 1200)
            : null;
        target.SubtitleOverlayScale = double.IsFinite(source.SubtitleOverlayScale)
            ? Math.Clamp(source.SubtitleOverlayScale, 0.75, 1.5)
            : 1;
        target.EnablePitCommands = source.EnablePitCommands;
        target.PreAudioDelayMilliseconds = source.PreAudioDelayMilliseconds; target.PreAudioOkPath = source.PreAudioOkPath;
        target.PreAudioCheckingPath = source.PreAudioCheckingPath; target.PreAudioCopyPath = source.PreAudioCopyPath;
        target.PreferIntelEfficiencyCores = source.PreferIntelEfficiencyCores; target.UseVoiceServer = source.UseVoiceServer;
        target.VoiceServerBaseUrl = source.VoiceServerBaseUrl;
        target.AllowInsecureRemoteVoiceServer = source.AllowInsecureRemoteVoiceServer;
    }

    private static string NormalizeSttLanguage(string? language) => language?.ToLowerInvariant() switch
    {
        "en" => "en",
        "zh" or "zh-hk" or "zh-cn" or "zh-tw" => "zh-CN",
        _ => "auto"
    };

    private static string NormalizeLocalSttEngine(string? engine) => engine?.ToLowerInvariant() switch
    {
        "sherpa" or "sherpa-onnx" => "sherpa-onnx",
        "sensevoice" or "sensevoice-onnx" => "sensevoice-onnx",
        "firered" or "fireredasr2" or "fire-red-asr2-ctc" or "fire-red-asr2-ctc-int8" => "fire-red-asr2-ctc-int8",
        _ => "faster-whisper"
    };

    private static bool IsFinite(double? value) => value is double number && double.IsFinite(number);
}
