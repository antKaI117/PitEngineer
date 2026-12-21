using System.IO.MemoryMappedFiles;
using System.Text;
using RaceEngineer.Core;

internal static class SdkPreferredFieldsTests
{
    private sealed record Field(string Name, int Type, double Value, int Count = 1);

    public static async Task RunAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var preferred = await Read(new("SessionLapsRemainEx", 2, 12), new("SessionLapsRemain", 2, 73),
            new("TrackTempCrew", 4, 31.5), new("TrackTemp", 4, 99));
        Check(preferred.LapsRemaining == 12 && preferred.Weather.TrackTemperatureC == 31.5,
            "New SDK fields did not override conflicting legacy values.");
        var engine = new StrategyEngine();
        var remaining = engine.Execute(new(EngineerIntent.SessionRemaining, null, 1, "fixture"), preferred);
        var weather = engine.Execute(new(EngineerIntent.Weather, null, 1, "fixture"), preferred);
        Check(Convert.ToInt32(remaining.Fields["session_laps_remaining"]) == 12 &&
            Convert.ToDouble(weather.Fields["track_temp_c"]) == 31.5,
            "Preferred fields did not reach the local answer tools.");

        var legacy = await Read(new("SessionLapsRemain", 2, 73), new("TrackTemp", 4, 28));
        Check(legacy.LapsRemaining == 73 && legacy.Weather.TrackTemperatureC == 28, "Legacy-only SDK compatibility failed.");
        var modern = await Read(new("SessionLapsRemainEx", 2, 10), new("TrackTempCrew", 4, 30));
        Check(modern.LapsRemaining == 10 && modern.Weather.TrackTemperatureC == 30, "Modern-only SDK fields failed.");
        var zero = await Read(new("SessionLapsRemainEx", 2, 0), new("SessionLapsRemain", 2, 73),
            new("TrackTempCrew", 4, 0), new("TrackTemp", 4, 99));
        Check(zero.LapsRemaining == 0 && zero.Weather.TrackTemperatureC == 0, "Valid zero values were replaced.");
        var missing = await Read();
        Check(missing.LapsRemaining is null && missing.Weather.TrackTemperatureC is null, "Missing fields became zero.");
        foreach (var invalid in new[] { -1d, 32767d, int.MaxValue })
        {
            var sample = await Read(new("SessionLapsRemainEx", 2, invalid), new("SessionLapsRemain", 2, 73));
            Check(sample.LapsRemaining is null, "Invalid/unlimited new lap count fell back to legacy or became a number.");
        }
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var sample = await Read(new("TrackTempCrew", 4, invalid), new("TrackTemp", 4, 99));
            Check(sample.Weather.TrackTemperatureC is null, "Invalid new temperature fell back to legacy or remained speakable.");
        }
        var wrongTypes = await Read(new("SessionLapsRemainEx", 4, 12.5), new("SessionLapsRemain", 2, 73),
            new("TrackTempCrew", 2, 31), new("TrackTemp", 4, 99));
        Check(wrongTypes.LapsRemaining is null && wrongTypes.Weather.TrackTemperatureC is null, "Wrong SDK types were accepted.");
        var arrays = await Read(new("SessionLapsRemainEx", 2, 12, 2), new("SessionLapsRemain", 2, 73),
            new("TrackTempCrew", 4, 31, 2), new("TrackTemp", 4, 99));
        Check(arrays.LapsRemaining is null && arrays.Weather.TrackTemperatureC is null, "Array-valued fields were accepted as scalars.");
        var invalidLegacy = await Read(new("SessionLapsRemain", 2, 32767), new("TrackTemp", 4, double.NaN));
        Check(invalidLegacy.LapsRemaining is null && invalidLegacy.Weather.TrackTemperatureC is null, "Invalid legacy values accepted.");
    }

    private static async Task<RaceSnapshot> Read(params Field[] fields)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var name = "Local\\RaceEngineerPreferredSdk" + Guid.NewGuid().ToString("N");
        using var map = MemoryMappedFile.CreateNew(name, 16384);
        using var view = map.CreateViewAccessor();
        view.Write(0, 2); view.Write(4, 1); view.Write(12, 1);
        view.Write(24, fields.Length); view.Write(28, 112); view.Write(32, 1); view.Write(36, 512);
        view.Write(48, 10); view.Write(52, 8192);
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var header = 112 + i * 144;
            var offset = i * 16;
            view.Write(header, field.Type); view.Write(header + 4, offset); view.Write(header + 8, field.Count);
            var bytes = Encoding.ASCII.GetBytes(field.Name);
            view.WriteArray(header + 16, bytes, 0, bytes.Length);
            if (field.Type == 2) view.Write(8192 + offset, (int)field.Value);
            else if (field.Type == 4) view.Write(8192 + offset, (float)field.Value);
            else view.Write(8192 + offset, field.Value);
        }
        await using var source = new IracingSharedMemorySource(name);
        var first = await source.ReadAsync() ?? throw new Exception("SDK fixture unavailable.");
        var unchanged = await source.ReadAsync() ?? throw new Exception("Unchanged SDK tick lost.");
        Check(first.Timestamp == unchanged.Timestamp, "Unchanged tick refreshed freshness.");
        view.Write(4, 0);
        Check(await source.ReadAsync() is null, "Disconnected SDK fixture produced facts.");
        view.Write(4, 1); view.Write(48, 11);
        var reconnected = await source.ReadAsync() ?? throw new Exception("SDK reconnect failed.");
        Check(first.LapsRemaining == reconnected.LapsRemaining &&
            first.Weather.TrackTemperatureC == reconnected.Weather.TrackTemperatureC, "Field selection changed after reconnect.");
        return reconnected;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
