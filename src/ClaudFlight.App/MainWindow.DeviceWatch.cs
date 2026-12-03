using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using ClaudFlight.Core.Devices;

namespace ClaudFlight.App;

/// <summary>Picks up devices plugged in or unplugged while the app is running, so they appear on
/// every tab (Live Monitor, Calibration, Mappings, Layout) without clicking "Refresh Devices".</summary>
public partial class MainWindow
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDevNodesChanged = 0x0007;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;

    /// <summary>Windows sends a burst of messages as a device's parts appear one by one, and
    /// DirectInput sees a new joystick a moment after Windows does; wait for both before looking.</summary>
    private readonly DispatcherTimer _deviceSettleTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private string? _deviceFingerprint;

    private void StartDeviceWatch()
    {
        _deviceFingerprint = AttachedDevices.Fingerprint();
        _deviceSettleTimer.Tick += DeviceSettleTimer_Tick;
        HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle())?.AddHook(DeviceChangeHook);
    }

    private void StopDeviceWatch() => _deviceSettleTimer.Stop();

    private IntPtr DeviceChangeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange && (int)wParam is DbtDevNodesChanged or DbtDeviceArrival or DbtDeviceRemoveComplete && !_isExiting)
        {
            _deviceSettleTimer.Stop();
            _deviceSettleTimer.Start();
        }
        return IntPtr.Zero;
    }

    private void DeviceSettleTimer_Tick(object? sender, EventArgs e)
    {
        // A dialog or message box may be showing the current devices: try again once it's closed.
        if (ComponentDispatcher.IsThreadModal || OwnedWindows.Count > 0 || !IsWindowEnabled(new WindowInteropHelper(this).Handle)) return;
        _deviceSettleTimer.Stop();

        // Plugging in a USB stick or headset also gets here; only rebuild when an input device changed.
        var now = AttachedDevices.Fingerprint();
        if (now == _deviceFingerprint) return;
        _deviceFingerprint = now;
        RefreshDevices();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hWnd);
}
