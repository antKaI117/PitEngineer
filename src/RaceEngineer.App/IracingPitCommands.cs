using System.Runtime.InteropServices;
using System.Text.Json;
using System.IO;
using RaceEngineer.Application;

namespace RaceEngineer.App;

internal sealed class IracingPitCommandSender : IIracingPitCommandSender
{
    private const int HwndBroadcast = 0xffff;
    private const int BroadcastPitCommand = 9;
    private const int PitCommandLf = 3;
    private const int PitCommandRf = 4;
    private const int PitCommandLr = 5;
    private const int PitCommandRr = 6;
    private const int PitCommandTireCompound = 12;
    private readonly uint _broadcastMessage = RegisterWindowMessage("IRSDK_BROADCASTMSG");

    public bool PrepareTires(int compoundId)
    {
        if (_broadcastMessage == 0 || compoundId is < 0 or > short.MaxValue) return false;
        var results = new[]
        {
            Send(PitCommandTireCompound, compoundId),
            Send(PitCommandLf, 0),
            Send(PitCommandRf, 0),
            Send(PitCommandLr, 0),
            Send(PitCommandRr, 0)
        };
        return results.All(result => result);
    }

    private bool Send(int command, int parameter) =>
        SendNotifyMessage(new IntPtr(HwndBroadcast), _broadcastMessage,
            new IntPtr(MakeLong(BroadcastPitCommand, command)), new IntPtr(parameter));

    internal static int MakeLong(int low, int high) => (low & 0xffff) | (high << 16);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SendNotifyMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}

internal sealed record PitCommandAuditEntry(
    DateTimeOffset TimestampUtc,
    string Outcome,
    string? TireCategory,
    int? CompoundId,
    bool CommandSent);

internal sealed class PitCommandAuditStore(string path)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<bool> AppendAsync(PitCommandAuditEntry entry)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.AppendAllTextAsync(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally { _gate.Release(); }
    }
}
