using MainClient.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;

namespace MainClient.Views;

public partial class SystemSettingsView : UserControl
{
    public SystemSettingsView() => InitializeComponent();

    private void OpenAdvancedSettings(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model) return;
        var owner = Window.GetWindow(this);
        try
        {
            var dialog = new AdvancedSettingsWindow(model.Settings.OpenAdvanced()) { Owner = owner };
            if (dialog.ShowDialog() == true) model.ReloadSharedCache();
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "无法打开设置，请检查程序配置文件。\n" + ex.Message,
                "进程与应用", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
