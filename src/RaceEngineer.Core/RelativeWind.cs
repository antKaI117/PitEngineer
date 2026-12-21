namespace RaceEngineer.Core;

public sealed record RelativeWindEstimate(
    string Direction,
    string Strength,
    double WindSpeedMs,
    double HeadwindComponentMs,
    double CrosswindFromRightComponentMs,
    double Confidence,
    int SampleCount);

/// <summary>
/// Converts iRacing's meteorological wind-from direction into wind relative to the car.
/// WindDir and YawNorth are both radians relative to north. Positive relative angles are
/// treated as wind arriving from the car's right side.
/// </summary>
public sealed class RelativeWindAnalyzer
{
    private const double MinimumMovingSpeedMs = 5;
    private const double HeadingResetRadians = 25 * Math.PI / 180;
    private const double SmoothingAlpha = .65;
    private double? _smoothedHeadwind;
    private double? _smoothedCrossFromRight;
    private double? _previousHeading;
    private int _sampleCount;
    private DateTimeOffset? _lastSnapshotTimestamp;
    private RelativeWindEstimate? _current;

    public RelativeWindEstimate? Observe(RaceSnapshot snapshot)
    {
        if (!snapshot.IsConnected || snapshot.DataAge > TimeSpan.FromMilliseconds(500) ||
            snapshot.SpeedMs is not >= MinimumMovingSpeedMs ||
            snapshot.YawNorthRad is not double heading ||
            snapshot.Weather.WindDirectionRad is not double windFrom ||
            snapshot.Weather.WindSpeedMs is not double speed || speed < 0)
        {
            Reset();
            return null;
        }

        if (_lastSnapshotTimestamp == snapshot.Timestamp) return _current;

        heading = Normalize(heading);
        windFrom = Normalize(windFrom);
        if (_previousHeading is double previous && Math.Abs(NormalizeSigned(heading - previous)) > HeadingResetRadians)
        {
            _smoothedHeadwind = null;
            _smoothedCrossFromRight = null;
            _sampleCount = 0;
        }

        var relative = NormalizeSigned(windFrom - heading);
        var headwind = speed * Math.Cos(relative);
        var crossFromRight = speed * Math.Sin(relative);
        _smoothedHeadwind = Smooth(_smoothedHeadwind, headwind);
        _smoothedCrossFromRight = Smooth(_smoothedCrossFromRight, crossFromRight);
        _previousHeading = heading;
        _sampleCount = Math.Min(8, _sampleCount + 1);

        var effectiveSpeed = Math.Sqrt(
            _smoothedHeadwind.Value * _smoothedHeadwind.Value +
            _smoothedCrossFromRight.Value * _smoothedCrossFromRight.Value);
        var direction = effectiveSpeed < .5
            ? "calm"
            : Math.Abs(_smoothedHeadwind.Value) >= Math.Abs(_smoothedCrossFromRight.Value)
                ? _smoothedHeadwind.Value >= 0 ? "headwind" : "tailwind"
                : _smoothedCrossFromRight.Value >= 0 ? "crosswind_from_right" : "crosswind_from_left";
        var strength = effectiveSpeed < 2.5 ? "weak" : effectiveSpeed < 6 ? "moderate" : "strong";
        var confidence = Math.Clamp(.55 + .1 * _sampleCount, 0, .95);
        _lastSnapshotTimestamp = snapshot.Timestamp;
        _current = new(direction, strength, speed, _smoothedHeadwind.Value,
            _smoothedCrossFromRight.Value, confidence, _sampleCount);
        return _current;
    }

    public void Reset()
    {
        _smoothedHeadwind = null;
        _smoothedCrossFromRight = null;
        _previousHeading = null;
        _sampleCount = 0;
        _lastSnapshotTimestamp = null;
        _current = null;
    }

    private static double Smooth(double? previous, double current) =>
        previous is null ? current : SmoothingAlpha * current + (1 - SmoothingAlpha) * previous.Value;

    private static double Normalize(double radians)
    {
        var value = radians % (2 * Math.PI);
        return value < 0 ? value + 2 * Math.PI : value;
    }

    private static double NormalizeSigned(double radians)
    {
        var value = Normalize(radians);
        return value > Math.PI ? value - 2 * Math.PI : value;
    }
}
