using System.Globalization;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

public sealed record VehicleSettingsSnapshot
{
    public double? BrakeBiasPercent { get; init; }
    public string? BrakeBiasSource { get; init; }
    public double? RearWingValue { get; init; }
    public string? RearWingUnit { get; init; }
    public string? RearWingSource { get; init; }
}

/// <summary>Read-only settings. A wing slot is never converted into an angle.</summary>
public static class VehicleSettingsReader
{
    public static bool IsBrakeBiasQuestion(string text) => new[]
    {
        "brake bias", "brake balance", "brakebias", "bbal", "煞車比", "煞车比", "刹车比", "剎車比",
        "煞車偏比", "刹车偏比", "剎車偏比", "煞車平衡", "刹车平衡", "剎車平衡", "制動偏比", "制动偏比"
    }.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));

    public static bool IsRearWingQuestion(string text) => new[]
    {
        "rear wing", "rearwing", "wing angle", "wing setting", "尾翼", "後翼", "后翼"
    }.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));

    public static VehicleSettingsSnapshot ParseSetup(string yaml)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parents = new List<(int Indent, string Key)>();
        var inSetup = false;
        foreach (var raw in yaml.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var line = raw.Trim();
            if (line.StartsWith('#')) continue;
            var indent = raw.TakeWhile(char.IsWhiteSpace).Count();
            if (indent == 0)
            {
                inSetup = line.Equals("CarSetup:", StringComparison.OrdinalIgnoreCase);
                parents.Clear();
                continue;
            }
            if (!inSetup || line.StartsWith('-')) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            while (parents.Count > 0 && parents[^1].Indent >= indent) parents.RemoveAt(parents.Count - 1);
            var key = line[..colon].Trim();
            var scalar = line[(colon + 1)..].Trim();
            if (scalar.Length == 0) { parents.Add((indent, key)); continue; }
            values[string.Join('.', parents.Select(parent => parent.Key).Append(key))] = scalar.Trim('"', '\'');
        }

        double? bias = null;
        foreach (var path in new[] { "Chassis.InCarDials.BrakePressureBias", "Chassis.InCarDials.BrakeBias",
                     "Chassis.Front.BrakeBias", "Chassis.Front.FrontBrakeBias", "Chassis.Front.BrakePressureBias" })
        {
            if (!values.TryGetValue(path, out var raw)) continue;
            var parsed = ParseScalar(raw);
            if (parsed.Unit == "%" && ValidBias(parsed.Value)) { bias = parsed.Value; break; }
        }
        double? wing = null;
        string? wingUnit = null;
        // Exclude AeroBalanceCalc: its wing input can differ from the installed setting.
        foreach (var path in new[] { "Chassis.Rear.RearWingAngle", "Chassis.Rear.WingAngle",
                     "Chassis.Rear.RearWingSetting", "Chassis.Rear.WingSetting",
                     "TiresAero.Aero.RearWingAngle", "TiresAero.Aero.RearWingSetting" })
        {
            if (!values.TryGetValue(path, out var raw)) continue;
            var parsed = ParseScalar(raw);
            if (parsed.Value is not double value || !double.IsFinite(value)) continue;
            var degrees = parsed.Unit is "deg" or "degree" or "degrees" or "°";
            var setting = parsed.Unit is "" or "click" or "clicks" or "setting";
            if (!degrees && !setting) continue;
            wing = value;
            wingUnit = degrees ? "degrees" : "setting";
            break;
        }
        return new()
        {
            BrakeBiasPercent = bias,
            BrakeBiasSource = bias is null ? null : "setup",
            RearWingValue = wing,
            RearWingUnit = wingUnit,
            RearWingSource = wing is null ? null : "setup"
        };
    }

    public static VehicleSettingsSnapshot WithLiveValues(VehicleSettingsSnapshot setup, double? bias, double? wing)
    {
        var result = setup;
        if (bias is not null)
            result = result with { BrakeBiasPercent = ValidBias(bias) ? bias : null, BrakeBiasSource = "live_dcBrakeBias" };
        if (wing is not null)
            result = result with
            {
                RearWingValue = double.IsFinite(wing.Value) && wing >= 0 ? wing : null,
                RearWingUnit = "setting", RearWingSource = "live_dcWingRear"
            };
        return result;
    }

    public static ToolResult Analyze(RaceSnapshot snapshot, EngineerIntent intent)
    {
        var fresh = snapshot.IsConnected && snapshot.DataAge <= TimeSpan.FromMilliseconds(500);
        var settings = snapshot.VehicleSettings;
        var bias = intent == EngineerIntent.BrakeBias;
        var fields = new Dictionary<string, object?>();
        var available = false;
        if (bias)
        {
            var value = fresh && ValidBias(settings.BrakeBiasPercent) ? settings.BrakeBiasPercent : null;
            fields["brake_bias_percent"] = value is double number ? Math.Round(number, 1) : null;
            fields["value_source"] = value is null ? null : settings.BrakeBiasSource;
            available = value is not null;
        }
        else
        {
            var value = fresh && settings.RearWingValue is double number && double.IsFinite(number)
                && settings.RearWingUnit is "degrees" or "setting" ? settings.RearWingValue : null;
            fields["rear_wing_degrees"] = settings.RearWingUnit == "degrees" ? value : null;
            fields["rear_wing_setting"] = settings.RearWingUnit == "setting" ? value : null;
            fields["value_source"] = value is null ? null : settings.RearWingSource;
            available = value is not null;
        }
        fields["read_only"] = true;
        return new(bias ? "get_brake_bias" : "get_rear_wing", fields, [], snapshot.Timestamp,
            available ? .95 : .2, available ? [] : [fresh ? "Requested vehicle setting is unavailable." : "Telemetry is disconnected or stale."]);
    }

    public static string Format(AiToolResult result, string language)
    {
        if (result.ToolName == "get_vehicle_settings")
            return Format(Component(result, true), language) + " " + Format(Component(result, false), language);
        var english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var setup = result.Fields.TryGetValue("value_source", out var source) && source?.ToString() == "setup";
        double? Number(string name) => result.Fields.TryGetValue(name, out var value) && value is not null
            ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null;
        if (result.ToolName == "get_brake_bias")
        {
            if (Number("brake_bias_percent") is not double bias)
                return english ? "Brake bias is currently unavailable." : "目前無法取得煞車偏比。";
            var display = bias.ToString("0.0", CultureInfo.InvariantCulture);
            return english ? $"{(setup ? "Setup brake bias" : "Current brake bias")} is {display}%."
                : $"{(setup ? "設定檔中的" : "目前")}煞車偏比是 {display}%。";
        }
        if (Number("rear_wing_degrees") is double degrees)
            return english ? $"Setup rear wing angle is {degrees.ToString("0.###", CultureInfo.InvariantCulture)} degrees."
                : $"設定檔中的尾翼角度是 {degrees.ToString("0.###", CultureInfo.InvariantCulture)} 度。";
        if (Number("rear_wing_setting") is double setting)
            return english ? $"{(setup ? "Setup" : "Current")} rear wing setting is {setting.ToString("0.###", CultureInfo.InvariantCulture)}; angle is unavailable."
                : $"{(setup ? "設定檔中的" : "目前")}尾翼設定是 {setting.ToString("0.###", CultureInfo.InvariantCulture)}，未提供角度。";
        return english ? "Rear wing setting is currently unavailable." : "目前無法取得尾翼設定。";
    }

    private static bool ValidBias(double? value) => value is > 0 and < 100 && double.IsFinite(value.Value);
    public static ToolResult AnalyzeBoth(RaceSnapshot snapshot)
    {
        var bias = Analyze(snapshot, EngineerIntent.BrakeBias);
        var wing = Analyze(snapshot, EngineerIntent.RearWing);
        var fields = new Dictionary<string, object?>(bias.Fields);
        foreach (var pair in wing.Fields) fields[pair.Key] = pair.Value;
        fields.Remove("value_source");
        fields["brake_bias_source"] = bias.Fields["value_source"];
        fields["rear_wing_source"] = wing.Fields["value_source"];
        return new("get_vehicle_settings", fields, [], snapshot.Timestamp, Math.Min(bias.Confidence, wing.Confidence),
            bias.Warnings.Concat(wing.Warnings).Distinct().ToArray());
    }

    private static AiToolResult Component(AiToolResult combined, bool bias)
    {
        var fields = combined.Fields.Where(pair => bias ? pair.Key.StartsWith("brake_bias", StringComparison.Ordinal)
            : pair.Key.StartsWith("rear_wing", StringComparison.Ordinal)).ToDictionary(pair => pair.Key, pair => pair.Value);
        fields["value_source"] = combined.Fields.GetValueOrDefault(bias ? "brake_bias_source" : "rear_wing_source");
        return new(bias ? "get_brake_bias" : "get_rear_wing", fields, combined.Confidence, combined.Warnings);
    }

    public static bool IsAnswerConsistent(string answer, ToolResult result)
    {
        if (result.ToolName == "get_vehicle_settings")
        {
            var ai = AiRequestFactory.ToAiToolResult(result);
            return new[] { Component(ai, true), Component(ai, false) }.All(tool => IsAnswerConsistent(answer,
                new(tool.ToolName, tool.Fields, [], result.Timestamp, tool.Confidence, tool.Warnings)));
        }
        var hasValue = result.Fields.Any(pair => pair.Key is "brake_bias_percent" or "rear_wing_degrees" or "rear_wing_setting"
            && pair.Value is not null);
        if (!hasValue)
            return new[] { "unavailable", "unknown", "cannot", "can't", "not available", "無法", "无法", "未知", "未提供", "沒有資料", "没有数据" }
                .Any(word => answer.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (result.Fields.GetValueOrDefault("value_source") as string == "setup" &&
            !Regex.IsMatch(answer, @"setup|configured|garage|設定檔|设定档|設定的|设定的|載入的設定|载入的设定|車庫|车库", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;
        if (result.Fields.GetValueOrDefault("rear_wing_setting") is not null &&
            Regex.IsMatch(answer, @"\d+(?:\.\d+)?\s*(?:degrees?|deg\b|°|度)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;
        string NumericPattern(string field, string format) => @"(?<![\d.])" +
            Regex.Escape(Convert.ToDouble(result.Fields[field], CultureInfo.InvariantCulture).ToString(format, CultureInfo.InvariantCulture)) + @"(?![\d.])";
        if (result.Fields.GetValueOrDefault("brake_bias_percent") is not null)
            return Regex.IsMatch(answer, NumericPattern("brake_bias_percent", "0.0") + @"\s*(?:%|％|percent|百分比)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                Regex.IsMatch(answer, @"百分之\s*" + NumericPattern("brake_bias_percent", "0.0"), RegexOptions.CultureInvariant);
        if (result.Fields.GetValueOrDefault("rear_wing_degrees") is not null)
            return Regex.IsMatch(answer, NumericPattern("rear_wing_degrees", "0.###") + @"\s*(?:degrees?|deg\b|°|度)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Regex.IsMatch(answer, NumericPattern("rear_wing_setting", "0.###"), RegexOptions.CultureInvariant);
    }
    private static (double? Value, string Unit) ParseScalar(string text)
    {
        var match = Regex.Match(text, @"^\s*(?<value>[+-]?\d+(?:\.\d+)?)\s*(?<unit>%|°|[a-zA-Z]*)\s*$", RegexOptions.CultureInvariant);
        return match.Success && double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (value, match.Groups["unit"].Value.ToLowerInvariant()) : (null, "");
    }
}
