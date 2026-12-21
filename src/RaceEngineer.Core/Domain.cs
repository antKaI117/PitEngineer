namespace RaceEngineer.Core;

public enum EngineerIntent
{
    Unknown = 0,
    FuelStatus = 1,
    // Value 2 was the retired fuel-strategy contract. Keep the gap so old numeric provider responses are rejected.
    PaceTarget = 3,
    LapDelta = 4,
    CarAhead = 5,
    CarBehind = 6,
    ClassPosition = 7,
    PitWindow = 8,
    BoxNow = 9,
    Weather = 10,
    TrackState = 11,
    Damage = 12,
    Repairs = 13,
    TyreRecommendation = 14,
    TyrePaceComparison = 15,
    TyreSwitchPace = 16,
    ClassFieldQuery = 17,
    DrivingImprovement = 18,
    EngineerIdentity = 19,
    Repeat = 20,
    Cancel = 21,
    SituationReport = 22,
    Wind = 23,
    CornersAhead = 24,
    CornersBehind = 25,
    RelativePaceAhead = 26,
    RelativePaceBehind = 27,
    CanFinish = 28,
    CanStayOut = 29,
    // Retired: defensive decisions belong to the driver. Keep the numeric gap so old provider responses are rejected safely.
    ShouldDefend = 30,
    ShouldPit = 31,
    RefuelAmount = 32,
    SessionRemaining = 33,
    StintStatus = 34,
    SessionStatus = 35,
    PersonalSectorTrend = 36,
    SessionDebrief = 37,
    BrakeBias = 38,
    RearWing = 39,
    TopSpeed = 40,
    DriverFeedback = 41,
    IncidentStatus = 42
}

public sealed record SemanticIntentCandidate(EngineerIntent Intent, double Score);

public enum PaceMode { Push, Race, Save }

// Values mirror the iRacing SDK irsdk_TrackWetness enum.
public enum TrackWetnessState
{
    Unknown = 0,
    Dry = 1,
    MostlyDry = 2,
    VeryLightlyWet = 3,
    LightlyWet = 4,
    ModeratelyWet = 5,
    VeryWet = 6,
    ExtremelyWet = 7
}

public sealed record OpponentSnapshot(
    int CarIndex, int Position, int ClassPosition, int Lap, double LapDistance,
    double? GapSeconds, double? LastLapSeconds, bool OnPitRoad, string ClassName = "Unknown",
    int? ClassId = null, string? CarNumber = null, string? DriverName = null,
    int LapDifference = 0, double RelativeProgress = 0,
    int? TireCompoundId = null, string? TireCompoundType = null,
    int? TrackSurface = null,
    int? DriverUserId = null, int? TeamId = null, string? TeamName = null,
    string? GapSource = null, int? FastRepairsUsed = null);

public sealed record WeatherSnapshot(
    double? AirTemperatureC, double? TrackTemperatureC, double? Precipitation,
    TrackWetnessState? TrackWetness, bool? DeclaredWet, double? WindSpeedMs,
    double? WindDirectionRad = null);

public sealed record RepairSnapshot(bool? RequiredNeeded, bool? OptionalNeeded, double? RemainingSeconds,
    double? OptionalRemainingSeconds = null);

