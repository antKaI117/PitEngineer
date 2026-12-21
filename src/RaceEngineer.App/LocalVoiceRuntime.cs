using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using RaceEngineer.Core;

namespace RaceEngineer.App;

public interface ILocalVoiceRuntime : IDisposable
{
    bool IsReady { get; }
    bool SemanticIntentAvailable { get; }
    bool SupportsStreamingStt { get; }
    string SttEngine { get; }
    string SchedulingStatus { get; }
    string EnglishVoiceStatus { get; }
    Task StartAsync(EngineerSettings settings, CancellationToken cancellationToken = default);
    Task<LocalTranscriptionResult> TranscribeAsync(string wavPath, string language, CancellationToken cancellationToken = default);
    LocalStreamingTranscriptionSession BeginStreamingTranscription(string language);
    Task<LocalIntentClassification> ClassifyIntentAsync(string question, CancellationToken cancellationToken = default);
    Task<byte[]> SynthesizeAsync(string text, string language, IProgress<LocalVoiceProgress>? progress = null, string radioMode = "full", CancellationToken cancellationToken = default);
    void Stop();
}

public sealed record LocalVoiceProgress(int Percent, string Stage, double ElapsedMilliseconds);
public sealed record LocalIntentCandidate(string Intent, double Score);
public sealed record LocalIntentClassification(
    string? Intent,
    double Score,
    double Margin,
    bool Accepted,
    double ElapsedMilliseconds,
    IReadOnlyList<LocalIntentCandidate> Candidates);
public sealed record LocalTranscriptionResult(
    string Text,
    string Engine,
    string Model,
    string? DetectedLanguage,
    double? LanguageProbability,
    double AudioDurationMilliseconds,
    double ElapsedMilliseconds,
    double? Confidence,
    int CpuThreads,
    int BeamSize,
    bool ModelWasLoaded,
    bool Streaming,
    double? StreamingTotalElapsedMilliseconds);

public sealed class LocalVoiceRuntimeRestartRequiredException(string message) : HttpRequestException(message);

public sealed class LocalVoiceRuntime : ILocalVoiceRuntime
{
    private const int MaxAudioBytes = 16 * 1024 * 1024;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private Process? _process;
    private WindowsProcessTreeJob? _processJob;
    private Uri? _baseUri;
    private string _token = "";
    private readonly object _diagnosticLock = new();
    private readonly Queue<string> _startupDiagnostics = new();
    private DirectLocalSpeechRuntime? _direct;

    public bool IsReady { get; private set; }
    public bool SemanticIntentAvailable { get; private set; }
    public bool SupportsStreamingStt { get; private set; }
    public string SttEngine { get; private set; } = "faster-whisper";
    public string SchedulingStatus { get; private set; } = "Default Windows scheduling";
    public string EnglishVoiceStatus { get; private set; } = "English TTS unavailable";

    public Task StartAsync(EngineerSettings settings, CancellationToken cancellationToken = default)
        => StartAsync(settings, null, cancellationToken);

