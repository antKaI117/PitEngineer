using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RaceEngineer.Persistence;

// One owning worker per connection. Never cache a prepared statement across privilege levels.
internal sealed class Sqlite : IDisposable
{
    private const string Library = "winsqlite3";
    private const CallingConvention C = CallingConvention.Cdecl;
    private const int Row = 100, Done = 101;
    private nint _db;

    [UnmanagedFunctionPointer(C)]
    private delegate int Authorize(nint state, int action, nint first, nint second, nint db, nint source);
    [UnmanagedFunctionPointer(C)]
    private delegate int Progress(nint state);

    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_close_v2(nint db);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_exec(nint db,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint state, nint error);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_prepare_v2(nint db, nint sql,
        int bytes, out nint statement, out nint tail);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_stmt_readonly(nint statement);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_step(nint statement);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_finalize(nint statement);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_column_count(nint stmt);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_column_type(nint stmt, int i);
    [DllImport(Library, CallingConvention = C)] private static extern nint sqlite3_column_name(nint stmt, int i);
    [DllImport(Library, CallingConvention = C)] private static extern nint sqlite3_column_origin_name(nint stmt, int i);
    [DllImport(Library, CallingConvention = C)] private static extern nint sqlite3_column_text(nint stmt, int i);
    [DllImport(Library, CallingConvention = C)] private static extern long sqlite3_column_int64(nint stmt, int i);
    [DllImport(Library, CallingConvention = C)] private static extern double sqlite3_column_double(nint stmt, int i);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_set_authorizer(nint db, Authorize? f, nint arg);
    [DllImport(Library, CallingConvention = C)] private static extern void sqlite3_progress_handler(nint db, int n, Progress? f, nint arg);
    [DllImport(Library, CallingConvention = C)] private static extern void sqlite3_interrupt(nint db);
    [DllImport(Library, CallingConvention = C)] private static extern int sqlite3_limit(nint db, int id, int value);

    public Sqlite(string path)
    {
        if (sqlite3_open_v2(path, out _db, 2 | 4 | 64, 0) != 0)
        {
            Dispose();
            throw new IOException("Cannot open race database.");
        }
        try
        {
            Execute("PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=75;");
            if (path != ":memory:") return;
            sqlite3_limit(_db, 0, 65536); // length
            sqlite3_limit(_db, 3, 60);    // expression depth
            sqlite3_limit(_db, 4, 16);    // compound SELECT
            sqlite3_limit(_db, 5, 50000); // VM program size
            sqlite3_limit(_db, 7, 1);     // attached databases
            sqlite3_limit(_db, 9, 0);     // no bind variables
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (_db != 0) sqlite3_close_v2(_db);
        _db = 0;
    }

    public int UserVersion()
    {
        nint stmt = 0;
        var input = Marshal.StringToCoTaskMemUTF8("PRAGMA user_version");
        try
        {
            if (sqlite3_prepare_v2(_db,input,-1,out stmt,out _)!=0 || sqlite3_step(stmt)!=Row)
                throw new InvalidDataException("Unreadable history version.");
            return checked((int)sqlite3_column_int64(stmt,0));
        }
        finally
        {
            if (stmt!=0) sqlite3_finalize(stmt);
            Marshal.FreeCoTaskMem(input);
        }
    }

    public void Execute(string trustedSql)
    {
        int rc = sqlite3_exec(_db, trustedSql, 0, 0, 0);
        if (rc != 0) throw new IOException($"Race storage SQLite error {rc}.");
    }

    public static string Value(object? value) => value switch
    {
        null => "NULL",
        bool b => b ? "1" : "0",
        double d when !double.IsFinite(d) => "NULL",
        int or long or double or float or decimal => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        _ => "'" + value.ToString()!.Replace("\0", "").Replace("'", "''") + "'"
    };

    private static string Text(nint ptr) => Marshal.PtrToStringUTF8(ptr) ?? "";
    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "avg","count","sum","total","min","max","abs","round","floor","ceil","ceiling","coalesce","nullif","ifnull","iif",
        "lower","upper","length","trim","substr","instr","like","glob","typeof","date","datetime",
        "strftime","julianday","row_number","rank","dense_rank","percent_rank","cume_dist","ntile",
        "lag","lead","first_value","last_value","nth_value","group_concat"
    };

