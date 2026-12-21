using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

/// <summary>C# owns speech orchestration and private E5 ranking; no legacy HTTP/Python coordinator.</summary>
internal sealed class DirectLocalSpeechRuntime : IDisposable
{
    private JsonLineWorker? _speech;
    private JsonLineWorker? _stt;
    private LocalSemanticClassifier? _semantic;
    private bool _melo;
    private string _model = "";
    private int _threads;
    private int _beam;
    public bool IsReady => _speech?.IsAlive == true && _stt?.IsAlive == true;
    public bool SemanticReady => _semantic?.IsReady == true;
    public string Status { get; private set; } = "Direct speech IPC";
    public string EnglishVoice { get; private set; } = "";

    public async Task StartAsync(EngineerSettings settings, string root, string python, CancellationToken cancellationToken,
        Action<VoiceStartupStage>? startupProgress = null)
    {
        _threads = settings.PreferIntelEfficiencyCores ? WindowsEfficiencyCorePolicy.GetRecommendedThreadCount() : EfficiencyCoreSelector.RecommendedUnrestrictedThreadCount(Environment.ProcessorCount);
        _beam = Math.Clamp(settings.LocalWhisperBeamSize, 1, 5);
        _melo = settings.LocalChineseTtsEngine == "melo";
        var selectedModel = string.IsNullOrWhiteSpace(settings.LocalWhisperModel) ? "small" : settings.LocalWhisperModel;
        _model = Directory.Exists(selectedModel) ? Path.GetFullPath(selectedModel)
            : Directory.Exists(Path.Combine(root, selectedModel)) ? Path.GetFullPath(Path.Combine(root, selectedModel))
            : Path.Combine(root, "models", "faster-whisper-" + selectedModel);
        if (!File.Exists(Path.Combine(_model, "model.bin"))) throw new FileNotFoundException("Local faster-whisper model is missing.");
        void Scheduling(Process process) { if (settings.PreferIntelEfficiencyCores) WindowsEfficiencyCorePolicy.TryApply(process); }
        var worker = Path.Combine(root, "speech_runtime", "worker.py");
        var englishEngine = string.IsNullOrWhiteSpace(settings.LocalPiperEnglishModel) ? "kokoro" : "piper";
        EnglishVoice = englishEngine == "piper" ? "Piper English" : "Kokoro bm_george";
        string Kokoro(string configured, string filename) => string.IsNullOrWhiteSpace(configured) ? Path.Combine(root, "models", "kokoro-v1.0-bm-george", filename) : configured;
        try
        {
            startupProgress?.Invoke(VoiceStartupStage.WorkerStart);
            _speech = new(python, worker, Scheduling);
            _stt = new(python, worker, Scheduling);
            startupProgress?.Invoke(VoiceStartupStage.WorkerConfigure);
            await _speech.CallAsync("configure", new { settings = new
            {
                stt_cpu_threads = _threads, english_tts_engine = englishEngine,
                chinese_tts_engine = settings.LocalChineseTtsEngine,
                piper_model_en = settings.LocalPiperEnglishModel, piper_model_zh = settings.LocalPiperChineseModel,
                piper_length_scale = 1.08, piper_noise_scale = .72, piper_noise_w_scale = .86,
                melo_python = settings.LocalMeloPython, melo_source = settings.LocalMeloSource, melo_data = settings.LocalMeloData,
                kokoro_model = Kokoro(settings.LocalKokoroModel, "model_q8f16.onnx"),
                kokoro_voice = Kokoro(settings.LocalKokoroVoice, "bm_george.bin"),
                kokoro_tokenizer = Kokoro(settings.LocalKokoroTokenizer, "tokenizer.json"), kokoro_speed = 1.04,
                ffmpeg_executable = settings.LocalFfmpegExecutable
            } }, cancellationToken);
            startupProgress?.Invoke(VoiceStartupStage.TtsWarmup);
            await _speech.CallAsync("warmup_tts", new { }, cancellationToken, 90);
            startupProgress?.Invoke(VoiceStartupStage.SttWarmup);
            await _stt.CallAsync("load_stt", new { model = _model, device = "cpu", compute_type = "int8", cpu_threads = _threads, num_workers = 1 }, cancellationToken, 90);
            var chineseStatus = _melo ? "MeloTTS Chinese ready" :
                PiperVoiceModel.IsAvailable(settings.LocalPiperChineseModel) ? "Piper Chinese ready" : "Chinese TTS not configured";
            Status = $"C# direct speech IPC · {_threads} voice threads · {chineseStatus} · {EnglishVoice} ready · Radio FX";
            try
            {
                startupProgress?.Invoke(VoiceStartupStage.SemanticWarmup);
                _semantic = new(python, root, Scheduling);
                await _semantic.WarmupAsync(Path.Combine(root, "models", "multilingual-e5-small"), cancellationToken);
                Status += " · private C# E5 ranking ready";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                _semantic?.Dispose(); _semantic = null;
                Status += " · semantic intent unavailable";
            }
        }
        catch { Dispose(); throw; }
    }

