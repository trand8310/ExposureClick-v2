using System;
using System.Windows;
using System.Windows.Controls;

namespace MainClient.Controls;

// 两个设置组共用一行，宽度不足时按原顺序上下排列。
public sealed class SettingsPanel : Panel
{
    public double FirstColumnRatio { get; set; } = .5;
    public double FirstColumnMinWidth { get; set; }
    private const double Gap = 10;
    private const double Breakpoint = 640;

    private double FirstWidth(double width) => Math.Max(FirstColumnMinWidth, (width - Gap) * FirstColumnRatio);

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 840 : available.Width;
        bool stacked = width < Breakpoint;
        double first = FirstWidth(width);
        double height = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var columnWidth = i == 0 ? first : width - Gap - first;
            child.Measure(new Size(stacked ? width : columnWidth, double.PositiveInfinity));
            height = stacked ? height + (i == 0 ? 0 : Gap) + child.DesiredSize.Height
                             : Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double split = FirstWidth(size.Width);
        double y = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (size.Width < Breakpoint)
            {
                child.Arrange(new Rect(0, y, size.Width, child.DesiredSize.Height));
                y += child.DesiredSize.Height + Gap;
            }
            else
            {
                double x = i == 0 ? 0 : split + Gap;
                child.Arrange(new Rect(x, 0, i == 0 ? split : size.Width - x, size.Height));
            }
        }
        return size;
    }
}
