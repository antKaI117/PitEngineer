using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RaceEngineer.App;

public sealed class GlobalPttHook : IDisposable
{
    private readonly HookProc _proc;
    private IntPtr _hook;
    private bool _down;
    public bool IsDown => _down;
    public int VirtualKey { get; set; }
    public event Action? Pressed;
    public event Action? Released;
    public GlobalPttHook(int virtualKey) { VirtualKey = virtualKey; _proc = Callback; }
    public void Install()
    {
        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule!;
        _hook = SetWindowsHookEx(13, _proc, GetModuleHandle(module.ModuleName), 0);
        if (_hook == IntPtr.Zero) throw new InvalidOperationException("Unable to install global PTT hook.");
    }
    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Marshal.ReadInt32(lParam) == VirtualKey)
        {
            var message = wParam.ToInt32();
            if ((message == 0x100 || message == 0x104) && !_down) { _down = true; Pressed?.Invoke(); }
            else if ((message == 0x101 || message == 0x105) && _down) { _down = false; Released?.Invoke(); }
            return (IntPtr)1;
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }
    public void Dispose() { if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string? name);
}