    public Task<LocalIntentClassification> ClassifyAsync(string question, CancellationToken cancellationToken) =>
        _semantic?.ClassifyAsync(question, cancellationToken) ?? throw new InvalidOperationException("Semantic intent unavailable.");

    public async Task<LocalTranscriptionResult> TranscribeAsync(string wavPath, string language, CancellationToken cancellationToken)
    {
        if (!IsReady) throw new LocalVoiceRuntimeRestartRequiredException("Local inference worker restart required.");
        var timer = Stopwatch.StartNew();
        JsonElement result;
        try
        {
            result = await _stt!.CallAsync("transcribe", new { input_path = Path.GetFullPath(wavPath),
                language = language == "auto" ? null : language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh",
                beam_size = _beam, initial_prompt = InitialPrompt(language) }, cancellationToken, 20);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new LocalVoiceRuntimeRestartRequiredException("Local STT timed out; restart required."); }
        var segments = result.GetProperty("segments").EnumerateArray().Where(segment =>
            !string.IsNullOrWhiteSpace(segment.GetProperty("text").GetString()) && segment.GetProperty("no_speech_prob").GetDouble() < .65).ToArray();
        var confidence = segments.Length == 0 ? double.NegativeInfinity : segments.Average(segment => segment.GetProperty("avg_logprob").GetDouble());
        if (!double.IsFinite(confidence) || confidence < -1.2) throw new InvalidDataException("Speech recognition confidence is too low.");
        var text = RacingTranscriptNormalizer.Normalize(string.Join(" ", segments.Select(segment => segment.GetProperty("text").GetString()!.Trim())));
        text = NormalizeTyreHomophones(text);
        var info = result.GetProperty("info");
        var reply = new LocalTranscriptionResult(text, "faster-whisper", _model, info.GetProperty("language").GetString(),
            OptionalNumber(info, "language_probability"), WaveDuration(wavPath), timer.Elapsed.TotalMilliseconds,
            Math.Exp(confidence), _threads, _beam, true, false, null);
        // Preserve local diagnostics without transcript/audio or model credentials.
        try
        {
            var directory = EngineerSettingsStore.ResolveDataDirectory();
            Directory.CreateDirectory(directory);
            var diagnostic = JsonSerializer.Serialize(new { timestampUtc = DateTimeOffset.UtcNow, engine = reply.Engine,
                model = reply.Model, outcome = "success", requestedLanguage = language, detectedLanguage = reply.DetectedLanguage,
                languageProbability = reply.LanguageProbability, audioDurationMs = reply.AudioDurationMilliseconds,
                elapsedMs = reply.ElapsedMilliseconds, confidenceApprox = reply.Confidence, cpuThreads = _threads, beamSize = _beam, modelWasLoaded = true });
            await File.AppendAllTextAsync(Path.Combine(directory, "stt-diagnostics.jsonl"), diagnostic + Environment.NewLine, cancellationToken);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return reply;
    }

    public async Task<byte[]> SynthesizeAsync(string text, string language, IProgress<LocalVoiceProgress>? progress, string mode, CancellationToken cancellationToken)
    {
        if (!IsReady) throw new InvalidOperationException("Direct speech runtime not ready.");
        var directory = Path.Combine(Path.GetTempPath(), "race-speech-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var timer = Stopwatch.StartNew();
            var raw = Path.Combine(directory, "voice.wav");
            var output = Path.Combine(directory, "radio.wav");
            progress?.Report(new(35, "TTS synthesis", 0));
            text = SpeechTextPreparation.Prepare(ChineseRadioText.Format(text, language), language, _melo);
            await _speech!.CallAsync("synthesize", new { text, output_path = raw, language }, cancellationToken, 30);
            ValidateWave(raw);
            progress?.Report(new(70, "TTS complete", timer.Elapsed.TotalMilliseconds));
            timer.Restart();
            progress?.Report(new(75, "Radio FX", 0));
            await _speech.CallAsync("fx", new { input_path = raw, output_path = output, mode }, cancellationToken, 15);
            ValidateWave(output);
            var audio = await File.ReadAllBytesAsync(output, cancellationToken);
            progress?.Report(new(90, "Radio FX complete", timer.Elapsed.TotalMilliseconds));
            return audio;
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void ValidateWave(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is < 44 or > 16 * 1024 * 1024) throw new InvalidDataException("Invalid WAV size.");
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[12];
        input.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8)) throw new InvalidDataException("Invalid WAV header.");
    }

