using System.Media;
using System.IO;
using System.Runtime.InteropServices;
using RaceEngineer.Application;

namespace RaceEngineer.App;

public sealed class WaveInRecorder : IDisposable
{
    private const int BufferCount = 4, BufferBytes = 3200;
    private readonly List<IntPtr> _headers = [];
    private readonly List<IntPtr> _buffers = [];
    private readonly MemoryStream _audio = new();
    private readonly object _gate = new();
    private WaveInProc? _callback;
    private IntPtr _handle;
    private bool _recording;
    private bool _stopping;

    public event Action<ReadOnlyMemory<byte>>? AudioCaptured;

    public void Start()
    {
        lock (_gate)
        {
            if (_recording) return;
            _stopping = false;
            _audio.SetLength(0);
            var format = new WaveFormat { FormatTag = 1, Channels = 1, SamplesPerSec = 16000, BitsPerSample = 16, BlockAlign = 2, AvgBytesPerSec = 32000, Size = 0 };
            _callback = OnWaveIn;
            Check(waveInOpen(out _handle, uint.MaxValue, ref format, _callback, IntPtr.Zero, 0x00030000));
            for (var i = 0; i < BufferCount; i++)
            {
                var data = Marshal.AllocHGlobal(BufferBytes);
                var header = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHeader>());
                Marshal.StructureToPtr(new WaveHeader { Data = data, BufferLength = BufferBytes }, header, false);
                Check(waveInPrepareHeader(_handle, header, Marshal.SizeOf<WaveHeader>()));
                Check(waveInAddBuffer(_handle, header, Marshal.SizeOf<WaveHeader>()));
                _buffers.Add(data); _headers.Add(header);
            }
            _recording = true;
            Check(waveInStart(_handle));
        }
    }

    public string Stop(string outputPath)
    {
        lock (_gate)
        {
            _recording = false;
            _stopping = true;
        }
        if (_handle == IntPtr.Zero) throw new InvalidOperationException("Recorder is not running.");
        waveInStop(_handle); waveInReset(_handle); Thread.Sleep(80);
        lock (_gate)
        {
            _stopping = false;
            foreach (var h in _headers) waveInUnprepareHeader(_handle, h, Marshal.SizeOf<WaveHeader>());
            waveInClose(_handle); _handle = IntPtr.Zero;
            foreach (var h in _headers) Marshal.FreeHGlobal(h);
            foreach (var b in _buffers) Marshal.FreeHGlobal(b);
            _headers.Clear(); _buffers.Clear();
            WriteWav(outputPath, _audio.ToArray());
            return outputPath;
        }
    }

    private void OnWaveIn(IntPtr handle, uint message, IntPtr instance, IntPtr headerPtr, IntPtr reserved)
    {
        if (message != 0x3C0 || headerPtr == IntPtr.Zero) return;
        byte[]? captured = null;
        lock (_gate)
        {
            var header = Marshal.PtrToStructure<WaveHeader>(headerPtr);
            if ((_recording || _stopping) && header.BytesRecorded > 0)
            {
                captured = new byte[header.BytesRecorded];
                Marshal.Copy(header.Data, captured, 0, captured.Length);
                _audio.Write(captured);
                if (_recording) waveInAddBuffer(handle, headerPtr, Marshal.SizeOf<WaveHeader>());
            }
        }
        if (captured is not null)
        {
            try { AudioCaptured?.Invoke(captured); }
            catch (InvalidOperationException) { }
        }
    }

    private static void WriteWav(string path, byte[] pcm)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8.ToArray()); w.Write(36 + pcm.Length); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(pcm.Length); w.Write(pcm);
    }
    private static void Check(int code) { if (code != 0) throw new InvalidOperationException($"Windows audio input error {code}."); }
    public void Dispose() { if (_handle != IntPtr.Zero) { lock (_gate) _recording = false; waveInReset(_handle); waveInClose(_handle); _handle = IntPtr.Zero; } _audio.Dispose(); }

    private delegate void WaveInProc(IntPtr handle, uint message, IntPtr instance, IntPtr header, IntPtr reserved);
    [StructLayout(LayoutKind.Sequential)] private struct WaveFormat { public ushort FormatTag, Channels; public uint SamplesPerSec, AvgBytesPerSec; public ushort BlockAlign, BitsPerSample, Size; }
    [StructLayout(LayoutKind.Sequential)] private struct WaveHeader { public IntPtr Data; public int BufferLength, BytesRecorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }
    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr handle, uint deviceId, ref WaveFormat format, WaveInProc callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInStop(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr handle);
}

public sealed class RadioSpeechService
{
    private readonly SemaphoreSlim _playbackGate = new(1, 1);
    private readonly object _cueGate = new();

    public void PlayCue(PttAudioCue cue)
    {
        try
        {
            lock (_cueGate)
            {
                using var wave = new MemoryStream(PttAudioCueFactory.CreateWave(cue), writable: false);
                using var player = new SoundPlayer(wave);
                player.Load();
                player.PlaySync();
            }
        }
        catch (InvalidOperationException) { }
        catch (IOException) { }
    }

    public Task SpeakAsync(string text, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        SystemSounds.Asterisk.Play();
        var type = Type.GetTypeFromProgID("SAPI.SpVoice");
        if (type is null) return;
        dynamic voice = Activator.CreateInstance(type)!;
        dynamic englishVoices = voice.GetVoices("Language=409");
        if (englishVoices.Count > 0) voice.Voice = englishVoices.Item(0);
        voice.Rate = 2;
        voice.Volume = 92;
        voice.Speak(text, 0);
        Marshal.FinalReleaseComObject(voice);
        SystemSounds.Beep.Play();
    }, cancellationToken);

    public async Task<bool> TryPlayAcknowledgementAsync(byte[] wave, Func<bool> pending)
    {
        // Never queue a filler behind real speech. Once started, serialize the
        // final reply behind this short clip using the same playback gate.
        if (!_playbackGate.Wait(0)) return false;
        try
        {
            return await Task.Run(() =>
            {
                using var stream = new MemoryStream(wave, writable: false);
                using var player = new SoundPlayer(stream);
                player.Load();
                if (!pending()) return false;
                player.PlaySync();
                return true;
            });
        }
        finally { _playbackGate.Release(); }
    }

    public async Task PlayWavAsync(string wavPath, CancellationToken cancellationToken = default)
    {
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var player = new SoundPlayer(wavPath);
                player.Load();
                player.PlaySync();
            }, cancellationToken);
        }
        finally { _playbackGate.Release(); }
    }

    public async Task<bool> TryPlayWavAsync(string? wavPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath)) return false;
        try
        {
            await PlayWavAsync(wavPath, cancellationToken);
            return true;
        }
        catch (InvalidDataException) { return false; }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return false; }
        catch (InvalidOperationException) { return false; }
    }
}
