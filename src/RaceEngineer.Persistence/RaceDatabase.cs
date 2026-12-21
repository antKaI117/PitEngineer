using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using RaceEngineer.Core;
using static RaceEngineer.Persistence.RaceSchema;
using static RaceEngineer.Persistence.Sqlite;

namespace RaceEngineer.Persistence;

public sealed partial class RaceDatabase : IRaceDatabase, IRaceArchives
{
    private sealed record Run(string Id, string Path, bool Recoverable, RaceSnapshot First)
    {
        private readonly ConcurrentDictionary<int,int> _drivers = new();
        private int _next;
        public int? Driver(int? id) => id is > 0 ? _drivers.GetOrAdd(id.Value, _ => Interlocked.Increment(ref _next)) : null;
        public long Committed;
        public int Lost;
        public int Failed;
        public int ObservedPositiveFuel;
    }

    private sealed record Work(Run Run, long Seq, object Data, bool Sample);
    private sealed record Barrier(TaskCompletionSource Signal);
    private sealed record Close(string Reason);
    private readonly object _gate = new();
    private readonly object _archiveGate = new();
    private string? _writing;
    private readonly string _root;
    private readonly Channel<Work> _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(8192)
        { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly SemaphoreSlim _readGate = new(1);
    private readonly Task _writer;
    private readonly CancellationTokenSource _shutdown = new();
    private Run? _run;
    private RaceSnapshot? _lastFrame;
    private long _sequence;
    private int _samples;
    private Sqlite? _memory;
    private Run? _mounted;
    private HashSet<string> _views = [];
    private bool _closed;

    public RaceDatabase(string root)
    {
        _root = Path.GetFullPath(root);
        _writer = Task.Run(WriteAsync);
    }

    public RaceVersion? Version { get { lock (_gate) return _run is null ? null :
        new(_run.Id, _sequence, RaceScope.Key(_run.First)); } }
    public string? Warning
    {
        get
        {
            lock (_gate) return _run is null ? null : Volatile.Read(ref _run.Failed) != 0 ?
                "storage unavailable" : Volatile.Read(ref _run.Lost) != 0 ? "history incomplete" : null;
        }
    }

    public void Observe(RaceSnapshot s)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (!s.IsConnected || s.Lap < 0 || s.DataAge.TotalMilliseconds > 500) { End("disconnected"); return; }
            if (_lastFrame is { } prior)
            {
                if (RaceScope.Key(s) != RaceScope.Key(prior) || s.Lap < prior.Lap ||
                    s.SessionTimeSeconds < prior.SessionTimeSeconds - .5 || s.Timestamp < prior.Timestamp)
                    End("source change");
                else if (s.Timestamp == prior.Timestamp) return;
                else if ((s.Timestamp-prior.Timestamp).TotalSeconds > 3)
                    End("capture gap");
            }
            if (_run is null)
            {
                var id = Guid.NewGuid().ToString("N");
                bool identified = !s.IsSimulated && s.SessionId > 0 && s.SubSessionId > 0 && s.SessionTimeSeconds >= 0;
                string folder = identified
                    ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(RaceScope.Key(s))))[..24] : id;
                _run = new(id, Path.Combine(_root, RaceScope.Source(s), folder, "race.db"), identified, s);
                _sequence = 0;
            }
            if (s.FuelLiters is > 0.05) Volatile.Write(ref _run.ObservedPositiveFuel, 1);
            _lastFrame = s;
            ++_sequence;
            Enqueue(s, true);
        }
    }

    private void Enqueue(object data, bool sample = false)
    {
        if (_run is null || _closed) return;
        // Keep FIFO order, but reserve space for lap, transition and gap markers.
        if (sample && Interlocked.Increment(ref _samples) > 1024 ||
            !_queue.Writer.TryWrite(new(_run,_sequence,data,sample)))
        {
            if (sample) Interlocked.Decrement(ref _samples);
            Interlocked.Increment(ref _run.Lost);
            if (data is Barrier b) b.Signal.TrySetException(new IOException("History queue full."));
        }
    }

    private void End(string reason)
    {
        Enqueue(new Close(reason));
        _run = null;
        _lastFrame = null;
    }
    public void Disconnect() { lock (_gate) End("disconnected"); }
    public void RecordLap(CarLapSummary lap) { lock (_gate) Enqueue(lap); }
    public void RecordEvent(RaceIntelligenceEvent change) { lock (_gate) Enqueue(change); }
    public void RecordPass(TimedPass pass)
    {
        lock (_gate)
            if (_run is not null && pass.End >= _run.First.Timestamp) Enqueue(pass);
    }

    private async Task WriteAsync()
    {
        HistoryWriter? writer = null;
        Run? current = null;
        var batch = new List<Work>(512);
        try
        {
            while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                batch.Clear();
                using var timer = new CancellationTokenSource(200);
                while (batch.Count < 512)
                {
                    if (!_queue.Reader.TryRead(out var work))
                    {
                        try { if (!await _queue.Reader.WaitToReadAsync(timer.Token).ConfigureAwait(false)) break; }
                        catch (OperationCanceledException) { break; }
                        continue;
                    }
                    if (work.Sample) Interlocked.Decrement(ref _samples);
                    batch.Add(work);
                    if (work.Data is Barrier or Close or RaceIntelligenceEvent ||
                        work.Data is RaceSnapshot sample && sample.Opponents.Count>=512/(batch.Count+1) ||
                        work.Data is CarLapSummary && !_queue.Reader.TryPeek(out _)) break;
                }
                foreach (var group in batch.GroupBy(w => w.Run))
                {
                    try
                    {
                        if (current != group.Key)
                        {
                            writer?.Dispose();
                            writer = null;
                            current = group.Key;
                        }
                        lock (_archiveGate)
                        {
                            _writing = group.Key.Path;
                            writer ??= new HistoryWriter(group.Key);
                        }
                        writer.Commit(group);
                        Volatile.Write(ref group.Key.Failed,0);
                        if (group.Last().Data is Close)
                        {
                            writer.Dispose();
                            writer = null;
                            lock (_archiveGate) _writing = null;
                        }
                    }
                    catch (Exception)
                    {
                        Volatile.Write(ref group.Key.Failed,1);
                        Interlocked.Increment(ref group.Key.Lost);
                        writer?.Dispose();
                        writer = null;
                    }
                    foreach (var item in group)
                        if (item.Data is Barrier b) b.Signal.TrySetResult();
                }
            }
        }
        finally { writer?.Dispose(); lock (_archiveGate) _writing = null; }
    }

    public async Task FlushAsync(CancellationToken token = default)
    {
        var fence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_closed || _run == null) throw new InvalidOperationException();
            Enqueue(new Barrier(fence));
        }
        await fence.Task.WaitAsync(TimeSpan.FromSeconds(15),token).ConfigureAwait(false);
    }

    public async Task<RaceQueryResult> ReadAsync(RaceVersion version, RaceSnapshot snapshot,
        IReadOnlyDictionary<string,ToolResult> predictions, string sql, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token,_shutdown.Token);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var fence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Run run;
        lock (_gate)
        {
            if (_closed || _run?.Id != version.Run || RaceScope.Key(snapshot) != version.Scope ||
                _sequence != version.Sequence) throw new InvalidDataException("Race version changed.");
            run = _run;
            Enqueue(new Barrier(fence));
        }
        await fence.Task.WaitAsync(TimeSpan.FromMilliseconds(600),stop.Token).ConfigureAwait(false);
        await _readGate.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (Volatile.Read(ref run.Failed) != 0 || Volatile.Read(ref run.Committed) < version.Sequence)
                    throw new IOException("History not committed.");
                if (_mounted != run)
                {
                    _memory?.Dispose();
                    _memory = new Sqlite(":memory:");
                    _views = Mount(_memory, run.Path, run.Id, run.Recoverable);
                    _mounted = run;
                }
                Refresh(_memory!,snapshot,version,predictions,run.Driver,Volatile.Read(ref run.ObservedPositiveFuel)!=0);
                _memory!.Execute("BEGIN;");
                try
                {
                    var watermark = _memory.Query("SELECT commit_seq FROM v_commits",_views,stop.Token);
                    if (watermark.Rows.Single()[0] is not long seq || seq != version.Sequence)
                        throw new InvalidDataException("Mixed history version.");
                    var result = _memory.Query(sql,_views,stop.Token);
                    if (Version?.Run != version.Run) throw new InvalidDataException("Session changed.");
                    return new RaceQueryResult(version,seq,result.Columns,result.Origins,result.Rows,clock.Elapsed,
                        Volatile.Read(ref run.Lost) != 0,result.ReadAuthorizedSource,sql);
                }
                finally { _memory.Execute("ROLLBACK;"); }
            },stop.Token).ConfigureAwait(false);
        }
        catch
        {
            _memory?.Dispose();
            _memory = null;
            _mounted = null;
            throw;
        }
        finally { _readGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closed) return;
            End("closed");
            _closed = true;
            _queue.Writer.TryComplete();
        }
        _shutdown.Cancel();
        await _readGate.WaitAsync().ConfigureAwait(false);
        try { _memory?.Dispose(); _mounted=null; }
        finally { _readGate.Release(); }
        await _writer.ConfigureAwait(false);
    }

    private sealed class HistoryWriter : IDisposable
    {
        private readonly Sqlite _db;
        private readonly Run _run;
        private readonly Dictionary<int,(int? Driver,int? Position)> _entries = new();
        private RaceSnapshot? _last;
        private long _gapAt, _weatherAt;
        private int _reportedLoss;
        private readonly StringBuilder _sql = new();

        public HistoryWriter(Run run)
        {
            _run = run;
            Directory.CreateDirectory(Path.GetDirectoryName(run.Path)!);
            var exists = File.Exists(run.Path) && new FileInfo(run.Path).Length > 0;
            _db = new(run.Path);
            try
            {
                if (exists && _db.UserVersion()!=1) throw new InvalidDataException("Unknown race database version.");
                _db.Execute(Disk);
                var s = run.First;
                _db.Execute($"INSERT OR IGNORE INTO _pe_sessions VALUES{Row(1,RaceScope.Source(s),s.SessionId,s.SubSessionId,s.TrackCode,s.SessionType)};" +
                    $"INSERT OR IGNORE INTO _pe_runs VALUES{Row(run.Id,s.Timestamp.ToUnixTimeMilliseconds(),null,s.PlayerCarIndex)};");
            }
            catch { _db.Dispose(); throw; }
        }

        public void Dispose() => _db.Dispose();
        private void Add(string table, params object?[] fields) =>
            _sql.Append($"INSERT OR IGNORE INTO _pe_{table} VALUES{Row(fields)};");

        public void Commit(IEnumerable<Work> work)
        {
            _sql.Clear().Append("BEGIN IMMEDIATE;");
            long seq = 0;
            var id = _run.Id;
            foreach (var item in work)
            {
                seq = item.Seq;
                switch (item.Data)
                {
                    case RaceSnapshot s: Sample(s,seq); break;
                    case CarLapSummary lap:
                        bool Has(LapValidityIssue issue) => lap.InvalidatingIssues.HasFlag(issue);
                        Add("laps",id,lap.CarIndex,lap.Lap,Ms(lap.LapTimeSeconds),lap.StintId,_run.Driver(lap.DriverUserId),
                            lap.FuelUsedLiters,lap.TyreCompound,lap.TrafficExposure,lap.Valid,(int)lap.InvalidatingIssues,
                            Has(LapValidityIssue.YellowOrCaution),Has(LapValidityIssue.PitEntry),Has(LapValidityIssue.PitExit),
                            lap.DriverTransition,true,lap.CompletedAt.ToUnixTimeMilliseconds(),seq);
                        break;
                    case RaceIntelligenceEvent e:
                        Add("race_events",id,e.CarIndex ?? -1,e.Lap,e.Kind.ToString(),e.PreviousValue,e.CurrentValue,
                            e.ObservedAt.ToUnixTimeMilliseconds(),seq);
                        break;
                    case TimedPass p:
                        Add("passes",id,p.CarIndex,p.Lap,p.Segment,p.Sector,Ms(p.Seconds),
                            p.End.AddSeconds(-p.Seconds).ToUnixTimeMilliseconds(),p.End.ToUnixTimeMilliseconds(),1);
                        break;
                    case Close close:
                        _sql.Append($"UPDATE _pe_runs SET end_reason={Value(close.Reason)} WHERE run_id={Value(id)};");
                        break;
                }
            }
            var lost = Volatile.Read(ref _run.Lost);
            if (lost > _reportedLoss) Add("coverage",id,_run.Committed,seq,"lost observations");
            _sql.Append($"INSERT OR REPLACE INTO _pe_commits VALUES{Row(id,seq,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())};COMMIT;");
            var transaction = _sql.ToString();
            for (int retry=0;;retry++)
            {
                try { _db.Execute(transaction); break; }
                catch (IOException) when (retry < 2)
                {
                    try { _db.Execute("ROLLBACK;"); } catch (IOException) { }
                    Thread.Sleep(20 * (retry + 1));
                }
            }
            _reportedLoss = lost;
            Volatile.Write(ref _run.Committed,seq);
        }

        private void Sample(RaceSnapshot s,long seq)
        {
            long now = s.Timestamp.ToUnixTimeMilliseconds();
            var run = _run.Id;
            void Event(int entry, string type, object? old, object? value) =>
                Add("race_events",run,entry,s.Lap,type,old,value,now,seq);
            void Entry(int index,int? user,int? category,string? number,int? position,bool player)
            {
                var driver = _run.Driver(user);
                var exists = _entries.TryGetValue(index,out var prior);
                if (!exists) Add("entries",run,index,category,number,player);
                if (exists && prior.Position != position) Event(index,"position",prior.Position,position);
                if (!exists || prior.Driver != driver)
                {
                    if (exists)
                    {
                        Event(index,"driver",prior.Driver,driver);
                        _sql.Append($"UPDATE _pe_driver_stints SET end_ms={now} WHERE run_id={Value(run)} AND entry_id={index} AND end_ms IS NULL;");
                    }
                    Add("driver_stints",run,index,driver,now,null);
                }
                _entries[index] = (driver,position);
            }
            Entry(s.PlayerCarIndex,s.ActiveDriverUserId,s.PlayerClassId,null,s.ClassPosition,true);
            foreach (var c in s.Opponents)
            {
                Entry(c.CarIndex,c.DriverUserId,c.ClassId,c.CarNumber,c.ClassPosition,false);
                if (now >= _gapAt)
                    Add("gap_history",run,c.CarIndex,now,c.GapSeconds is double g ? Math.Round(g*1000) : null,
                        c.LapDifference,c.GapSource,c.ClassPosition,seq);
            }
            if (now >= _gapAt) _gapAt=now+1000;
            var w=s.Weather;
            if (now >= _weatherAt || _last?.Weather.TrackWetness != w.TrackWetness ||
                _last?.Weather.DeclaredWet != w.DeclaredWet || (_last?.Weather.Precipitation > 0) != (w.Precipitation > 0))
            {
                Add("weather",run,now,w.AirTemperatureC,w.TrackTemperatureC,w.Precipitation,w.TrackWetness?.ToString(),w.WindSpeedMs,w.WindDirectionRad);
                _weatherAt=now+5000;
            }
            if (_last is { } last)
            {
                if (last.SessionFlags != s.SessionFlags) Event(-1,"flags",last.SessionFlags,s.SessionFlags);
                if (last.PlayerIncidentCount != s.PlayerIncidentCount)
                    Event(s.PlayerCarIndex,"incident",last.PlayerIncidentCount,s.PlayerIncidentCount);
            }
            _last=s;
        }
    }
}
