namespace RaceEngineer.Core;

public sealed record SemanticIndexResult(string? Intent, double Score, double Margin, bool Accepted,
    IReadOnlyList<SemanticIntentCandidate> Candidates);

/// <summary>Private deterministic label ranking. The embedding process has no labels or thresholds.</summary>
public sealed class SemanticIntentIndex(IReadOnlyList<string> labels, IReadOnlyList<float[]> vectors)
{
    public SemanticIndexResult Classify(float[] query)
    {
        if (labels.Count != vectors.Count || labels.Count == 0 || query.Length == 0 || query.Any(value => !float.IsFinite(value)))
            throw new ArgumentException("Invalid semantic index or query.");
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var index = 0; index < labels.Count; index++)
        {
            var vector = vectors[index];
            if (vector.Length != query.Length || vector.Any(value => !float.IsFinite(value))) throw new ArgumentException("Invalid semantic vector.");
            double score = 0;
            for (var dimension = 0; dimension < query.Length; dimension++) score += vector[dimension] * query[dimension];
            if (!scores.TryGetValue(labels[index], out var previous) || score > previous) scores[labels[index]] = score;
        }
        var ranked = scores.OrderByDescending(pair => pair.Value).Take(3).Select(pair =>
            new SemanticIntentCandidate(Enum.TryParse<EngineerIntent>(pair.Key, out var intent) ? intent : EngineerIntent.Unknown, pair.Value)).ToArray();
        var top = ranked[0];
        var margin = top.Score - (ranked.Length > 1 ? ranked[1].Score : -1);
        // Preserve the old runtime acceptance gate; coordinator applies its stricter safety margin.
        var requiredMargin = top.Intent is EngineerIntent.BoxNow or EngineerIntent.CanFinish or EngineerIntent.CanStayOut or EngineerIntent.ShouldPit ? .025 : .008;
        var accepted = top.Score >= .80 && margin >= requiredMargin && top.Intent != EngineerIntent.Unknown;
        return new(accepted ? top.Intent.ToString() : null, top.Score, margin, accepted, ranked);
    }
}
