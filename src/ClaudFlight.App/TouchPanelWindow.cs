using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ClaudFlight.Core.Models;
using ClaudFlight.Core.Profiles;
using ClaudFlight.Core.TouchPanels;

namespace ClaudFlight.App;

/// <summary>A touch panel on its screen: full screen with no frame, or a window that can be moved
/// and sized. Touching it never takes focus from the game, which matters most for a full-screen
/// game (losing focus can minimise it):
/// - the window is never activated (WS_EX_NOACTIVATE, and no to WM_MOUSEACTIVATE/WM_POINTERACTIVATE);
/// - touches are read straight from Windows' pointer messages and handled here, so Windows never
///   turns them into mouse clicks - the mouse pointer stays where it is, on the game, and no click
///   lands outside the game;
/// - Windows' touch extras (ripples, press-and-hold right-click) are switched off for the window.
/// The mouse still works on it as normal, for a panel in a window beside the game.</summary>
internal sealed class TouchPanelWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int WmPointerUpdate = 0x0245;
    private const int WmPointerDown = 0x0246;
    private const int WmPointerUp = 0x0247;
    private const int WmPointerActivate = 0x024B;
    private const int WmPointerCaptureChanged = 0x024C;
    private const int PaNoActivate = 3;
    private const int PointerFlagInContact = 0x0004;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private readonly TouchPanelView _view = new();
    private TouchPanelLayout _layout;
    private TouchPanelDevice _device;
    private bool _positioning;

    public TouchPanelWindow(TouchPanelLayout layout, TouchPanelDevice device, TouchPanelPlacement placement)
    {
        _layout = layout;
        _device = device;
        Placement = placement;
        LayoutId = layout.Id;
        Title = layout.Name;
        ShowActivated = false;
        ShowInTaskbar = false;
        Content = _view;
        Width = 800;
        Height = 480;
        _view.Show(layout, device);

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExNoActivate);
            TurnOffTouchFeedback(handle);
            HwndSource.FromHwnd(handle)?.AddHook(WndProc);
            Position();
        };
        LocationChanged += (_, _) => RememberBounds();
        SizeChanged += (_, _) => RememberBounds();
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            _device.ReleaseAll(_layout);
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        ApplyFrame();
    }

    public Guid LayoutId { get; }

    public TouchPanelPlacement Placement { get; private set; }

    /// <summary>Shows the layout again after it's been edited.</summary>
    public void ShowLayout(TouchPanelLayout layout, TouchPanelDevice device)
    {
        _layout = layout;
        _device = device;
        Title = layout.Name;
        _view.Show(layout, device);
    }

    /// <summary>Moves the panel to where placement says (another screen, full screen or not, on top or not).</summary>
    public void ApplyPlacement(TouchPanelPlacement placement)
    {
        Placement = placement;
        ApplyFrame();
        Position();
    }

    private void ApplyFrame()
    {
        _positioning = true;
        WindowStyle = Placement.FullScreen ? WindowStyle.None : WindowStyle.ToolWindow;
        ResizeMode = Placement.FullScreen ? ResizeMode.NoResize : ResizeMode.CanResize;
        Topmost = Placement.AlwaysOnTop;
        _positioning = false;
    }

    /// <summary>The screen the placement names, or the main one if that screen isn't there.</summary>
    private System.Windows.Forms.Screen TargetScreen() =>
        System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == Placement.Screen)
        ?? System.Windows.Forms.Screen.PrimaryScreen
        ?? System.Windows.Forms.Screen.AllScreens[0];

    private void Position()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        _positioning = true;
        try
        {
            var screen = TargetScreen();
            if (Placement.FullScreen)
            {
                // Screen and SetWindowPos both use this process's pixels, so the window lands
                // exactly on the screen whatever its scaling.
                var b = screen.Bounds;
                SetWindowPos(handle, 0, b.X, b.Y, b.Width, b.Height, SwpNoZOrder | SwpNoActivate);
            }
            else if (Placement.Bounds is [var left, var top, var width, var height] && IsOnAScreen(left, top, width, height))
            {
                Left = left;
                Top = top;
                Width = width;
                Height = height;
            }
            else
            {
                if (Width > 2000 || Height > 2000) { Width = 800; Height = 480; }
                var area = screen.WorkingArea;
                SetWindowPos(handle, 0, area.X + 40, area.Y + 40, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
        }
        finally
        {
            _positioning = false;
        }
        if (!Placement.FullScreen) RememberBounds();
    }

    /// <summary>True if a window here would be at least partly on some screen (WPF units).</summary>
    private bool IsOnAScreen(double left, double top, double width, double height)
    {
        var scale = VisualTreeHelperDpi();
        var rect = new System.Drawing.Rectangle((int)(left * scale), (int)(top * scale), (int)(width * scale), (int)(height * scale));
        return System.Windows.Forms.Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect));
    }

    private double VisualTreeHelperDpi() => System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void RememberBounds()
    {
        if (_positioning || Placement.FullScreen || !IsLoaded || WindowState != WindowState.Normal) return;
        Placement.Bounds = [Left, Top, ActualWidth, ActualHeight];
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Position);

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmMouseActivate:
                handled = true;
                return MaNoActivate;
            case WmPointerActivate:
                handled = true;
                return PaNoActivate;
            case WmPointerDown or WmPointerUpdate or WmPointerUp or WmPointerCaptureChanged:
                // Handled here and never passed on, so Windows makes no mouse input out of it.
                handled = true;
                var pointerId = (uint)(wParam & 0xFFFF);
                var flags = (int)((wParam >> 16) & 0xFFFF);
                var screen = new Point((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                if (msg == WmPointerDown) _view.PointerDown(pointerId, screen);
                else if (msg == WmPointerUpdate && (flags & PointerFlagInContact) != 0) _view.PointerMove(pointerId, screen);
                else if (msg is WmPointerUp or WmPointerCaptureChanged) _view.PointerUp(pointerId);
                return 0;
        }
        return 0;
    }

    /// <summary>No touch ripples, press-and-hold right-click or tap/double-tap visuals on this window.</summary>
    private static void TurnOffTouchFeedback(nint handle)
    {
        // FEEDBACK_TOUCH_CONTACTVISUALIZATION, _TOUCH_TAP, _TOUCH_DOUBLETAP, _TOUCH_PRESSANDHOLD,
        // _TOUCH_RIGHTTAP, _GESTURE_PRESSANDTAP
        foreach (var feedback in new[] { 1, 7, 8, 9, 10, 11 })
        {
            var off = 0;
            SetWindowFeedbackSetting(handle, feedback, 0, sizeof(int), ref off);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowFeedbackSetting(nint hwnd, int feedback, uint flags, uint size, ref int configuration);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
