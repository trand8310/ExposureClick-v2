using MainClient.ViewModels;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MainClient.Views;

internal partial class AdvancedSettingsWindow : Window
{
    private readonly AdvancedSettings settings;

    internal AdvancedSettingsWindow(AdvancedSettings settings)
    {
        InitializeComponent();
        DataContext = this.settings = settings;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    private void ChangeCategory(object sender, SelectionChangedEventArgs e) => Scroll?.ScrollToHome();

    private void ResetGroup(object sender, RoutedEventArgs e)
    {
        if (Categories.SelectedItem is OptionGroup group)
            settings.ResetGroup(group);
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        foreach (var group in settings.Groups)
        {
            var invalid = group.Items.FirstOrDefault(x => x.Error != null);
            if (invalid == null) continue;
            Categories.SelectedItem = group;
            Editors.UpdateLayout();
            (Editors.ItemContainerGenerator.ContainerFromItem(invalid) as FrameworkElement)?.BringIntoView();
            return;
        }
        try
        {
            settings.Save();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法保存设置。\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
