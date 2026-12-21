using System.Text.RegularExpressions;

namespace RaceEngineer.Core;

/// <summary>Binds explicit car references and inherited metric identifiers, never old values.</summary>
public static class ClassFieldPlanBinding
{
    public static AiQueryPlan Bind(string question, AiQueryPlan plan, AiQueryPlanRequest request, out bool changed)
    {
        changed = false;
        if (plan.Intent != EngineerIntent.ClassFieldQuery) return plan;
        var positions = ClassFieldQueryService.ExplicitClassPositions(question);
        var playerGap = ClassFieldQueryService.TryGetPlayerGapClassPosition(question, out var playerGapPosition);
        if (playerGap) positions = [playerGapPosition];
        var explicitPair = ClassFieldQueryService.TryGetPairGapClassPositions(question, out var pair);
        if (explicitPair) positions = pair;
        var prior = request.ConversationContext?.LastOrDefault(t => t.TargetCarIndex is not null);
        var followUp = Regex.IsMatch(question, @"\b(?:what about|how about|with him|than him|compare|versus)\b|^那|跟他|和他|同佢|比較|比较", RegexOptions.IgnoreCase);
        var lapTime = Regex.IsMatch(question, @"last\s*lap|lap[ -]?time|pace|上一圈|上圈|圈速", RegexOptions.IgnoreCase);
        var lapCount = Regex.IsMatch(question, @"what lap|which lap|第幾圈|第几圈|圈數|圈数", RegexOptions.IgnoreCase);
        var comparesPrior = positions.Count == 1 && followUp &&
            Regex.IsMatch(question, @"compar|with him|than him|跟他|和他|同佢|差多少|差幾多|差几多", RegexOptions.IgnoreCase);
        var metrics = explicitPair ? new[] { "class_position", "gap_between_selected_cars" } :
            playerGap ? ["class_position", "gap_to_player", "lap_difference"] :
            lapTime ? ["class_position", "last_lap"] :
            lapCount ? ["class_position", "current_lap"] :
            comparesPrior ? prior?.RequestedMetrics?.Contains("last_lap") == true
                ? ["class_position", "last_lap"] : ["class_position", "gap_between_selected_cars"] :
            followUp && prior?.RequestedMetrics is { Count: > 0 } inherited ? inherited.ToArray() :
            plan.UsedCars.SelectMany(c => c.Metrics).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (metrics.Length == 0) metrics = ["class_position", "last_lap"];
        AiCarFactSelection[] selections;
        if (positions.Count > 0)
        {
            selections = positions.Select(p => request.SameClassCars.FirstOrDefault(c => c.ClassPosition == p))
                .OfType<AiClassCar>().Select(c =>
                {
                    var existing = plan.UsedCars.FirstOrDefault(selection => selection.CarIndex == c.CarIndex);
                    var preservesMetric = !explicitPair && !playerGap && !comparesPrior && existing is not null &&
                        (lapTime && existing.Metrics.Contains("last_lap") || lapCount && existing.Metrics.Contains("current_lap"));
                    return new AiCarFactSelection(c.CarIndex, preservesMetric ? existing!.Metrics : metrics);
                }).ToArray();
            // Only an actual comparison with one new target inherits the prior car.
            if (!explicitPair && !playerGap && positions.Count == 1 && followUp && prior?.TargetCarIndex is int target &&
                Regex.IsMatch(question, @"compar|with him|than him|跟他|和他|同佢|差多少|差幾多|差几多", RegexOptions.IgnoreCase) &&
                request.SameClassCars.Any(c => c.CarIndex == target))
                selections = new[] { new AiCarFactSelection(target, metrics) }.Concat(selections.Where(c => c.CarIndex != target)).ToArray();
        }
        else if (followUp && prior?.TargetCarIndex is int target && plan.UsedCars.Count > 0 && plan.UsedCars.Count < 3)
        {
            // Omitted metric follows the previous question (last lap stays last lap).
            var selectedMetrics = lapTime || prior.RequestedMetrics?.Contains("last_lap") == true
                ? new[] { "class_position", "last_lap" } : new[] { "class_position", "gap_between_selected_cars" };
            selections = new[] { new AiCarFactSelection(target, selectedMetrics) }.Concat(plan.UsedCars
                .Where(c => c.CarIndex != target).Take(1).Select(c => new AiCarFactSelection(c.CarIndex, selectedMetrics))).ToArray();
        }
        else return plan;
        changed = selections.Length != plan.UsedCars.Count || selections.Where((selection, index) =>
            index >= plan.UsedCars.Count || selection.CarIndex != plan.UsedCars[index].CarIndex ||
            !selection.Metrics.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(plan.UsedCars[index].Metrics)).Any();
        return changed ? plan with { UsedCars = selections, SelectedTools = [], Answer = null } : plan;
    }
}
