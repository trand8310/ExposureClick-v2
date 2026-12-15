using MainClient.Services;
using System;
using System.Windows;
using System.Windows.Interop;

namespace MainClient.Interop;

// 只在窗口句柄有效期间订阅 WM_COPYDATA，业务处理由 CefInbox 的队列完成。
internal sealed class CefWindowBridge(TaskRuntime runtime) : IDisposable
{
    private HwndSource source;

    public void Attach(Window window, string handoff)
    {
        source = (HwndSource)PresentationSource.FromVisual(window);
        source.AddHook(WindowMessage);
        source.DpiChanged += OnDpiChanged;
        runtime.Attach(source.Handle, action => window.Dispatcher.BeginInvoke(action), handoff);
    }

    private void OnDpiChanged(object sender, HwndDpiChangedEventArgs e) =>
        runtime.UpdateScaleFactor(e.NewDpi.DpiScaleX);

    private IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_COPYDATA = 0x004A;
        if (msg != WM_COPYDATA) return IntPtr.Zero;
        handled = true;
        return runtime.Inbox.Receive(lParam) ? new IntPtr(1) : IntPtr.Zero;
    }

    public void Dispose()
    {
        if (source != null && !source.IsDisposed)
        {
            source.DpiChanged -= OnDpiChanged;
            source.RemoveHook(WindowMessage);
        }
        source = null;
    }
}