    private static double WaveDuration(string path)
    {
        ValidateWave(path);
        using var input = new BinaryReader(File.OpenRead(path));
        input.BaseStream.Position = 12;
        uint rate = 0;
        while (input.BaseStream.Position + 8 <= input.BaseStream.Length)
        {
            var name = Encoding.ASCII.GetString(input.ReadBytes(4));
            var size = input.ReadUInt32();
            var end = input.BaseStream.Position + size;
            if (end > input.BaseStream.Length) throw new InvalidDataException("Truncated WAV.");
            if (name == "fmt " && size >= 16) { input.ReadBytes(8); rate = input.ReadUInt32(); }
            if (name == "data" && rate > 0) return 1000.0 * size / rate;
            input.BaseStream.Position = end + (size & 1);
        }
        return 0;
    }

    private static double? OptionalNumber(JsonElement info, string key) => info.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
    private static string NormalizeTyreHomophones(string text)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(text, "每圈|圈速|快|慢|差|换胎|換胎|輪胎|轮胎|tyres?|tires?", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return text;
        foreach (var mistaken in new[] { "語態", "语态", "與胎", "与胎" }) text = text.Replace(mistaken, "雨胎", StringComparison.Ordinal);
        foreach (var mistaken in new[] { "乾態", "干态", "乾苔", "干苔" }) text = text.Replace(mistaken, "乾胎", StringComparison.Ordinal);
        return text;
    }
    private static string InitialPrompt(string language) => language == "en"
        ? "iRacing race engineer radio. P1, P2, P3, car number, class leader, car ahead, car behind, front gap, pace, lap time, top speed, maximum speed, delta, fuel, pit, pit window, box, tyres, wet tyres, slicks, traffic, repairs, push, save fuel. headwind, tailwind, crosswind, wind direction, which corners, faster through the corner, attack, defend."
        : "iRacing 賽車工程師無線電。P1、P2、P3、車號、組別第一、頭車、前車、後車、差距、圈速、配速、油量、省油、進站、維修、輪胎、乾胎、雨胎、雨勢、風向、逆風、順風、側風、賽道、交通、最高尾速、極速、push、pace、fuel、gap、pit、box、headwind、tailwind、crosswind、哪些彎、哪個彎、進攻、防守。";

    public void Dispose()
    {
        _semantic?.Dispose(); _semantic = null;
        _stt?.Dispose(); _stt = null;
        _speech?.Dispose(); _speech = null;
    }
}
