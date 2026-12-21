using RaceEngineer.Core;

namespace RaceEngineer.Application;

public interface IPitBenchmarkStore
{
    IReadOnlyList<PitBenchmarkRecord> Load();
    bool Save(IReadOnlyList<PitBenchmarkRecord> records);
}

public sealed class PitBenchmarkManager
{
    private readonly IPitBenchmarkStore _store;
    private readonly PitBenchmarkRecorder _recorder = new();
    private readonly List<PitBenchmarkRecord> _records;

    public PitBenchmarkManager(IPitBenchmarkStore store)
    {
        _store = store;
        _records = store.Load().ToList();
    }

    public PitBenchmarkRecorderState State => _recorder.State;
    public double? BestBaselineSeconds => _recorder.BestBaselineSeconds;
    public IReadOnlyList<PitBenchmarkRecord> Records => _records;
    public bool LastSaveSucceeded { get; private set; } = true;

    public PitBenchmarkCommandResult Start(RaceSnapshot? snapshot) => _recorder.Start(snapshot);

    public PitBenchmarkUpdate? Cancel() => _recorder.Cancel();

    public PitBenchmarkUpdate? Observe(RaceSnapshot snapshot)
    {
        var update = _recorder.Observe(snapshot);
        if (update?.Record is not null)
        {
            _records.Add(update.Record);
            LastSaveSucceeded = _store.Save(_records);
        }
        return update;
    }

    public PitBenchmarkRecord? FindBest(RaceSnapshot snapshot, double? estimatedFuelLitres = null) =>
        PitBenchmarkSelector.FindBest(_records, snapshot, estimatedFuelLitres);

}
