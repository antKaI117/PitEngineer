using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;

namespace RaceEngineer.Core;

public interface ITelemetrySource : IAsyncDisposable
{
    string Name { get; }
    bool IsConnected { get; }
    ValueTask<RaceSnapshot?> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed class SimulatedTelemetrySource : ITelemetrySource
{
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private int _lastLap;
    public string Name => "Simulation";
    public bool IsConnected => true;

    public ValueTask<RaceSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var elapsed = (DateTimeOffset.UtcNow - _started).TotalSeconds;
        var lap = 12 + (int)(elapsed / 96.0);
        var lapDistance = elapsed % 96.0 / 96.0;
        _lastLap = Math.Max(_lastLap, lap);
        var fuel = Math.Max(0, 42.0 - elapsed / 96.0 * 2.62);
        var aheadGap = Math.Max(0.6, 3.2 - elapsed * 0.003);
        var behindGap = Math.Max(0.6, 5.8 - elapsed * 0.002);
        var snapshot = new RaceSnapshot
        {
            IsConnected = true,
            IsSimulated = true,
            SessionName = "Endurance Race (Simulation)",
            SessionType = "Race",
            SessionPhase = "Racing",
            TrackName = "Simulation Circuit",
            TrackCode = "simulation",
            TrackLengthMeters = 5000,
            PlayerClassId = 1,
            PlayerClassName = "GT3",
            SessionTotalTimeSeconds = 7200,
            SessionTimeSeconds = elapsed,
            SessionTimeRemainingSeconds = Math.Max(0, 7200 - elapsed),
            LapsRemaining = 73,
            PlayerCarIndex = 0,
            Lap = lap,
            LapDistance = lapDistance,
            SpeedMs = 62 + 10 * Math.Sin(elapsed / 3),
            TrackSurface = 3,
            YawNorthRad = .35,
            FuelLiters = fuel,
            FuelPercent = fuel / 110,
            FuelUsePerHour = 98.0,
            LastLapSeconds = 96.28 + 0.18 * Math.Sin(lap),
            BestLapSeconds = 95.91,
            CurrentTireCompoundId = 0,
            PitTireCompoundId = 0,
            CurrentTireCompoundType = "Dry",
            PitTireCompoundType = "Dry",
            AvailableTireCompounds = new Dictionary<int, string> { [0] = "Dry", [1] = "Wet" },
            OverallPosition = 8,
            ClassPosition = 4,
            Opponents = BuildSimulatedField(lap, lapDistance, aheadGap, behindGap),
            Weather = new(24.1, 31.6, 0.02, TrackWetnessState.MostlyDry, true, 2.1, .35),
            Repairs = new(false, false, null)
        };
        return ValueTask.FromResult<RaceSnapshot?>(snapshot);
    }

    private static IReadOnlyList<OpponentSnapshot> BuildSimulatedField(
        int lap, double playerLapDistance, double nearestAheadGap, double nearestBehindGap)
    {
        var field = new List<OpponentSnapshot>(24);
        for (var classPosition = 1; classPosition <= 25; classPosition++)
        {
            if (classPosition == 4) continue; // The player is P4 in the simulated class.
            var gap = classPosition < 4
                ? nearestAheadGap + (3 - classPosition) * 2.4
                : -(nearestBehindGap + (classPosition - 5) * 2.4);
            var lastLap = classPosition switch
            {
                1 => 96.20,
                3 => 96.05,
                5 => 96.48,
                12 => 95.72,
                _ => 95.90 + classPosition * 7 % 13 * .09
            };
            var wetTyre = classPosition is 3 or 12;
            field.Add(new OpponentSnapshot(
                classPosition,
                classPosition,
                classPosition,
                lap,
                NormalizeLapDistance(playerLapDistance + gap / 96.0),
                gap,
                lastLap,
                classPosition == 18,
                "GT3",
                1,
                classPosition.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"Demo Driver {classPosition:00}",
                0,
                gap / 96.0,
                wetTyre ? 1 : 0,
                wetTyre ? "Wet" : "Dry"));
        }
        return field;
    }