    internal async Task StartAsync(EngineerSettings settings, Action<VoiceStartupStage>? startupProgress,
        CancellationToken cancellationToken = default)
    {
        Stop();
        lock (_diagnosticLock) _startupDiagnostics.Clear();
        if (!settings.UseLocalVoiceRuntime) return;
        var runtimePath = ResolveRuntimePath(settings.LocalVoiceRuntimePath);
        if (!File.Exists(runtimePath))
            throw new FileNotFoundException("Local voice runtime was not found. Select run-local.ps1 or the packaged runtime executable.", runtimePath);

        // MOSS is hosted by the optional development runtime, not the standalone Piper/Melo worker.
        var moss = settings.LocalChineseTtsEngine == "moss";
        if (moss && !File.Exists(ResolveRuntimeAsset(runtimePath, "models", "moss-tts-nano", "official-runtime.json")))
            throw new FileNotFoundException("MOSS is not configured. Run setup-moss.py or select Melo/Piper.");
        if (!moss && (string.IsNullOrWhiteSpace(settings.LocalSttEngine) || settings.LocalSttEngine.Equals("faster-whisper", StringComparison.OrdinalIgnoreCase)))
        {
            var root = RuntimeAssetDirectory(runtimePath);
            var python = Path.GetFileName(runtimePath).Equals("python.exe", StringComparison.OrdinalIgnoreCase)
                ? runtimePath : Path.Combine(root, ".venv", "Scripts", "python.exe");
            _direct = new DirectLocalSpeechRuntime();
            try
            {
                await _direct.StartAsync(settings, root, python, cancellationToken, startupProgress);
                IsReady = _direct.IsReady;
                SemanticIntentAvailable = _direct.SemanticReady;
                SupportsStreamingStt = false;
                SttEngine = "faster-whisper";
                SchedulingStatus = _direct.Status;
                EnglishVoiceStatus = _direct.EnglishVoice;
                return;
            }
            catch { Stop(); throw; }
        }

        var port = ReserveLoopbackPort();
        _baseUri = new Uri($"http://127.0.0.1:{port}/", UriKind.Absolute);
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var start = CreateStartInfo(runtimePath);
        if (Path.GetFileName(runtimePath).Equals("python.exe", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(runtimePath)!, "..", "packaged_runtime.py"));
            start.WorkingDirectory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(runtimePath)!, ".."));
        }
        start.Environment["RACE_ENGINEER_SHARED_TOKEN"] = _token;
        start.Environment["VOICE_RUNTIME_HOST"] = "127.0.0.1";
        start.Environment["VOICE_RUNTIME_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["STT_MODEL"] = string.IsNullOrWhiteSpace(settings.LocalWhisperModel) ? "small" : settings.LocalWhisperModel;
        start.Environment["STT_ENGINE"] = settings.LocalSttEngine;
        start.Environment["STT_BEAM_SIZE"] = Math.Clamp(settings.LocalWhisperBeamSize, 1, 5).ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["STT_DEVICE"] = "cpu";
        start.Environment["STT_COMPUTE_TYPE"] = "int8";
        var recommendedThreads = settings.PreferIntelEfficiencyCores
            ? WindowsEfficiencyCorePolicy.GetRecommendedThreadCount()
            : EfficiencyCoreSelector.RecommendedUnrestrictedThreadCount(Environment.ProcessorCount);
        start.Environment["STT_CPU_THREADS"] = recommendedThreads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["SHERPA_CPU_THREADS"] = Math.Clamp(recommendedThreads, 1, 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["SHERPA_MODEL_DIR"] = ResolveSherpaModelAsset(runtimePath);
        start.Environment["SENSEVOICE_MODEL_DIR"] = ResolveSenseVoiceModelAsset(runtimePath);
        start.Environment["FIRE_RED_ASR2_CTC_MODEL_DIR"] = ResolveFireRedAsr2CtcModelAsset(runtimePath);
        start.Environment["SHERPA_HOTWORDS_PATH"] = ResolveRuntimeAsset(runtimePath, "racing-hotwords.txt");
        start.Environment["SHERPA_HOTWORDS_SCORE"] = "2.0";
        start.Environment["STT_TIMEOUT_SECONDS"] = "20";
        start.Environment["STT_DIAGNOSTICS_PATH"] = Path.Combine(
            EngineerSettingsStore.ResolveDataDirectory(), "stt-diagnostics.jsonl");
        start.Environment["PIPER_EXE"] = settings.LocalPiperExecutable;
        start.Environment["PIPER_MODEL_ZH"] = settings.LocalPiperChineseModel;
        start.Environment["PIPER_MODEL_EN"] = settings.LocalPiperEnglishModel;
        start.Environment["CHINESE_TTS_ENGINE"] = settings.LocalChineseTtsEngine;
        start.Environment["MOSS_MODEL_DIR"] = ResolveRuntimeAsset(runtimePath, "models", "moss-tts-nano");
        start.Environment["MOSS_CPU_THREADS"] = Math.Clamp(recommendedThreads, 1, 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["MOSS_VOICE"] = "zh_1";
        start.Environment["MELO_PYTHON"] = settings.LocalMeloPython;
        start.Environment["MELO_SOURCE_DIR"] = settings.LocalMeloSource;
        start.Environment["MELO_DATA_DIR"] = settings.LocalMeloData;
        start.Environment["ENGLISH_TTS_ENGINE"] = string.IsNullOrWhiteSpace(settings.LocalPiperEnglishModel) ? "kokoro" : "piper";
        start.Environment["KOKORO_MODEL"] = ResolveKokoroAsset(runtimePath, settings.LocalKokoroModel, "model_q8f16.onnx");
        start.Environment["KOKORO_VOICE"] = ResolveKokoroAsset(runtimePath, settings.LocalKokoroVoice, "bm_george.bin");
        start.Environment["KOKORO_TOKENIZER"] = ResolveKokoroAsset(runtimePath, settings.LocalKokoroTokenizer, "tokenizer.json");
        start.Environment["KOKORO_SPEED"] = "1.04";
        start.Environment["FFMPEG_EXE"] = settings.LocalFfmpegExecutable;
        start.Environment["SEMANTIC_INTENT_MODEL"] = ResolveSemanticIntentAsset(runtimePath);
        start.Environment["SEMANTIC_INTENT_THREADS"] = "2";

        _process = Process.Start(start) ?? throw new InvalidOperationException("Local voice runtime could not be started.");
        _process.OutputDataReceived += CaptureDiagnostic;
        _process.ErrorDataReceived += CaptureDiagnostic;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _processJob = WindowsProcessTreeJob.TryAttach(_process);
        var scheduling = settings.PreferIntelEfficiencyCores
            ? WindowsEfficiencyCorePolicy.TryApply(_process)
            : new EfficiencyCoreResult(false, 0, "E-core preference disabled");
        SchedulingStatus = $"{scheduling.Description} · {recommendedThreads} voice threads";
        if (_processJob is not null) SchedulingStatus += " · managed process tree";

        try
        {
            for (var attempt = 0; attempt < 360; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_process.HasExited)
                    throw new InvalidOperationException(
                        $"Local voice runtime exited with code {_process.ExitCode}. {StartupDiagnosticSummary()}");
                try
                {
                    using var response = await _http.GetAsync(new Uri(_baseUri, "health"), cancellationToken);
                    if (response.IsSuccessStatusCode)
                    {
                        var health = await response.Content.ReadAsStringAsync(cancellationToken);
                        using var document = JsonDocument.Parse(health);
                        var radioFxReady = document.RootElement.TryGetProperty("radioFxAvailable", out var available) && available.GetBoolean();
                        var kokoroReady = document.RootElement.TryGetProperty("kokoroAvailable", out var kokoro) && kokoro.GetBoolean();
                        var semanticIntentReady = document.RootElement.TryGetProperty("semanticIntentAvailable", out var semantic) && semantic.GetBoolean();
                        SttEngine = document.RootElement.TryGetProperty("sttEngine", out var sttEngine)
                            ? sttEngine.GetString() ?? "faster-whisper"
                            : "faster-whisper";
                        SupportsStreamingStt = document.RootElement.TryGetProperty("sttStreaming", out var streaming) && streaming.GetBoolean();
                        SemanticIntentAvailable = semanticIntentReady;
                        if (document.RootElement.TryGetProperty("chineseTtsEngine", out var chineseEngine))
                            SchedulingStatus += chineseEngine.GetString() switch
                            {
                                "moss" => " · MOSS-TTS-Nano Chinese CPU ready",
                                "melo" => " · MeloTTS Chinese ready",
                                _ => " · Piper Chinese ready"
                            };
                        var englishEngine = document.RootElement.TryGetProperty("englishTtsEngine", out var engine)
                            ? engine.GetString()
                            : null;
                        if (string.Equals(englishEngine, "kokoro", StringComparison.OrdinalIgnoreCase))
                        {
                            EnglishVoiceStatus = "Kokoro bm_george";
                            SchedulingStatus += kokoroReady ? " · Kokoro George ready" : " · Kokoro George unavailable";
                        }
                        else if (string.Equals(englishEngine, "piper", StringComparison.OrdinalIgnoreCase))
                        {
                            EnglishVoiceStatus = "Piper English";
                            SchedulingStatus += " · Piper English ready";
                        }
                        SchedulingStatus += radioFxReady ? " · Radio FX ready" : " · FFmpeg Radio FX unavailable";
                        SchedulingStatus += semanticIntentReady ? " · Semantic intent ready" : " · Semantic intent unavailable";
                        IsReady = true;
                        return;
                    }
                }
                catch (HttpRequestException) { }
                await Task.Delay(250, cancellationToken);
            }
            throw new TimeoutException("Local voice runtime did not finish voice-model warmup within 90 seconds.");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void CaptureDiagnostic(object sender, DataReceivedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(args.Data)) return;
        lock (_diagnosticLock)
        {
            if (_startupDiagnostics.Count >= 12) _startupDiagnostics.Dequeue();
            _startupDiagnostics.Enqueue(args.Data.Trim());
        }
    }

    private string StartupDiagnosticSummary()
    {
        lock (_diagnosticLock)
        {
            var summary = _startupDiagnostics.Count == 0
                ? "No runtime diagnostic was returned."
                : string.Join(" | ", _startupDiagnostics).Replace(_token, "[token]", StringComparison.Ordinal);
            return summary.Length <= 1200 ? summary : summary[^1200..];
        }
    }

    private static string ResolveKokoroAsset(string runtimePath, string configuredPath, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath)) return configuredPath;
        var runtimeDirectory = RuntimeAssetDirectory(runtimePath);
        return Path.Combine(runtimeDirectory, "models", "kokoro-v1.0-bm-george", fileName);
    }

    private static string ResolveSemanticIntentAsset(string runtimePath)
    {
        var runtimeDirectory = RuntimeAssetDirectory(runtimePath);
        return Path.Combine(runtimeDirectory, "models", "multilingual-e5-small");
    }

    private static string ResolveSherpaModelAsset(string runtimePath) => ResolveRuntimeAsset(
        runtimePath,
        "models",
        "sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05");

    private static string ResolveSenseVoiceModelAsset(string runtimePath) => ResolveRuntimeAsset(
        runtimePath,
        "models",
        "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09");

    private static string ResolveFireRedAsr2CtcModelAsset(string runtimePath)
    {
        const string modelDirectoryName = "sherpa-onnx-fire-red-asr2-ctc-zh_en-int8-2026-02-25";
        var bundled = ResolveRuntimeAsset(runtimePath, "models", modelDirectoryName);
        if (Directory.Exists(bundled)) return bundled;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "iRacingRaceEngineer", "models", modelDirectoryName);
    }

    private static string ResolveRuntimeAsset(string runtimePath, params string[] parts)
    {
        var runtimeDirectory = RuntimeAssetDirectory(runtimePath);
        return Path.Combine([runtimeDirectory, .. parts]);
    }

    private static string RuntimeAssetDirectory(string runtimePath)
    {
        var directory = Path.GetDirectoryName(runtimePath)
            ?? throw new InvalidOperationException("Local voice runtime directory could not be resolved.");
        return Path.GetFileName(runtimePath).Equals("python.exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(Path.Combine(directory, "..")) : directory;
    }

    public async Task<LocalIntentClassification> ClassifyIntentAsync(
        string question,
        CancellationToken cancellationToken = default)
    {
        if (_direct is not null) return await _direct.ClassifyAsync(question, cancellationToken);
        EnsureReady();
        var body = JsonSerializer.Serialize(new { question });
        using var request = CreateRequest(HttpMethod.Post, "v1/intent/classify",
            new StringContent(body, Encoding.UTF8, "application/json"));
        using var response = await _http.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Local semantic intent returned {(int)response.StatusCode}: {Limit(responseBody, 300)}");
        using var json = JsonDocument.Parse(responseBody);
        var root = json.RootElement;
        var candidates = new List<LocalIntentCandidate>();
        if (root.TryGetProperty("candidates", out var candidateArray) && candidateArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var candidate in candidateArray.EnumerateArray())
            {
                if (candidate.TryGetProperty("intent", out var candidateIntent) && candidateIntent.ValueKind == JsonValueKind.String &&
                    candidate.TryGetProperty("score", out var candidateScore) && candidateScore.TryGetDouble(out var parsedScore) &&
                    candidateIntent.GetString() is string name)
                    candidates.Add(new(name, parsedScore));
            }
        }
        var bestIntent = root.TryGetProperty("intent", out var intent) && intent.ValueKind == JsonValueKind.String
            ? intent.GetString()
            : null;
        var bestScore = root.TryGetProperty("score", out var score) ? score.GetDouble() : 0;
        if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(bestIntent))
            candidates.Add(new(bestIntent, bestScore));
        return new(
            bestIntent,
            bestScore,
            root.TryGetProperty("margin", out var margin) ? margin.GetDouble() : 0,
            root.TryGetProperty("accepted", out var accepted) && accepted.GetBoolean(),
            root.TryGetProperty("elapsedMs", out var elapsed) ? elapsed.GetDouble() : 0,
            candidates);
    }

    public async Task<LocalTranscriptionResult> TranscribeAsync(string wavPath, string language, CancellationToken cancellationToken = default)
    {
        if (_direct is not null) return await _direct.TranscribeAsync(wavPath, language, cancellationToken);
        EnsureReady();
        await using var stream = File.OpenRead(wavPath);
        using var form = new MultipartFormDataContent();
        using var audio = new StreamContent(stream);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "audio", "ptt.wav");
        form.Add(new StringContent(language, Encoding.UTF8), "language");
        using var request = CreateRequest(HttpMethod.Post, "v1/audio/transcriptions", form);
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var restartRequired = response.Headers.TryGetValues("X-Voice-Runtime-Restart-Required", out var values)
                && values.Any(value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
            if (restartRequired)
                throw new LocalVoiceRuntimeRestartRequiredException(
                    $"Local STT timed out and the voice runtime must restart: {ReadErrorDetail(body)}");
            throw new HttpRequestException($"Local STT returned {(int)response.StatusCode}: {ReadErrorDetail(body)}");
        }
        return ParseTranscription(body);
    }

    public LocalStreamingTranscriptionSession BeginStreamingTranscription(string language)
    {
        EnsureReady();
        if (!SupportsStreamingStt)
            throw new InvalidOperationException("The configured local STT engine does not support streaming.");
        var builder = new UriBuilder(new Uri(_baseUri!, "v1/audio/transcriptions/stream"))
        {
            Scheme = "ws"
        };
        return new LocalStreamingTranscriptionSession(builder.Uri, _token, language, ParseTranscription);
    }

    private static LocalTranscriptionResult ParseTranscription(string body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidDataException(error.GetString());
        var text = root.TryGetProperty("text", out var value) ? value.GetString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Local STT returned no transcript.");
        var diagnostic = root.TryGetProperty("diagnostic", out var details) && details.ValueKind == JsonValueKind.Object
            ? details
            : default;
        return new(
            text,
            ReadString(diagnostic, "engine") ?? "faster-whisper",
            ReadString(diagnostic, "model") ?? "unknown",
            ReadString(diagnostic, "detectedLanguage"),
            ReadDouble(diagnostic, "languageProbability"),
            ReadDouble(diagnostic, "audioDurationMs") ?? 0,
            ReadDouble(diagnostic, "elapsedMs") ?? 0,
            ReadDouble(diagnostic, "confidenceApprox"),
            ReadInt(diagnostic, "cpuThreads") ?? 0,
            ReadInt(diagnostic, "beamSize") ?? 0,
            ReadBool(diagnostic, "modelWasLoaded") ?? false,
            ReadBool(diagnostic, "streaming") ?? false,
            ReadDouble(diagnostic, "streamingTotalElapsedMs"));
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? ReadDouble(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool? ReadBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static string ReadErrorDetail(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                return Limit(detail.GetString() ?? "Unknown STT error.", 300);
        }
        catch (JsonException) { }
        return Limit(body, 300);
    }

    public async Task<byte[]> SynthesizeAsync(
        string text,
        string language,
        IProgress<LocalVoiceProgress>? progress = null,
        string radioMode = "full",
        CancellationToken cancellationToken = default)
    {
        if (_direct is not null) return await _direct.SynthesizeAsync(text, language, progress, radioMode, cancellationToken);
        EnsureReady();
        var stageTimer = Stopwatch.StartNew();
        progress?.Report(new(35, "TTS synthesis", 0));
        var body = JsonSerializer.Serialize(new { text, language });
        using var speechRequest = CreateRequest(HttpMethod.Post, "v1/audio/speech/raw", new StringContent(body, Encoding.UTF8, "application/json"));
        using var speechResponse = await _http.SendAsync(speechRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!speechResponse.IsSuccessStatusCode)
        {
            var detail = await speechResponse.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Local TTS returned {(int)speechResponse.StatusCode}: {Limit(detail, 300)}");
        }
        var isEnglish = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var engine = ReadHeader(speechResponse, "X-TTS-Engine");
        var voice = ReadHeader(speechResponse, "X-TTS-Voice");
        if (isEnglish && !string.Equals(engine, "kokoro", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(engine, "piper", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Local TTS returned an unexpected English voice ({engine}/{voice}).");
        var rawVoice = await ReadWaveAsync(speechResponse, cancellationToken);
        var engineLabel = engine switch { "moss" => "MOSS-TTS-Nano CPU", "melo" => "MeloTTS", "piper" => "Piper", _ => "Kokoro" };
        progress?.Report(new(70, $"{engineLabel} complete", stageTimer.Elapsed.TotalMilliseconds));

        stageTimer.Restart();
        progress?.Report(new(75, "Radio FX", 0));
        using var form = new MultipartFormDataContent();
        using var audio = new ByteArrayContent(rawVoice);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "audio", "voice.wav");
        form.Add(new StringContent(radioMode, Encoding.UTF8), "mode");
        using var fxRequest = CreateRequest(HttpMethod.Post, "v1/audio/radio-fx", form);
        using var fxResponse = await _http.SendAsync(fxRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!fxResponse.IsSuccessStatusCode)
        {
            var detail = await fxResponse.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Radio FX returned {(int)fxResponse.StatusCode}: {Limit(detail, 300)}");
        }
        if (!string.Equals(ReadHeader(fxResponse, "X-Radio-FX"), "applied", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local TTS returned audio without the required radio effect.");
        var result = await ReadWaveAsync(fxResponse, cancellationToken);
        progress?.Report(new(90, "Radio FX complete", stageTimer.Elapsed.TotalMilliseconds));
        return result;
    }

    private static async Task<byte[]> ReadWaveAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not "audio/wav" and not "audio/x-wav")
            throw new InvalidDataException("Local voice runtime did not return WAV audio.");
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (output.Length <= MaxAudioBytes)
        {
            var read = await input.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        var result = output.ToArray();
        if (result.Length is < 44 or > MaxAudioBytes) throw new InvalidDataException("Local TTS returned an invalid WAV file.");
        return result;
    }

    private static string? ReadHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, HttpContent content)
    {
        var request = new HttpRequestMessage(method, new Uri(_baseUri!, path)) { Content = content };
        request.Headers.Add("X-Race-Engineer-Token", _token);
        return request;
    }

    private static ProcessStartInfo CreateStartInfo(string runtimePath)
    {
        ProcessStartInfo start;
        if (Path.GetExtension(runtimePath).Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            start = new ProcessStartInfo("powershell.exe");
            start.ArgumentList.Add("-NoLogo");
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-File");
            start.ArgumentList.Add(runtimePath);
        }
        else if (Path.GetExtension(runtimePath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            start = new ProcessStartInfo(runtimePath);
        }
        else
        {
            throw new InvalidOperationException("Local voice runtime must be a .ps1 development launcher or packaged .exe.");
        }
        start.WorkingDirectory = Path.GetDirectoryName(runtimePath)!;
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        start.WindowStyle = ProcessWindowStyle.Hidden;
        return start;
    }

    private static string ResolveRuntimePath(string configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath)) return Path.GetFullPath(configuredPath);
        return Path.Combine(AppContext.BaseDirectory, "voice-runtime", "RaceEngineer.VoiceRuntime.exe");
    }

    private static int ReserveLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private void EnsureReady()
    {
        if (_direct is not null)
        {
            if (!_direct.IsReady) throw new InvalidOperationException("Direct speech runtime is not ready.");
            return;
        }
        if (!IsReady || _baseUri is null || _process is null || _process.HasExited)
            throw new InvalidOperationException("Local voice runtime is not ready.");
    }

    public void Stop()
    {
        _direct?.Dispose();
        _direct = null;
        IsReady = false;
        SemanticIntentAvailable = false;
        SupportsStreamingStt = false;
        SttEngine = "faster-whisper";
        EnglishVoiceStatus = "English TTS unavailable";
        var process = _process;
        var processJob = _processJob;
        _process = null;
        _processJob = null;
        if (process is not null)
        {
            try
            {
                processJob?.Terminate();
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                if (!process.HasExited) process.WaitForExit(2000);
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            finally
            {
                processJob?.Dispose();
                process.Dispose();
            }
        }
        else processJob?.Dispose();
        _baseUri = null;
        _token = "";
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max];
    public void Dispose() { Stop(); _http.Dispose(); }
}

public sealed class LocalStreamingTranscriptionSession : IDisposable
{
    private const int MaxResponseBytes = 64 * 1024;
    private readonly ClientWebSocket _socket = new();
    private readonly Channel<byte[]> _audio = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Func<string, LocalTranscriptionResult> _parse;
    private readonly Task<LocalTranscriptionResult> _worker;
    private int _finished;

    internal LocalStreamingTranscriptionSession(
        Uri uri,
        string token,
        string language,
        Func<string, LocalTranscriptionResult> parse)
    {
        _parse = parse;
        _socket.Options.SetRequestHeader("X-Race-Engineer-Token", token);
        _socket.Options.SetRequestHeader("X-STT-Language", language);
        _worker = RunAsync(uri, _cancellation.Token);
    }

    public void AcceptAudio(ReadOnlyMemory<byte> pcm16)
    {
        if (pcm16.IsEmpty || Volatile.Read(ref _finished) != 0) return;
        if (!_audio.Writer.TryWrite(pcm16.ToArray()))
            throw new InvalidOperationException("Streaming STT audio queue is closed.");
    }

    public async Task<LocalTranscriptionResult> FinishAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0)
            throw new InvalidOperationException("Streaming STT session has already finished.");
        _audio.Writer.TryComplete();
        return await _worker.WaitAsync(cancellationToken);
    }

    private async Task<LocalTranscriptionResult> RunAsync(Uri uri, CancellationToken cancellationToken)
    {
        await _socket.ConnectAsync(uri, cancellationToken);
        await foreach (var chunk in _audio.Reader.ReadAllAsync(cancellationToken))
            await _socket.SendAsync(chunk, WebSocketMessageType.Binary, true, cancellationToken);

        var end = Encoding.UTF8.GetBytes("{\"end\":true}");
        await _socket.SendAsync(end, WebSocketMessageType.Text, true, cancellationToken);
        using var response = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var received = await _socket.ReceiveAsync(buffer, cancellationToken);
            if (received.MessageType == WebSocketMessageType.Close)
                throw new InvalidDataException($"Streaming STT closed before returning a transcript ({_socket.CloseStatusDescription}).");
            response.Write(buffer, 0, received.Count);
            if (response.Length > MaxResponseBytes)
                throw new InvalidDataException("Streaming STT response is too large.");
            if (received.EndOfMessage) break;
        }
        return _parse(Encoding.UTF8.GetString(response.ToArray()));
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _finished, 1);
        _audio.Writer.TryComplete();
        _cancellation.Cancel();
        _socket.Dispose();
        _cancellation.Dispose();
    }
}


