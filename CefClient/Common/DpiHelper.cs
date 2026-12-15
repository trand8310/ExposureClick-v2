

namespace CefClient.Common
{
    using System;
    using System.Runtime.InteropServices;

    public static class DpiHelper
    {
        private const int MDT_EFFECTIVE_DPI = 0;

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(
            IntPtr hmonitor,
            int dpiType,
            out uint dpiX,
            out uint dpiY);

        [DllImport("User32.dll")]
        private static extern IntPtr MonitorFromWindow(
            IntPtr hwnd,
            uint dwFlags);

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        /// <summary>
        /// 获取窗口当前所在显示器的 DPI
        /// </summary>
        public static uint GetWindowDpi(IntPtr hwnd)
        {
            IntPtr monitor = MonitorFromWindow(
                hwnd,
                MONITOR_DEFAULTTONEAREST);

            if (monitor == IntPtr.Zero)
                return 96;

            int result = GetDpiForMonitor(
                monitor,
                MDT_EFFECTIVE_DPI,
                out uint dpiX,
                out uint dpiY);

            if (result != 0)
                return 96;

            return dpiX;
        }

        /// <summary>
        /// 获取 Windows 显示缩放比例
        /// 100%=1.0
        /// 125%=1.25
        /// 150%=1.5
        /// 200%=2.0
        /// </summary>
        public static double GetScaleFactor(IntPtr hwnd)
        {
            uint dpi = GetWindowDpi(hwnd);

            return dpi / 96.0;
        }

        /// <summary>
        /// 获取 Windows 显示缩放百分比
        /// </summary>
        public static int GetScalePercent(IntPtr hwnd)
        {
            return (int)Math.Round(GetScaleFactor(hwnd) * 100);
        }
    }
}