    public (string[] Columns, string[] Origins, List<object?[]> Rows, bool ReadAuthorizedSource) Query(
        string sql, HashSet<string> views, CancellationToken token)
    {
        // Private identifiers are reserved even inside CTEs: the authorizer's source name
        // alone cannot distinguish a shadowing CTE from an application-defined view.
        if (string.IsNullOrWhiteSpace(sql) || sql.Length > 8192 || sql.Contains('\0') ||
            sql.Contains("_pe_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid SQL or private identifier.");
        token.ThrowIfCancellationRequested();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(200);
        var timer = Stopwatch.StartNew();
        Progress progress = _ => budget.IsCancellationRequested || timer.ElapsedMilliseconds >= 200 ? 1 : 0;
        bool readAuthorizedSource = false;
        Authorize allow = (_, op, first, second, db, source) =>
        {
            if (op is 21 or 33) return 0; // SELECT, recursive CTE
            if (op == 20 && Text(db) == "temp" && views.Contains(Text(first)))
            {
                readAuthorizedSource = true;
                return 0;
            }
            if (op == 20 && Text(db) is "hist" or "main" && views.Contains(Text(source))
                && Text(first).StartsWith("_pe_", StringComparison.Ordinal))
            {
                readAuthorizedSource = true;
                return 0;
            }
            if (op == 31 && Functions.Contains(Text(second))) return 0;
            return 1;
        };
        if (sqlite3_set_authorizer(_db, allow, 0) != 0) throw new InvalidDataException("SQL guard unavailable.");
        nint statement = 0;
        var input = Marshal.StringToCoTaskMemUTF8(sql);
        try
        {
            sqlite3_progress_handler(_db, 500, progress, 0);
            using var interrupt = budget.Token.Register(() => sqlite3_interrupt(_db));
            int rc = sqlite3_prepare_v2(_db, input, -1, out statement, out var tail);
            token.ThrowIfCancellationRequested();
            if (progress(0) != 0) throw new TimeoutException();
            if (rc != 0 || statement == 0 || sqlite3_stmt_readonly(statement) == 0 || Text(tail).Trim().Length != 0)
                throw new InvalidDataException($"Single authorized read required ({rc}).");
            int count = sqlite3_column_count(statement);
            if (count is < 1 or > 64) throw new InvalidDataException("Column budget exceeded.");
            string[] names = new string[count], origins = new string[count];
            for (int i = 0; i < count; ++i)
            {
                names[i] = Text(sqlite3_column_name(statement, i));
                origins[i] = Text(sqlite3_column_origin_name(statement, i));
            }
            int bytes = JsonSerializer.SerializeToUtf8Bytes(names).Length + 2;
            List<object?[]> rows = [];
            while ((rc = sqlite3_step(statement)) == Row)
            {
                var row = new object?[count];
                for (int i = 0; i < count; ++i)
                    row[i] = sqlite3_column_type(statement, i) switch
                    {
                        1 => sqlite3_column_int64(statement, i),
                        2 when double.IsFinite(sqlite3_column_double(statement, i)) => sqlite3_column_double(statement, i),
                        3 => Text(sqlite3_column_text(statement, i)),
                        5 => null,
                        _ => throw new InvalidDataException("Unsupported SQL value.")
                    };
                bytes += JsonSerializer.SerializeToUtf8Bytes(row).Length + 1;
                if (rows.Count >= 100 || bytes > 16384) throw new InvalidDataException("SQL result budget exceeded.");
                rows.Add(row);
            }
            token.ThrowIfCancellationRequested();
            if (rc == 9 || progress(0) != 0) throw new TimeoutException();
            if (rc != Done || bytes > 16384) throw new InvalidDataException("SQL result unavailable.");
            return (names, origins, rows, readAuthorizedSource);
        }
        finally
        {
            if (statement != 0) sqlite3_finalize(statement);
            Marshal.FreeCoTaskMem(input);
            sqlite3_progress_handler(_db, 0, null, 0);
            sqlite3_set_authorizer(_db, null, 0);
            GC.KeepAlive(progress);
            GC.KeepAlive(allow);
        }
    }
}
