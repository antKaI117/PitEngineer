using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RaceEngineer.App;

/// <summary>Owned, persistent generic inference process. No credentials or race DTO transport.</summary>
internal sealed class JsonLineWorker : IDisposable
{
    private readonly Process _process;
    private readonly WindowsProcessTreeJob? _job;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _closed;

    public bool IsAlive => !_closed && !_process.HasExited;

    internal static ProcessStartInfo CreateStartInfo(string python, string script)
    {
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(script)!
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add(Path.GetFullPath(script));
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "PATH", "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "NUMBER_OF_PROCESSORS" };
        foreach (var key in start.Environment.Keys.ToArray())
            if (!allowed.Contains(key)) start.Environment.Remove(key);
        start.Environment["HF_HUB_OFFLINE"] = "1";
        start.Environment["TRANSFORMERS_OFFLINE"] = "1";
        return start;
    }

    public JsonLineWorker(string python, string script, Action<Process>? scheduling = null)
    {
        _process = Process.Start(CreateStartInfo(python, script)) ?? throw new IOException("Inference worker failed to start.");
        if (OperatingSystem.IsWindows()) _job = WindowsProcessTreeJob.TryAttach(_process);
        // Drain and discard upstream progress, never persist arbitrary library output.
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        try { scheduling?.Invoke(_process); }
        catch { Dispose(); throw; }
    }

    public async Task<JsonElement> CallAsync(string operation, object payload, CancellationToken cancellationToken = default, int timeoutSeconds = 30)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!IsAlive) throw new IOException("Inference worker restart required.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var id = Guid.NewGuid().ToString("N");
            var line = JsonSerializer.Serialize(new { version = "1.0", id, operation, payload });
            if (Encoding.UTF8.GetByteCount(line) > 1024 * 1024) throw new InvalidDataException("Inference request too large.");
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), timeout.Token);
            await _process.StandardInput.FlushAsync(timeout.Token);
            // Bounded reader: never accept an unbounded JSON response from a worker.
            using var response = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var count = await _process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(), timeout.Token);
                if (count == 0) throw new IOException("Inference worker exited without a response.");
                var end = Array.IndexOf(buffer, (byte)'\n', 0, count);
                response.Write(buffer, 0, end >= 0 ? end : count);
                if (response.Length > 16 * 1024 * 1024) throw new InvalidDataException("Inference response too large.");
                if (end >= 0)
                {
                    if (end != count - 1) throw new InvalidDataException("Unexpected extra inference output.");
                    break;
                }
            }
            return ParseResponse(response.ToArray(), id);
        }
        catch { Dispose(); throw; }
        finally { _gate.Release(); }
    }

    internal static JsonElement ParseResponse(byte[] response, string id)
    {
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        if (root.GetProperty("version").GetString() != "1.0" || root.GetProperty("id").GetString() != id)
            throw new InvalidDataException("Inference response does not match request.");
        if (!root.GetProperty("ok").GetBoolean()) throw new IOException("Inference operation failed: " + root.GetProperty("error").GetString());
        return root.GetProperty("result").Clone();
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            _job?.Terminate();
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            _process.WaitForExit(2000);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { _job?.Dispose(); _process.Dispose(); }
    }
}
