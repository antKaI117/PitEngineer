using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;

namespace RaceEngineer.App;

/// <summary>
/// Passive radio subtitles shown over the simulator. The window never accepts
/// focus or pointer input and receives only already validated engineer wording.
/// </summary>
public partial class RadioSubtitleOverlay : Window
{
    internal sealed record Layout(double Left, double Top, double Width, double Scale);

    private const int ExtendedStyleIndex = -20;
    private const int TransparentStyle = 0x00000020;
    private const int ToolWindowStyle = 0x00000080;
    private const int NoActivateStyle = 0x08000000;
    private const uint DefaultNearestMonitor = 2;
    private readonly DispatcherTimer _hideTimer;
    private double? _savedLeft;
    private double? _savedTop;
    private double? _savedWidth;
    private double _scale = 1;
    private bool _editingLayout;

    public RadioSubtitleOverlay()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(6)
        };
        _hideTimer.Tick += (_, _) => HideSubtitle();
        SourceInitialized += (_, _) => ApplyPassiveWindowStyles();
    }

    internal void ApplyLayout(double? left, double? top, double? width, double scale)
    {
        _savedLeft = IsFinite(left) ? left : null;
        _savedTop = IsFinite(top) ? top : null;
        _savedWidth = IsFinite(width) ? Math.Clamp(width!.Value, 420, 1200) : null;
        ApplyScale(scale);
    }

    internal void BeginLayoutEdit(bool english)
    {
        _editingLayout = true;
        _hideTimer.Stop();
        ConfigurationHint.Visibility = Visibility.Visible;
        ConfigurationHintText.Text = english
            ? "Drag to move · mouse wheel to scale · save in the app"
            : "拖动可移位 · 滚轮可缩放 · 回到 App 保存";
        SpeakerText.Text = english ? "ENGINEER" : "工程师";
        MessageText.Text = english
            ? "Move and scale this radio subtitle."
            : "拖动并缩放这条无线电字幕。";
        Cursor = Cursors.SizeAll;
        Opacity = 0;
        if (!IsVisible) Show();
        UpdateLayout();
        if (!ApplySavedPosition()) PositionOverSimulator();
        ApplyInteractiveWindowStyles();
        Opacity = 1;
        Activate();
    }

    internal Layout EndLayoutEdit()
    {
        _savedLeft = Left;
        _savedTop = Top;
        _savedWidth = Width;
        LeaveLayoutEdit();
        return new Layout(Left, Top, Width, _scale);
    }

    internal void CancelLayoutEdit()
    {
        LeaveLayoutEdit();
    }

    private void LeaveLayoutEdit()
    {
        _editingLayout = false;
        ConfigurationHint.Visibility = Visibility.Collapsed;
        Cursor = Cursors.Arrow;
        ApplyPassiveWindowStyles();
        Hide();
    }

    internal void ResetLayout()
    {
        _savedLeft = null;
        _savedTop = null;
        _savedWidth = null;
        ApplyScale(1);
        if (IsVisible)
        {
            UpdateLayout();
            PositionOverSimulator();
        }
    }

    public void ShowSubtitle(string message, bool english)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowSubtitle(message, english));
            return;
        }

        SpeakerText.Text = english ? "ENGINEER" : "工程师";
        MessageText.Text = message.Trim();
        _hideTimer.Stop();
        _hideTimer.Interval = DisplayDuration(message);

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
            if (!ApplySavedPosition()) PositionOverSimulator();
            Opacity = 1;
        }
        else
        {
            if (!ApplySavedPosition()) PositionOverSimulator();
        }

        if (!_editingLayout) _hideTimer.Start();
    }

    public void HideSubtitle()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(HideSubtitle);
            return;
        }
        _hideTimer.Stop();
        Hide();
    }

    public void Shutdown()
    {
        _hideTimer.Stop();
        Close();
    }

    internal static TimeSpan DisplayDuration(string message)
    {
        var milliseconds = Math.Clamp(4000 + message.Trim().Length * 38, 4500, 10000);
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private void ApplyPassiveWindowStyles()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var styles = GetWindowLong(handle, ExtendedStyleIndex);
        SetWindowLong(handle, ExtendedStyleIndex,
            styles | TransparentStyle | ToolWindowStyle | NoActivateStyle);
    }

    private void ApplyInteractiveWindowStyles()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var styles = GetWindowLong(handle, ExtendedStyleIndex);
        SetWindowLong(handle, ExtendedStyleIndex,
            (styles | ToolWindowStyle) & ~TransparentStyle & ~NoActivateStyle);
    }

    private void OverlayMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_editingLayout || e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void OverlayMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_editingLayout) return;
        var oldScale = _scale;
        var newScale = Math.Clamp(oldScale + (e.Delta > 0 ? 0.05 : -0.05), 0.75, 1.5);
        if (Math.Abs(newScale - oldScale) < 0.001) return;
        var centerX = Left + Width / 2;
        ApplyScale(newScale);
        Width = Math.Clamp(Width * newScale / oldScale, 420, 1200);
        Left = centerX - Width / 2;
        e.Handled = true;
    }

    private void ApplyScale(double scale)
    {
        _scale = double.IsFinite(scale) ? Math.Clamp(scale, 0.75, 1.5) : 1;
        SpeakerText.FontSize = 10 * _scale;
        MessageText.FontSize = 18 * _scale;
        MessageText.LineHeight = 24 * _scale;
        ConfigurationHintText.FontSize = 11 * _scale;
    }

    private bool ApplySavedPosition()
    {
        if (!IsFinite(_savedLeft) || !IsFinite(_savedTop)) return false;
        var width = _savedWidth is double savedWidth ? Math.Clamp(savedWidth, 420, 1200) : Width;
        var left = _savedLeft!.Value;
        var top = _savedTop!.Value;
        var virtualRight = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        if (left + 80 < SystemParameters.VirtualScreenLeft || left > virtualRight - 80 ||
            top + 30 < SystemParameters.VirtualScreenTop || top > virtualBottom - 30)
            return false;
        Width = width;
        Left = left;
        Top = top;
        return true;
    }

    private void PositionOverSimulator()
    {
        var overlayHandle = new WindowInteropHelper(this).Handle;
        var targetHandle = FindSimulatorWindow();
        var monitor = MonitorFromWindow(targetHandle != IntPtr.Zero ? targetHandle : overlayHandle,
            DefaultNearestMonitor);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        var dpi = overlayHandle == IntPtr.Zero ? 96u : GetDpiForWindow(overlayHandle);
        if (dpi == 0) dpi = 96;
        var scale = 96d / dpi;
        var monitorWidth = (info.Monitor.Right - info.Monitor.Left) * scale;
        var baseWidth = Math.Clamp(monitorWidth * 0.58, 520, 860);
        var desiredWidth = Math.Clamp(baseWidth * _scale, 420, 1200);
        Width = desiredWidth;
        Left = info.Monitor.Left * scale + (monitorWidth - desiredWidth) / 2;
        Top = info.Monitor.Bottom * scale - Math.Max(ActualHeight, 54) - 56;
    }

    private static IntPtr FindSimulatorWindow()
    {
        foreach (var name in new[] { "iRacingSim64DX11", "iRacingSim64", "iRacingSim" })
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        var handle = process.MainWindowHandle;
                        if (handle != IntPtr.Zero) return handle;
                    }
                }
            }
            catch (InvalidOperationException) { }
        }
        return IntPtr.Zero;
    }

    private static bool IsFinite(double? value) => value is double number && double.IsFinite(number);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr window, int index, int newLong);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
