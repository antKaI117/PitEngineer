namespace RaceEngineer.Core;

public enum RequestKind { Query, Decision }
public enum TargetReference { None, CarAhead, CarBehind }

public sealed record DecisionDefinition(
    EngineerIntent Intent,
    IReadOnlyList<string> RequiredInputs,
    IReadOnlyList<string> OptionalInputs);

public sealed record RequestPlan(
    EngineerIntent Intent,
    PaceMode? PaceMode,
    RequestKind Kind,
    TargetReference Target,
    IReadOnlyList<string> RequiredInputs,
    IReadOnlyList<string> OptionalInputs,
    double Confidence,
    string Source,
    int? RequestedCornerNumber = null);

public static class DecisionDefinitionRegistry
{
    private static readonly IReadOnlyDictionary<EngineerIntent, DecisionDefinition> Definitions =
        new Dictionary<EngineerIntent, DecisionDefinition>
        {
            [EngineerIntent.CanFinish] = new(EngineerIntent.CanFinish,
                ["FuelLevel", "FuelPerLap", "RemainingLaps"],
                ["FuelMargin", "TrackState"]),
            [EngineerIntent.CanStayOut] = new(EngineerIntent.CanStayOut,
                ["GapBehind", "RelativePaceBehind", "FuelOneMoreLap"],
                ["OpponentPitState", "PositionRisk", "TrackState"]),
            [EngineerIntent.ShouldPit] = new(EngineerIntent.ShouldPit,
                ["FuelStatus", "RemainingLaps", "PitWindow", "PitLoss", "RejoinTraffic"],
                ["GapAhead", "GapBehind", "WeatherTrend", "OpponentPitState"])
        };

    public static DecisionDefinition? Find(EngineerIntent intent) =>
        Definitions.TryGetValue(intent, out var definition) ? definition : null;
}

public sealed class RequestPlanner
{
    public RequestPlan Plan(IntentDecision decision)
    {
        var definition = DecisionDefinitionRegistry.Find(decision.Intent);
        if (definition is not null)
            return new(decision.Intent, decision.PaceMode, RequestKind.Decision, Target(decision.Intent),
                definition.RequiredInputs, definition.OptionalInputs, decision.Confidence, decision.Source,
                decision.RequestedCornerNumber);

        return new(decision.Intent, decision.PaceMode, RequestKind.Query, Target(decision.Intent), [], [],
            decision.Confidence, decision.Source, decision.RequestedCornerNumber);
    }

    private static TargetReference Target(EngineerIntent intent) => intent switch
    {
        EngineerIntent.CarAhead or EngineerIntent.RelativePaceAhead or EngineerIntent.CornersAhead => TargetReference.CarAhead,
        EngineerIntent.CarBehind or EngineerIntent.RelativePaceBehind or EngineerIntent.CornersBehind or
            EngineerIntent.CanStayOut or EngineerIntent.ShouldDefend => TargetReference.CarBehind,
        _ => TargetReference.None
    };
}
