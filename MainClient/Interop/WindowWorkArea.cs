using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MainClient.Interop;

// WindowChrome 会把最大化时屏幕外的系统缩放边框也算进客户区。
internal static class WindowWorkArea
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    internal static Rect GetBoundsInPixels(Window window)
    {
        const uint MONITOR_DEFAULTTONEAREST = 2;
        var monitor = MonitorFromWindow(new WindowInteropHelper(window).Handle, MONITOR_DEFAULTTONEAREST);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return Rect.Empty;
        var r = info.Work;
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static Thickness GetInsets(Window window)
    {
        if (window.WindowState != WindowState.Maximized || PresentationSource.FromVisual(window) == null)
            return default;

        var bounds = GetBoundsInPixels(window);
        if (bounds.IsEmpty) return default;
        var start = window.PointFromScreen(bounds.TopLeft);
        var end = window.PointFromScreen(bounds.BottomRight);
        return new Thickness(Math.Max(0, start.X), Math.Max(0, start.Y),
            Math.Max(0, window.ActualWidth - end.X), Math.Max(0, window.ActualHeight - end.Y));
    }
}