public sealed record RaceSnapshot
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public TimeSpan DataAge { get; init; } = TimeSpan.Zero;
    public bool IsConnected { get; init; }
    public bool IsSimulated { get; init; }
    public bool IsReplay { get; init; }
    public string SessionName { get; init; } = "Unknown";
    public string SessionType { get; init; } = "Unknown";
    public string SessionPhase { get; init; } = "Unknown";
    public string TrackName { get; init; } = "Unknown";
    public string TrackCode { get; init; } = "Unknown";
    public string TrackConfigName { get; init; } = "";
    public double? TrackLengthMeters { get; init; }
    public int? SessionId { get; init; }
    public int? SubSessionId { get; init; }
    public int? PlayerClassId { get; init; }
    public string PlayerClassName { get; init; } = "Unknown";
    public string PlayerCarName { get; init; } = "Unknown";
    public int? ActiveDriverUserId { get; init; }
    public string ActiveDriverName { get; init; } = "Unknown";
    public int? PlayerTeamId { get; init; }
    public string PlayerTeamName { get; init; } = "";
    public IReadOnlyList<double> SectorStartPercentages { get; init; } = [];
    public int? SessionTotalLaps { get; init; }
    public double? SessionTotalTimeSeconds { get; init; }
    public double? SessionTimeSeconds { get; init; }
    public double? SessionTimeRemainingSeconds { get; init; }
    public int? LapsRemaining { get; init; }
    public int PlayerCarIndex { get; init; }
    public int Lap { get; init; }
    public double LapDistance { get; init; }
    public double? SpeedMs { get; init; }
    public double? Brake { get; init; }
    public bool? BrakeAbsActive { get; init; }
    public VehicleSettingsSnapshot VehicleSettings { get; init; } = new();
    public int? TrackSurface { get; init; }
    public int? PlayerIncidentCount { get; init; }
    public int? TeamIncidentCount { get; init; }
    public int? IncidentLimit { get; init; }
    public double? YawNorthRad { get; init; }
    public double? FuelLiters { get; init; }
    public double? FuelPercent { get; init; }
    public double? FuelUsePerHour { get; init; }
    public double? LastLapSeconds { get; init; }
    public double? BestLapSeconds { get; init; }
    public int? CurrentTireCompoundId { get; init; }
    public int? PitTireCompoundId { get; init; }
    public string? CurrentTireCompoundType { get; init; }
    public string? PitTireCompoundType { get; init; }
    public IReadOnlyDictionary<int, string> AvailableTireCompounds { get; init; } = new Dictionary<int, string>();
    public int? FastRepairsUsed { get; init; }
    public bool OnPitRoad { get; init; }
    public int SessionFlags { get; init; }
    public int? OverallPosition { get; init; }
    public int? ClassPosition { get; init; }
    public IReadOnlyList<OpponentSnapshot> Opponents { get; init; } = [];
    public WeatherSnapshot Weather { get; init; } = new(null, null, null, null, null, null);
    public RepairSnapshot Repairs { get; init; } = new(null, null, null);
    public string RawSessionInfo { get; init; } = "";
}

public sealed record Evidence(string Name, string Value, string? Unit = null);

public sealed record ToolResult(
    string ToolName,
    IReadOnlyDictionary<string, object?> Fields,
    IReadOnlyList<Evidence> Evidence,
    DateTimeOffset Timestamp,
    double Confidence,
    IReadOnlyList<string> Warnings,
    string? FollowUp = null);

public sealed record IntentDecision(EngineerIntent Intent, PaceMode? PaceMode, double Confidence, string Source)
{
    public int? RequestedCornerNumber { get; init; }
    public IReadOnlyList<SemanticIntentCandidate> SemanticCandidates { get; init; } = [];
}

public sealed record EngineerReply(
    string Question, string Answer, IntentDecision Decision, ToolResult ToolResult,
    TimeSpan TotalLatency, bool UsedCloudModel)
{
    public string? ModelFailure { get; init; }
}