internal sealed record EfficiencyCoreResult(bool Applied, int ProcessorCount, string Description);

internal static class WindowsEfficiencyCorePolicy
{
    private const int CpuSetInformationType = 0;

    public static int GetRecommendedThreadCount()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var isIntel = IsIntelProcessor();
            var selected = EfficiencyCoreSelector.Select(ReadCpuSets(current.Handle), isIntel);
            return selected.Count == 0 ? (isIntel ? 2 : 8) : Math.Clamp(selected.Count, 1, 4);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return 8;
        }
    }

    public static EfficiencyCoreResult TryApply(Process process)
    {
        try
        {
            var isIntel = IsIntelProcessor();
            var selected = EfficiencyCoreSelector.Select(ReadCpuSets(process.Handle), isIntel);
            if (selected.Count == 0)
                return new(false, 0, isIntel ? "Intel E-cores not detected; Windows scheduling used" : "Non-Intel CPU; Windows scheduling used");
            var ids = selected.Select(set => set.Id).ToArray();
            if (!SetProcessDefaultCpuSets(process.Handle, ids, (uint)ids.Length))
                return new(false, 0, $"E-core CPU-set request failed ({Marshal.GetLastWin32Error()})");

            ApplyInheritedAffinityWhenPossible(process, selected);
            return new(true, selected.Count, $"Restricted to {selected.Count} Intel E-core logical processors");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(false, 0, $"E-core policy unavailable: {ex.GetType().Name}");
        }
    }

    private static bool IsIntelProcessor()
    {
        var vendor = Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "VendorIdentifier",
            "")?.ToString();
        return string.Equals(vendor, "GenuineIntel", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<CpuSetDescriptor> ReadCpuSets(IntPtr processHandle)
    {
        GetSystemCpuSetInformation(IntPtr.Zero, 0, out var required, processHandle, 0);
        if (required == 0) return [];
        var buffer = Marshal.AllocHGlobal(checked((int)required));
        try
        {
            if (!GetSystemCpuSetInformation(buffer, required, out var returned, processHandle, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new List<CpuSetDescriptor>();
            var offset = 0;
            var returnedBytes = checked((int)returned);
            while (offset + 8 <= returnedBytes)
            {
                var size = Marshal.ReadInt32(buffer, offset);
                if (size < 20 || offset + size > returnedBytes) break;
                var type = Marshal.ReadInt32(buffer, offset + 4);
                if (type == CpuSetInformationType)
                {
                    var flags = Marshal.ReadByte(buffer, offset + 19);
                    result.Add(new(
                        unchecked((uint)Marshal.ReadInt32(buffer, offset + 8)),
                        unchecked((ushort)Marshal.ReadInt16(buffer, offset + 12)),
                        Marshal.ReadByte(buffer, offset + 14),
                        Marshal.ReadByte(buffer, offset + 18),
                        (flags & 0x02) != 0,
                        (flags & 0x04) != 0));
                }
                offset += size;
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void ApplyInheritedAffinityWhenPossible(Process process, IReadOnlyList<CpuSetDescriptor> selected)
    {
        if (selected.Any(set => set.Group != 0 || set.LogicalProcessorIndex >= IntPtr.Size * 8)) return;
        ulong mask = 0;
        foreach (var set in selected) mask |= 1UL << set.LogicalProcessorIndex;
        if (mask != 0) process.ProcessorAffinity = unchecked((IntPtr)(long)mask);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr information,
        uint bufferLength,
        out uint returnedLength,
        IntPtr process,
        uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(IntPtr process, uint[] cpuSetIds, uint cpuSetIdCount);
}
