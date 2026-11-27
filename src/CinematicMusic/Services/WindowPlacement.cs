using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using static CinematicMusic.Interop.NativeMethods;

namespace CinematicMusic.Services;

/// <summary>
/// Places borderless windows on exact physical-pixel monitor rectangles.
/// Using SetWindowPos with physical pixels avoids WPF's DIP math being wrong on
/// mixed-DPI setups (e.g. a 4K monitor at 150 % next to a 1080p monitor at 100 %).
/// </summary>
public static class WindowPlacement
{
    public static void Place(Window window, Int32Rect bounds)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        try
        {
            // Windows 11 rounds window corners; fullscreen visuals should reach the true screen corners.
            var pref = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { /* Windows 10: attribute not supported */ }
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_FRAMECHANGED;
        // First call may cross a DPI boundary (WM_DPICHANGED resizes the window);
        // the second call pins the exact rectangle at the new DPI.
        SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
        SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags));
    }

    /// <summary>Invokes <paramref name="onChange"/> on WM_DISPLAYCHANGE (resolution/monitor changes).</summary>
    public static void HookDisplayChange(Window window, Action onChange)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WM_DISPLAYCHANGE) onChange();
            return IntPtr.Zero;
        });
    }
}

/// <summary>Hides the mouse cursor over a window after a few seconds without movement.</summary>
public sealed class CursorHider
{
    private readonly FrameworkElement _element;
    private readonly DispatcherTimer _timer;
    private Point _last;

    public CursorHider(FrameworkElement element)
    {
        _element = element;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (Enabled) _element.Cursor = Cursors.None;
        };
        element.MouseMove += (_, e) =>
        {
            var p = e.GetPosition(element);
            if ((p - _last).Length < 2) return;
            _last = p;
            _element.Cursor = null;
            _timer.Stop();
            _timer.Start();
            Activity?.Invoke(this, EventArgs.Empty);
        };
        element.MouseLeave += (_, _) => _timer.Stop();
    }

    public bool Enabled { get; set; } = true;

    /// <summary>Raised when the user moves the mouse (used to reveal subtle controls).</summary>
    public event EventHandler? Activity;

    public void Kick()
    {
        _timer.Stop();
        _timer.Start();
    }
}
