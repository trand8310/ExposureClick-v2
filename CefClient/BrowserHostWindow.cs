using System;
using System.Drawing;
using System.Windows.Forms;

namespace CefClient
{
    // CefSharp.WinForms 需要窗口句柄；后台窗口透明且不抢占焦点。
    internal sealed class BrowserHostWindow : Form
    {
        private readonly bool hidden;
        private readonly Label addressLabel;
        private Control browserControl;
        private bool fitting;
        private Size screenSize;
        private bool mobile;

        internal BrowserHostWindow(bool hidden)
        {
            this.hidden = hidden;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.Manual;
            // 透明窗口及其子窗口首次绘制时也不能覆盖桌面。用整个虚拟桌面的下边界，兼容多屏和负坐标。
            Location = hidden ? HiddenLocation() : Screen.PrimaryScreen.WorkingArea.Location;
            Text = "BrowserHostWindow";
            ShowInTaskbar = !hidden;
            if (!hidden)
            {
                addressLabel = new Label
                {
                    BackColor = SystemColors.ControlLightLight,
                    Dock = DockStyle.Top,
                    Height = 28,
                    Padding = new Padding(3, 4, 0, 0),
                    AutoEllipsis = true,
                    Text = string.Empty
                };
                Controls.Add(addressLabel);
                addressLabel.SizeChanged += (sender, e) => FitToBrowser();
            }
            Shown += (sender, e) => FitToBrowser();
            DpiChanged += (_, _) => BeginInvoke(() =>
            {
                if (hidden) Location = HiddenLocation();
                ApplyViewport();
            });
            if (hidden) Opacity = 0;
        }

        private static Point HiddenLocation() => new Point(0, SystemInformation.VirtualScreen.Bottom + 64);

        internal void ShowBrowser(Size viewport, bool isMobile, float scaleFactor)
        {
            // Load 时边框和 DPI 已确定，窗口尚未可见。先让 FitToBrowser 同步宿主尺寸。
            Load += (_, _) =>
            {
                var frame = Size - ClientSize;
                var width = isMobile ? viewport.Width : (viewport.Width - frame.Width / scaleFactor) / scaleFactor;
                var height = isMobile ? viewport.Height - frame.Height / scaleFactor
                    : (viewport.Height - frame.Height / scaleFactor) / scaleFactor;
                browserControl.ClientSize = new Size(
                    (int)Math.Ceiling(width * scaleFactor), (int)Math.Ceiling(height * scaleFactor));
                // Windows 创建句柄时可能调整手动指定的位置，在首次显示前复核。
                if (hidden) Location = HiddenLocation();
            };
            Show();
        }

        // 移动端输入是 CSS 尺寸，桌面输入是物理分辨率。以宿主当前的 DPI 为准。
        internal void SetViewport(Size size, bool isMobile)
        {
            screenSize = size;
            mobile = isMobile;
            browserControl.Dock = DockStyle.Fill;
            browserControl.BringToFront();
            ApplyViewport();
        }

        private void ApplyViewport()
        {
            if (screenSize.IsEmpty || IsDisposed || Disposing || WindowState != FormWindowState.Normal) return;
            if (addressLabel != null)
                addressLabel.Height = Math.Max(LogicalToDeviceUnits(28), Font.Height + LogicalToDeviceUnits(8));
            var frame = Size - ClientSize;
            var target = mobile ? LogicalToDeviceUnits(screenSize) : screenSize;
            var size = new Size(mobile ? target.Width + frame.Width : target.Width,
                target.Height + (addressLabel?.Height ?? 0));
            var bounds = new Rectangle(Location, size);
            Bounds = hidden ? bounds : SharedUi.WindowLayout.Constrain(bounds, Screen.FromControl(this).WorkingArea);
        }

        protected override bool ShowWithoutActivation { get { return hidden || base.ShowWithoutActivation; } }
        internal void AttachBrowser(Control browser)
        {
            if (browser == null) throw new System.ArgumentNullException(nameof(browser));
            if (browserControl != null) throw new System.InvalidOperationException("每个宿主只能承载一个浏览器。");
            browserControl = browser;
            browser.Dock = DockStyle.None;
            browser.SizeChanged += (sender, e) => FitToBrowser();
            Controls.Add(browser);
            FitToBrowser();
        }

        // 客户区按控件实际大小计算；WinForms 自动处理边框、标题栏及 DPI 缩放。
        private void FitToBrowser()
        {
            if (!screenSize.IsEmpty || browserControl == null || fitting || IsDisposed || Disposing) return;
            fitting = true;
            try
            {
                var location = new Point(0, addressLabel == null ? 0 : addressLabel.Bottom);
                if (browserControl.Location != location) browserControl.Location = location;
                var size = new Size(browserControl.Right, browserControl.Bottom);
                if (ClientSize != size) ClientSize = size;
            }
            finally { fitting = false; }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal string AddressText { set { if (addressLabel != null) addressLabel.Text = value; } }
    }
}
