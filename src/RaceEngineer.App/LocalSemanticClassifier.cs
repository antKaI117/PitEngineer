using System.Diagnostics;
using System.IO;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

internal sealed class LocalSemanticClassifier : IDisposable
{
    private readonly JsonLineWorker _worker;
    private SemanticIntentIndex? _index;
    public bool IsReady => _index is not null && _worker.IsAlive;

    public LocalSemanticClassifier(string python, string root, Action<Process> scheduling) =>
        _worker = new(python, Path.Combine(root, "embedding_runtime", "worker.py"), scheduling);

    public async Task WarmupAsync(string modelDirectory, CancellationToken cancellationToken)
    {
        await _worker.CallAsync("load_embeddings", new { model_directory = modelDirectory }, cancellationToken, 60);
        using var stream = AppTextResources.Open("RaceEngineer.Private.IntentExamples.json");
        using var definitions = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var labels = new List<string>();
        var texts = new List<string>();
        foreach (var definition in definitions.RootElement.EnumerateArray())
        foreach (var example in definition.GetProperty("examples").EnumerateArray())
        {
            labels.Add(definition.GetProperty("intent").GetString()!);
            texts.Add("passage: " + example.GetString());
        }
        // Quantized ONNX embeddings are batch/padding-sensitive. Preserve the
        // legacy full-catalogue batch, rather than changing scores with chunks.
        var vectors = await EmbedAsync(texts.ToArray(), cancellationToken);
        _index = new(labels, vectors);
    }

    private async Task<float[][]> EmbedAsync(string[] texts, CancellationToken cancellationToken)
    {
        var response = await _worker.CallAsync("embed", new { texts }, cancellationToken, 60);
        var vectors = response.GetProperty("vectors").Deserialize<float[][]>() ?? throw new InvalidDataException("No embeddings.");
        if (vectors.Length != texts.Length || vectors.Any(vector => vector.Length != 384 || vector.Any(value => !float.IsFinite(value))))
            throw new InvalidDataException("Invalid embedding dimensions or values.");
        return vectors;
    }

    public async Task<LocalIntentClassification> ClassifyAsync(string question, CancellationToken cancellationToken)
    {
        if (!IsReady) throw new InvalidOperationException("Semantic model unavailable.");
        var timer = Stopwatch.StartNew();
        var query = (await EmbedAsync(["query: " + question.Trim()], cancellationToken))[0];
        var ranked = _index!.Classify(query);
        return new(ranked.Intent, ranked.Score, ranked.Margin, ranked.Accepted, timer.Elapsed.TotalMilliseconds,
            ranked.Candidates.Select(candidate => new LocalIntentCandidate(candidate.Intent.ToString(), candidate.Score)).ToArray());
    }

    public void Dispose() => _worker.Dispose();
}