    private static double NormalizeLapDistance(double value)
    {
        value %= 1;
        return value < 0 ? value + 1 : value;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

[SupportedOSPlatform("windows")]
public sealed class IracingSharedMemorySource : ITelemetrySource
{
    public const string MemoryMapName = "Local\\IRSDKMemMapFileName";
    private readonly string _memoryMapName;
    public IracingSharedMemorySource(string memoryMapName = MemoryMapName) => _memoryMapName = memoryMapName;
    private const int HeaderSize = 112;
    private const int VarHeaderSize = 144;
    private MemoryMappedFile? _map;
    private MemoryMappedViewAccessor? _view;
    private Dictionary<string, VarInfo> _vars = new(StringComparer.OrdinalIgnoreCase);
    private int _lastSessionInfoUpdate = -1;
    private string _sessionInfo = "";
    private ParsedSessionInfo _parsedSessionInfo = ParsedSessionInfo.Empty;
    private int _lastTelemetryTick = int.MinValue;
    private DateTimeOffset _lastTickTimestamp = DateTimeOffset.UtcNow;
    private volatile bool _isConnected;
    public string Name => "iRacing SDK Shared Memory";
    public bool IsConnected => _isConnected;

    public ValueTask<RaceSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!EnsureConnected()) return ValueTask.FromResult<RaceSnapshot?>(null);
        try
        {
            var status = ReadInt(4);
            if ((status & 1) == 0)
            {
                _isConnected = false;
                return ValueTask.FromResult<RaceSnapshot?>(null);
            }
            _isConnected = true;
            var sessionInfoUpdate = ReadInt(12);
            var sessionInfoLen = ReadInt(16);
            var sessionInfoOffset = ReadInt(20);
            var numVars = ReadInt(24);
            var varHeaderOffset = ReadInt(28);
            var numBuf = Math.Clamp(ReadInt(32), 1, 4);
            var bufLen = ReadInt(36);
            if (_vars.Count != numVars) LoadSchema(numVars, varHeaderOffset);
            if (sessionInfoUpdate != _lastSessionInfoUpdate && sessionInfoLen > 0)
            {
                _sessionInfo = ReadCString(sessionInfoOffset, sessionInfoLen);
                _parsedSessionInfo = SessionInfoParser.Parse(_sessionInfo);
                _lastSessionInfoUpdate = sessionInfoUpdate;
            }
            var bestTick = int.MinValue;
            var bufferOffset = 0;
            for (var i = 0; i < numBuf; i++)
            {
                var at = 48 + i * 16;
                var tick = ReadInt(at);
                if (tick > bestTick) { bestTick = tick; bufferOffset = ReadInt(at + 4); }
            }
            if (bufferOffset <= 0 || bufLen <= 0) return ValueTask.FromResult<RaceSnapshot?>(null);
            var before = bestTick;
            if (bestTick != _lastTelemetryTick)
            {
                _lastTelemetryTick = bestTick;
                _lastTickTimestamp = DateTimeOffset.UtcNow;
            }
            var snapshot = BuildSnapshot(bufferOffset);
            var after = ReadTickForBuffer(bufferOffset, numBuf);
            return ValueTask.FromResult<RaceSnapshot?>(before == after ? snapshot : null);
        }
        catch
        {
            Disconnect();
            return ValueTask.FromResult<RaceSnapshot?>(null);
        }
    }

    private bool EnsureConnected()
    {
        if (_view is not null) return true;
        try
        {
            _map = MemoryMappedFile.OpenExisting(_memoryMapName, MemoryMappedFileRights.Read);
            _view = _map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            var version = ReadInt(0);
            if (version <= 0 || version > 10) throw new InvalidDataException("Unexpected iRacing SDK version.");
            return true;
        }
        catch { Disconnect(); return false; }
    }

