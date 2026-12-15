using MainClient.Views;
using MainClient.Interop;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static class WindowShellTest
{
    private const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3;
    private const int HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10;
    private const int DWMWA_CLOAK = 13;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    internal static void Verify(MainWindow window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var bar = window.TitleBar;
        void Flush()
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (window.IsVisible) window.UpdateLayout();
        }

        IntPtr PointAt(FrameworkElement element, double? x = null)
        {
            var p = element.PointToScreen(new Point(x ?? element.ActualWidth / 2, element.ActualHeight / 2));
            return (IntPtr)(((int)p.X & 0xFFFF) | ((int)p.Y << 16));
        }

        int Hit(FrameworkElement element, double? x = null) =>
            (int)SendMessage(handle, WM_NCHITTEST, IntPtr.Zero, PointAt(element, x));

        void Invoke(Button button)
        {
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            Flush();
        }

        void Require(bool result, string description)
        {
            if (!result) throw new InvalidOperationException($"Window check failed: {description}, state={window.WindowState}");
        }

        void VerifyCaption(Control button, string expected)
        {
            Require(AutomationProperties.GetName(button) == expected && Equals(button.ToolTip, expected),
                $"{button.Name} accessible name and tooltip should be {expected}");
        }

        void VerifyTypeface(FontFamily font, FontWeight weight, string expected)
        {
            var typeface = new Typeface(font, FontStyles.Normal, weight, FontStretches.Normal);
            Require(typeface.TryGetGlyphTypeface(out var face), $"font resolution {font.Source}");
            Require(face.FontUri.Scheme == "pack" &&
                face.FontUri.AbsolutePath.EndsWith(expected, StringComparison.OrdinalIgnoreCase) &&
                face.CharacterToGlyphMap.ContainsKey('露'), $"unexpected font: {face.FontUri}");
        }

        VerifyTypeface(window.PageTitle.FontFamily, window.PageTitle.FontWeight, "SourceHanSansCN-Bold.otf");
        VerifyTypeface(window.LogBox.FontFamily, window.LogBox.FontWeight, "SourceHanSansCN-Regular.otf");

        // 只给测试实例发窗口消息，避免向用户的前台窗口发送按键或移动鼠标。
        var cloak = 1;
        DwmSetWindowAttribute(handle, DWMWA_CLOAK, ref cloak, sizeof(int));
        Require(Hit(bar) == HTCAPTION, "caption drag region");
        Require(Hit(window.WindowSurface, 2) == HTLEFT, "resize border");
        foreach (var control in new FrameworkElement[] { bar.Pin, bar.Minimize, bar.Maximize, bar.Close })
            Require(Hit(control) == HTCLIENT, $"caption button {control.Name}");
        VerifyCaption(bar.Pin, "窗口置顶");
        VerifyCaption(bar.Minimize, "最小化");
        VerifyCaption(bar.Maximize, "最大化");
        VerifyCaption(bar.Close, "关闭");
        var toggle = (IToggleProvider)new ToggleButtonAutomationPeer(bar.Pin).GetPattern(PatternInterface.Toggle);
        toggle.Toggle();
        Flush();
        Require(window.Topmost, "pin");
        VerifyCaption(bar.Pin, "取消置顶");
        toggle.Toggle();
        Flush();
        Require(!window.Topmost, "unpin");
        VerifyCaption(bar.Pin, "窗口置顶");

        Invoke(bar.Maximize);
        Require(window.WindowState == WindowState.Maximized, "maximize");
        VerifyCaption(bar.Maximize, "还原");
        var surface = window.WindowSurface;
        var top = surface.PointToScreen(new Point());
        var end = surface.PointToScreen(new Point(surface.ActualWidth, surface.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(surface);
        var area = WindowWorkArea.GetBoundsInPixels(window);
        Console.WriteLine($"Maximized bounds {top} - {end}, DPI={dpi.PixelsPerInchX}, work area={area}");
        Require(!area.IsEmpty && Math.Abs(top.X - area.Left) <= 1 && Math.Abs(top.Y - area.Top) <= 1 &&
                Math.Abs(end.X - area.Right) <= 1 && Math.Abs(end.Y - area.Bottom) <= 1, "maximized work area");
        Require(Hit(bar) == HTCAPTION && Hit(bar.Close) == HTCLIENT, "maximized caption and buttons");
        Invoke(bar.Maximize);
        Require(window.WindowState == WindowState.Normal, "restore");
        VerifyCaption(bar.Maximize, "最大化");
        SendMessage(handle, WM_NCLBUTTONDBLCLK, (IntPtr)HTCAPTION, PointAt(bar));
        Flush();
        Require(window.WindowState == WindowState.Maximized, "double-click maximize");
        SendMessage(handle, WM_NCLBUTTONDBLCLK, (IntPtr)HTCAPTION, PointAt(bar));
        Flush();
        Require(window.WindowState == WindowState.Normal, "double-click restore");
        Invoke(bar.Minimize);
        Require(window.WindowState == WindowState.Minimized, "minimize");
        SystemCommands.RestoreWindow(window);
        Flush();
        Require(window.WindowState == WindowState.Normal, "restore from minimized");
        Invoke(bar.Close);
        Require(!window.IsVisible, "close");
        Console.WriteLine("Bundled fonts, chrome hit testing, pin, maximize, restore, double-click, minimize and close passed.");
    }
}
