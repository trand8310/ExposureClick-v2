using System.Windows;
using System.Windows.Controls;

namespace MainClient.Controls;

public partial class WindowTitleBar : UserControl
{
    public WindowTitleBar() => InitializeComponent();

    private void MinimizeClick(object sender, RoutedEventArgs e) =>
        SystemCommands.MinimizeWindow(Window.GetWindow(this));

    private void MaximizeClick(object sender, RoutedEventArgs e)
    {
        var window = Window.GetWindow(this);
        if (window.WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(window);
        else
            SystemCommands.MaximizeWindow(window);
    }

    private void CloseClick(object sender, RoutedEventArgs e) =>
        SystemCommands.CloseWindow(Window.GetWindow(this));
}