    private void LoadSchema(int count, int offset)
    {
        var next = new Dictionary<string, VarInfo>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            var at = offset + i * VarHeaderSize;
            var type = ReadInt(at);
            var dataOffset = ReadInt(at + 4);
            var itemCount = ReadInt(at + 8);
            var name = ReadFixedAscii(at + 16, 32);
            var unit = ReadFixedAscii(at + 112, 32);
            if (!string.IsNullOrWhiteSpace(name)) next[name] = new(type, dataOffset, itemCount, unit);
        }
        _vars = next;
    }

    private RaceSnapshot BuildSnapshot(int buffer)
    {
        var player = GetInt(buffer, "PlayerCarIdx") ?? 0;
        var est = GetFloatArray(buffer, "CarIdxEstTime");
        var f2Times = GetFloatArray(buffer, "CarIdxF2Time");
        var laps = GetIntArray(buffer, "CarIdxLap");
        var lapPct = GetFloatArray(buffer, "CarIdxLapDistPct");
        var positions = GetIntArray(buffer, "CarIdxPosition");
        var classPositions = GetIntArray(buffer, "CarIdxClassPosition");
        var lastLaps = GetFloatArray(buffer, "CarIdxLastLapTime");
        var pit = GetBoolArray(buffer, "CarIdxOnPitRoad");
        var tireCompounds = GetIntArray(buffer, "CarIdxTireCompound");
        var fastRepairsUsed = GetIntArray(buffer, "CarIdxFastRepairsUsed");
        var trackSurfaces = GetIntArray(buffer, "CarIdxTrackSurface");
        var opponents = new List<OpponentSnapshot>();
        var playerEst = At(est, player);
        var sessionNumber = GetInt(buffer, "SessionNum") ?? 0;
        var session = _parsedSessionInfo.Session(sessionNumber);
        var isRaceSession = string.Equals(session?.SessionType, "Race", StringComparison.OrdinalIgnoreCase);
        var playerF2Time = isRaceSession ? At(f2Times, player) : null;
        var playerLap = At(laps, player) ?? GetInt(buffer, "Lap") ?? 0;
        var playerLapDistance = At(lapPct, player) ?? GetFloat(buffer, "LapDistPct") ?? 0;
        var referenceLap = Positive(GetFloat(buffer, "LapLastLapTime")) ?? Positive(GetFloat(buffer, "LapBestLapTime"));
        var playerDriver = _parsedSessionInfo.Driver(player);
        var n = new[] { est?.Length ?? 0, laps?.Length ?? 0, lapPct?.Length ?? 0 }.Max();
        for (var i = 0; i < n; i++)
        {
            var driver = _parsedSessionInfo.Driver(i);
            if (i == player || driver is null || At(laps, i) is not int opponentLap || opponentLap < 0) continue;
            var opponentLapDistance = At(lapPct, i) ?? 0;
            var relation = OpponentGapCalculator.Calculate(playerLap, playerLapDistance, playerEst, opponentLap,
                opponentLapDistance, At(est, i), referenceLap, playerF2Time,
                isRaceSession ? At(f2Times, i) : null);
            var tireCompoundId = At(tireCompounds, i);
            opponents.Add(new(i, Positive(At(positions, i)) ?? 0, Positive(At(classPositions, i)) ?? 0,
                opponentLap, opponentLapDistance, relation.GapSeconds, Positive(At(lastLaps, i)), At(pit, i) ?? false,
                driver?.ClassName ?? "Unknown", driver?.ClassId, driver?.CarNumber, driver?.DriverName,
                relation.LapDifference, relation.RelativeProgress, tireCompoundId,
                tireCompoundId is int compoundId ? _parsedSessionInfo.TireCompound(compoundId)?.CompoundType : null,
                At(trackSurfaces, i), driver?.UserId, driver?.TeamId, driver?.TeamName, relation.GapSource,
                NonNegative(At(fastRepairsUsed, i))));
        }
        var currentTireCompoundId = GetInt(buffer, "PlayerTireCompound");
        var pitTireCompoundId = GetInt(buffer, "PitSvTireCompound");
        var rawFuelLiters = GetFloat(buffer, "FuelLevel");
        var rawFuelPercent = GetFloat(buffer, "FuelLevelPct");
        var rawFuelUsePerHour = GetFloat(buffer, "FuelUsePerHour");
        var hideSpectatorZeroFuel = GetBool(buffer, "IsOnTrack") == false &&
                                    rawFuelLiters == 0 && rawFuelPercent == 0 && rawFuelUsePerHour == 0;
        return new RaceSnapshot
        {
            Timestamp = _lastTickTimestamp,
            DataAge = DateTimeOffset.UtcNow - _lastTickTimestamp,
            IsConnected = true,
            SessionName = session?.SessionName ?? session?.SessionType ?? "iRacing Session",
            SessionType = session?.SessionType ?? "Unknown",
            SessionPhase = SessionPhase(GetInt(buffer, "SessionState")),
            TrackName = _parsedSessionInfo.TrackDisplayName,
            TrackCode = _parsedSessionInfo.TrackName,
            TrackConfigName = _parsedSessionInfo.TrackConfigName,
            TrackLengthMeters = _parsedSessionInfo.TrackLengthMeters,
            SessionId = _parsedSessionInfo.SessionId,
            SubSessionId = _parsedSessionInfo.SubSessionId,
            PlayerClassId = playerDriver?.ClassId,
            PlayerClassName = playerDriver?.ClassName ?? "Unknown",
            PlayerCarName = playerDriver?.CarName ?? "Unknown",
            ActiveDriverUserId = _parsedSessionInfo.ActiveDriverUserId ?? playerDriver?.UserId,
            ActiveDriverName = playerDriver?.DriverName ?? "Unknown",
            PlayerTeamId = playerDriver?.TeamId,
            PlayerTeamName = playerDriver?.TeamName ?? "",
            SectorStartPercentages = _parsedSessionInfo.SectorStartPercentages,
            SessionTotalLaps = session?.SessionLaps,
            SessionTotalTimeSeconds = session?.SessionTimeSeconds,
            SessionTimeSeconds = GetDouble(buffer, "SessionTime"),
            SessionTimeRemainingSeconds = GetDouble(buffer, "SessionTimeRemain"),
            LapsRemaining = GetRemainingLaps(buffer),
            PlayerCarIndex = player,
            Lap = playerLap,
            LapDistance = playerLapDistance,
            SpeedMs = GetFloat(buffer, "Speed"),
            Brake = GetFloat(buffer, "Brake"),
            BrakeAbsActive = GetBool(buffer, "BrakeABSactive"),
            VehicleSettings = VehicleSettingsReader.WithLiveValues(_parsedSessionInfo.VehicleSettings,
                GetFloat(buffer, "dcBrakeBias"), GetFloat(buffer, "dcWingRear")),
            TrackSurface = GetInt(buffer, "PlayerTrackSurface") ?? At(trackSurfaces, player),
            PlayerIncidentCount = NonNegative(GetInt(buffer, "PlayerCarMyIncidentCount")),
            TeamIncidentCount = NonNegative(GetInt(buffer, "PlayerCarTeamIncidentCount")),
            IncidentLimit = _parsedSessionInfo.IncidentLimit,
            YawNorthRad = GetFloat(buffer, "YawNorth"),
            FuelLiters = hideSpectatorZeroFuel ? null : rawFuelLiters,
            FuelPercent = hideSpectatorZeroFuel ? null : rawFuelPercent,
            FuelUsePerHour = hideSpectatorZeroFuel ? null : rawFuelUsePerHour,
            LastLapSeconds = Positive(GetFloat(buffer, "LapLastLapTime")),
            BestLapSeconds = Positive(GetFloat(buffer, "LapBestLapTime")),
            CurrentTireCompoundId = currentTireCompoundId,
            PitTireCompoundId = pitTireCompoundId,
            CurrentTireCompoundType = currentTireCompoundId is int currentCompound
                ? _parsedSessionInfo.TireCompound(currentCompound)?.CompoundType : null,
            PitTireCompoundType = pitTireCompoundId is int pitCompound
                ? _parsedSessionInfo.TireCompound(pitCompound)?.CompoundType : null,
            AvailableTireCompounds = _parsedSessionInfo.TireCompounds.ToDictionary(x => x.Key, x => x.Value.CompoundType),
            FastRepairsUsed = NonNegative(At(fastRepairsUsed, player)) ??
                              NonNegative(GetInt(buffer, "PlayerFastRepairsUsed")),
            OnPitRoad = GetBool(buffer, "OnPitRoad") ?? false,
            SessionFlags = GetInt(buffer, "SessionFlags") ?? 0,
            OverallPosition = Positive(At(positions, player)),
            ClassPosition = Positive(At(classPositions, player)),
            Opponents = opponents,
            Weather = new(GetFloat(buffer, "AirTemp"), GetTrackTemperature(buffer),
                GetFloat(buffer, "Precipitation"), GetTrackWetness(buffer),
                GetBool(buffer, "WeatherDeclaredWet"), GetFloat(buffer, "WindVel"),
                GetFloat(buffer, "WindDir")),
            Repairs = new(GetBool(buffer, "PitRepairNeeded"), GetBool(buffer, "PitOptRepairNeeded"),
                GetDouble(buffer, "PitRepairLeft"), GetDouble(buffer, "PitOptRepairLeft")),
            RawSessionInfo = _sessionInfo
        };
    }

    private static T? At<T>(T[]? values, int index) where T : struct => values is not null && index >= 0 && index < values.Length ? values[index] : null;
    private static int? Positive(int? value) => value is > 0 ? value : null;
    private static float? Positive(float? value) => value is > 0 ? value : null;
    private static int? NonNegative(int? value) => value is >= 0 ? value : null;
    private static int? NormalizeLapsRemaining(int? value) => value is >= 0 and < 32767 ? value : null;
    private int? GetRemainingLaps(int buffer)
    {
        // The legacy field is compatibility only, not a substitute for an
        // explicitly unknown/unlimited value in the improved SDK field.
        var name = _vars.ContainsKey("SessionLapsRemainEx") ? "SessionLapsRemainEx" : "SessionLapsRemain";
        return _vars.TryGetValue(name, out var variable) && variable.Type == 2 && variable.Count == 1
            ? NormalizeLapsRemaining(GetInt(buffer, name)) : null;
    }
    private double? GetTrackTemperature(int buffer)
    {
        var name = _vars.ContainsKey("TrackTempCrew") ? "TrackTempCrew" : "TrackTemp";
        return _vars.TryGetValue(name, out var variable) && variable.Type is 4 or 5 && variable.Count == 1 &&
            GetNumber(buffer, name) is double value && double.IsFinite(value) ? value : null;
    }
    private int ReadTickForBuffer(int offset, int numBuf)
    {
        for (var i = 0; i < numBuf; i++) if (ReadInt(48 + i * 16 + 4) == offset) return ReadInt(48 + i * 16);
        return int.MinValue;
    }
    private int ReadInt(long at) => _view!.ReadInt32(at);
    private string ReadFixedAscii(long at, int len) { var b = new byte[len]; _view!.ReadArray(at, b, 0, len); return Encoding.ASCII.GetString(b).TrimEnd('\0'); }
    private string ReadCString(long at, int len) { var b = new byte[len]; _view!.ReadArray(at, b, 0, len); var z = Array.IndexOf(b, (byte)0); return Encoding.UTF8.GetString(b, 0, z < 0 ? len : z); }
    private int? GetInt(int b, string n) => GetNumber(b, n) is double v ? (int)v : null;
    private float? GetFloat(int b, string n) => GetNumber(b, n) is double v ? (float)v : null;
    private double? GetDouble(int b, string n) => GetNumber(b, n);
    private bool? GetBool(int b, string n) => GetNumber(b, n) is double v ? v != 0 : null;
    private TrackWetnessState? GetTrackWetness(int buffer)
    {
        var raw = GetInt(buffer, "TrackWetness");
        return raw is >= (int)TrackWetnessState.Unknown and <= (int)TrackWetnessState.ExtremelyWet
            ? (TrackWetnessState)raw.Value
            : null;
    }
    private double? GetNumber(int b, string n)
    {
        if (!_vars.TryGetValue(n, out var v)) return null;
        var at = b + v.Offset;
        return v.Type switch { 0 => _view!.ReadByte(at), 1 => _view!.ReadByte(at) != 0 ? 1 : 0, 2 or 3 => ReadInt(at), 4 => _view!.ReadSingle(at), 5 => _view!.ReadDouble(at), _ => null };
    }
    private int[]? GetIntArray(int b, string n) => ReadArray(b, n, (at, _) => ReadInt(at), 4);
    private float[]? GetFloatArray(int b, string n) => ReadArray(b, n, (at, _) => _view!.ReadSingle(at), 4);
    private double[]? GetDoubleArray(int b, string n) => ReadArray(b, n, (at, _) => _view!.ReadDouble(at), 8);
    private bool[]? GetBoolArray(int b, string n) => ReadArray(b, n, (at, _) => _view!.ReadByte(at) != 0, 1);
    private T[]? ReadArray<T>(int b, string n, Func<long, int, T> read, int size)
    {
        if (!_vars.TryGetValue(n, out var v) || v.Count <= 0) return null;
        var result = new T[v.Count];
        for (var i = 0; i < result.Length; i++) result[i] = read(b + v.Offset + i * size, i);
        return result;
    }
    private static string SessionPhase(int? state) => state switch
    {
        1 => "GetInCar", 2 => "Warmup", 3 => "ParadeLaps", 4 => "Racing", 5 => "Checkered", 6 => "CoolDown", _ => "Unknown"
    };
    private void Disconnect()
    {
        _view?.Dispose(); _map?.Dispose(); _view = null; _map = null; _vars.Clear();
        _isConnected = false;
        _lastTelemetryTick = int.MinValue; _lastTickTimestamp = DateTimeOffset.UtcNow;
    }
    public ValueTask DisposeAsync() { Disconnect(); return ValueTask.CompletedTask; }
    private sealed record VarInfo(int Type, int Offset, int Count, string Unit);
}