public sealed class EngineerSettings
{
    public string Provider { get; set; } = "Local";
    public string BaseUrl { get; set; } = "http://localhost:11434/v1";
    public string Model { get; set; } = "qwen3:4b";
    public string ApiKey { get; set; } = "";
    public bool UseModelForWording { get; set; }
    public string Language { get; set; } = "zh-CN";
    public string SttLanguage { get; set; } = "auto";
    public string VoiceLanguage { get; set; } = "en";
    public int PttVirtualKey { get; set; } = 0x78; // F9
    public int ReportVirtualKey { get; set; } = 0x79; // F10
    public string TranscriptionBaseUrl { get; set; } = "";
    public string TranscriptionModel { get; set; } = "whisper-1";
    public string TranscriptionApiKey { get; set; } = "";
    public bool UseLocalVoiceRuntime { get; set; }
    // Persisted onboarding version, not a model/provider contract version.
    public int PackagedVoiceDefaultsVersion { get; set; }
    public string LocalVoiceRuntimePath { get; set; } = "";
    public string LocalSttEngine { get; set; } = "";
    public string LocalWhisperModel { get; set; } = "small";
    public int LocalWhisperBeamSize { get; set; } = 1;
    public string LocalPiperExecutable { get; set; } = "piper";
    public string LocalPiperChineseModel { get; set; } = "";
    public string LocalChineseTtsEngine { get; set; } = "piper";
    public string LocalMeloPython { get; set; } = "";
    public string LocalMeloSource { get; set; } = "";
    public string LocalMeloData { get; set; } = "";
    public string LocalPiperEnglishModel { get; set; } = "";
    public string LocalKokoroModel { get; set; } = "";
    public string LocalKokoroVoice { get; set; } = "";
    public string LocalKokoroTokenizer { get; set; } = "";
    public string LocalFfmpegExecutable { get; set; } = "ffmpeg";
    public bool EnablePreAudio { get; set; } = true;
    public bool EnableAutomaticReports { get; set; } = true;
    public bool UseCornerTurnNumbers { get; set; }
    public bool EnableSubtitleOverlay { get; set; } = true;
    public double? SubtitleOverlayLeft { get; set; }
    public double? SubtitleOverlayTop { get; set; }
    public double? SubtitleOverlayWidth { get; set; }
    public double SubtitleOverlayScale { get; set; } = 1;
    public bool EnablePitCommands { get; set; }
    public int PreAudioDelayMilliseconds { get; set; } = 300;
    public string PreAudioOkPath { get; set; } = "";
    public string PreAudioCheckingPath { get; set; } = "";
    public string PreAudioCopyPath { get; set; } = "";
    public bool PreferIntelEfficiencyCores { get; set; }
    public bool UseVoiceServer { get; set; }
    public string VoiceServerBaseUrl { get; set; } = "http://127.0.0.1:8765";
    public bool AllowInsecureRemoteVoiceServer { get; set; }
    public string VoiceServerToken { get; set; } = "";
}

public sealed record CpuSetDescriptor(
    uint Id,
    ushort Group,
    byte LogicalProcessorIndex,
    byte EfficiencyClass,
    bool Allocated,
    bool AllocatedToTargetProcess);

public static class FuelTelemetry
{
    /// <summary>
    /// iRacing zeroes FuelLevel, FuelLevelPct, and FuelUsePerHour while another teammate drives
    /// or during spectator/replay playback before entering the car. Treat that all-zero moving
    /// signature as unavailable unless positive fuel was already observed in the current run.
    /// </summary>
    public static double? EffectiveFuelLiters(RaceSnapshot snapshot, bool observedPositiveFuel = false)
    {
        if (snapshot.FuelLiters is not double liters || !double.IsFinite(liters) || liters < 0)
            return null;
        if (liters == 0 && !observedPositiveFuel &&
            snapshot.FuelPercent is 0 && snapshot.FuelUsePerHour is 0 &&
            snapshot.SpeedMs is > 5)
            return null;
        return liters;
    }
}

public static class EfficiencyCoreSelector
{
    public static int RecommendedUnrestrictedThreadCount(int logicalProcessorCount) =>
        Math.Clamp(Math.Max(1, logicalProcessorCount), 1, 64);

    public static IReadOnlyList<CpuSetDescriptor> Select(
        IReadOnlyList<CpuSetDescriptor> cpuSets,
        bool isIntelProcessor)
    {
        if (!isIntelProcessor || cpuSets.Count == 0) return [];
        var usable = cpuSets.Where(set => !set.Allocated || set.AllocatedToTargetProcess).ToArray();
        if (usable.Length == 0 || usable.Select(set => set.EfficiencyClass).Distinct().Count() < 2) return [];
        var efficientClass = usable.Min(set => set.EfficiencyClass);
        return usable.Where(set => set.EfficiencyClass == efficientClass).ToArray();
    }
}
