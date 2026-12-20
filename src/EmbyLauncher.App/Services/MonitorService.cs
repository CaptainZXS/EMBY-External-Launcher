using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Win32 monitor helpers for the always-fullscreen application window:
/// remembers the last monitor, applies true full-monitor maximize bounds and
/// keeps the window from restoring into a small window.
/// </summary>
internal static class MonitorService
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static string? GetMonitorDevice(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var info = GetInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest));
        return info is { DeviceName.Length: > 0 } ? info.Value.DeviceName : null;
    }

    private static MonitorInfoEx? GetInfo(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return null;
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = string.Empty };
        return GetMonitorInfo(monitor, ref info) ? info : null;
    }

    private static System.Windows.Rect? FindMonitorRect(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return null;
        System.Windows.Rect? found = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref NativeRect _, IntPtr _) =>
        {
            var info = GetInfo(monitor);
            if (info is not null &&
                string.Equals(info.Value.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                var r = info.Value.Monitor;
                found = new System.Windows.Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Move the window to a monitor (pixel coordinates) before maximizing.</summary>
    public static void MoveToMonitor(Window window, string? deviceName)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || FindMonitorRect(deviceName) is not { } rect) return;
        SetWindowPos(hwnd, IntPtr.Zero, (int)rect.Left, (int)rect.Top,
            (int)rect.Width, (int)rect.Height, SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    /// <summary>
    /// HwndSource hook. When Windows maximizes the borderless window, make the
    /// maximized bounds cover the whole monitor instead of only the work area,
    /// and lock the tracking size to the monitor so it cannot be resized down.
    /// </summary>
    public static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo) return IntPtr.Zero;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = GetInfo(monitor);
        if (info is null) return IntPtr.Zero;

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var m = info.Value.Monitor;
        var w = info.Value.Work;
        var width = Math.Abs(m.Right - m.Left);
        var height = Math.Abs(m.Bottom - m.Top);
        mmi.MaxPosition.X = Math.Abs(w.Left - m.Left);
        mmi.MaxPosition.Y = Math.Abs(w.Top - m.Top);
        mmi.MaxSize.X = width;
        mmi.MaxSize.Y = height;
        mmi.MaxTrackSize.X = width;
        mmi.MaxTrackSize.Y = height;
        mmi.MinTrackSize.X = Math.Min(mmi.MinTrackSize.X, width);
        mmi.MinTrackSize.Y = Math.Min(mmi.MinTrackSize.Y, height);
        Marshal.StructureToPtr(mmi, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }
}