public sealed class AutoTelemetrySource : ITelemetrySource
{
    private readonly ITelemetrySource _real;
    private readonly ITelemetrySource _simulation;
    private volatile bool _realSessionObserved;

    [SupportedOSPlatform("windows")]
    public AutoTelemetrySource()
        : this(new IracingSharedMemorySource(), new SimulatedTelemetrySource()) { }

    public AutoTelemetrySource(ITelemetrySource real, ITelemetrySource simulation)
    {
        _real = real;
        _simulation = simulation;
    }

    private volatile bool _simulationEnabled;
    public bool SimulationEnabled { get => _simulationEnabled; set => _simulationEnabled = value; }
    public bool CanUseSimulation => !_realSessionObserved && !_real.IsConnected;
    public string Name => _realSessionObserved || _real.IsConnected
        ? _real.Name
        : SimulationEnabled ? _simulation.Name : _real.Name;
    public bool IsConnected => _realSessionObserved || _real.IsConnected || (SimulationEnabled && _simulation.IsConnected);

    public async ValueTask<RaceSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var real = await _real.ReadAsync(cancellationToken);
        if (real is not null)
        {
            _realSessionObserved = true;
            return real;
        }

        // Simulation is only a startup/demo fallback. Once a real session has
        // produced data, a transient or inconsistent SDK read must surface as
        // missing/stale telemetry rather than silently substituting fake facts.
        if (!CanUseSimulation || !SimulationEnabled)
            return null;

        return await _simulation.ReadAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync() { await _real.DisposeAsync(); await _simulation.DisposeAsync(); }
}
