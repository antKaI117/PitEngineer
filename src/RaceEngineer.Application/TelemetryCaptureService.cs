using RaceEngineer.Core;

namespace RaceEngineer.Application;

/// <summary>
/// Owns the telemetry source and captures its newest SDK buffer at high frequency.
/// Consumers such as WPF read the immutable latest snapshot at their own cadence,
/// while only explicitly registered local recorders receive every successful read.
/// </summary>
public sealed class TelemetryCaptureService : IAsyncDisposable
{
    public const int CaptureRateHz = 60;
    public static readonly TimeSpan CaptureInterval = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / CaptureRateHz);

    private readonly ITelemetrySource _source;
    private readonly Action<RaceSnapshot> _highFrequencyObserver;
    private readonly TimeSpan _captureInterval;
    private readonly object _lifecycleGate = new();
    private CancellationTokenSource? _cancellation;
    private Task? _captureTask;
    private RaceSnapshot? _latest;
    private int _lastReadSucceeded;

    public TelemetryCaptureService(
        ITelemetrySource source,
        Action<RaceSnapshot> highFrequencyObserver,
        TimeSpan? captureInterval = null)
    {
        _source = source;
        _highFrequencyObserver = highFrequencyObserver;
        _captureInterval = captureInterval ?? CaptureInterval;
        if (_captureInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(captureInterval));
    }

    public RaceSnapshot? Latest => Volatile.Read(ref _latest);
    public bool LastReadSucceeded => Volatile.Read(ref _lastReadSucceeded) == 1;

    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_captureTask is not null) return;
            _cancellation = new CancellationTokenSource();
            _captureTask = CaptureLoopAsync(_cancellation.Token);
        }
    }

    public async ValueTask CaptureOnceAsync(CancellationToken cancellationToken = default)
    {
        RaceSnapshot? snapshot;
        try
        {
            snapshot = await _source.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            Volatile.Write(ref _lastReadSucceeded, 0);
            return;
        }
        Volatile.Write(ref _lastReadSucceeded, snapshot is null ? 0 : 1);
        if (snapshot is null) return;

        Volatile.Write(ref _latest, snapshot);
        try
        {
            _highFrequencyObserver(snapshot);
        }
        catch
        {
            // A local recorder must never stop telemetry capture. Its query path
            // will report unavailable/collecting until it receives valid samples.
        }
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CaptureOnceAsync(cancellationToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(_captureInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                await CaptureOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? captureTask;
        CancellationTokenSource? cancellation;
        lock (_lifecycleGate)
        {
            captureTask = _captureTask;
            cancellation = _cancellation;
            _captureTask = null;
            _cancellation = null;
        }

        if (cancellation is not null)
        {
            cancellation.Cancel();
            if (captureTask is not null)
            {
                try { await captureTask.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            cancellation.Dispose();
        }
        await _source.DisposeAsync().ConfigureAwait(false);
    }
}
