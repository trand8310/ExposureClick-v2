using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MainClient.Controls;

public partial class NumberBox : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(int), typeof(NumberBox),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (obj, _) => ((NumberBox)obj).Display()));

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public int Minimum { get; set; }
    public int Maximum { get; set; } = 100;

    public NumberBox()
    {
        InitializeComponent();
        Display();
    }

    private void Display() => Editor.Text = Value.ToString();

    private void Apply(int step)
    {
        var value = int.TryParse(Editor.Text, out var input) ? input : Value;
        SetCurrentValue(ValueProperty, Math.Clamp(value + step, Minimum, Maximum));
        Display();
        Editor.SelectAll();
    }

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Display();
        else if (e.Key == Key.Up) Apply(1);
        else if (e.Key == Key.Down) Apply(-1);
        else if (e.Key == Key.Enter) Apply(0);
        else return;
        e.Handled = true;
    }

    private void Commit(object sender, KeyboardFocusChangedEventArgs e) => Apply(0);
    private void StepUp(object sender, RoutedEventArgs e) => Apply(1);
    private void StepDown(object sender, RoutedEventArgs e) => Apply(-1);
}
