using System;
using System.Drawing;
using System.Windows.Forms;

namespace SharedUi
{
    internal static class WindowLayout
    {
        // WinForms 完成自动缩放后，再按当前显示器的工作区和字体排列控件。
        internal static void Configure(Form form, Size minimum, Action layout)
        {
            bool updating = false;
            void RefreshLayout(bool fit)
            {
                if (updating || form.IsDisposed || form.Disposing || form.WindowState == FormWindowState.Minimized) return;
                updating = true;
                form.SuspendLayout();
                try
                {
                    if (fit)
                    {
                        var area = Screen.FromControl(form).WorkingArea;
                        form.MinimumSize = Limit(form.LogicalToDeviceUnits(minimum), area.Size);
                        if (form.WindowState == FormWindowState.Normal)
                            form.Bounds = Constrain(form.Bounds, area);
                    }
                    layout();
                }
                finally { form.ResumeLayout(true); updating = false; }
            }

            form.Load += (_, _) => RefreshLayout(true);
            form.ClientSizeChanged += (_, _) => { if (form.IsHandleCreated) RefreshLayout(false); };
            form.ResizeEnd += (_, _) => RefreshLayout(true);
            form.DpiChanged += (_, _) => form.BeginInvoke(() => RefreshLayout(true));
        }

        private static Size Limit(Size size, Size limit) =>
            new Size(Math.Min(size.Width, limit.Width), Math.Min(size.Height, limit.Height));

        internal static Rectangle Constrain(Rectangle bounds, Rectangle area)
        {
            var size = Limit(bounds.Size, area.Size);
            return new Rectangle(Math.Clamp(bounds.X, area.Left, area.Right - size.Width),
                Math.Clamp(bounds.Y, area.Top, area.Bottom - size.Height), size.Width, size.Height);
        }
    }
}
