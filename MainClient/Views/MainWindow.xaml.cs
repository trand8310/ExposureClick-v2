using MainClient.Interop;
using MainClient.ViewModels;
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MainClient.Views;

internal partial class MainWindow : Window
{
    private readonly MainViewModel model;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);

    public MainWindow(MainViewModel model)
    {
        this.model = model;
        InitializeComponent();
        DataContext = model;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        timer.Interval = TimeSpan.FromMilliseconds(model.RefreshMs);
        timer.Tick += Refresh;
        timer.Start();
    }

    public static readonly DependencyProperty RailLabelVisibilityProperty =
        DependencyProperty.Register(nameof(RailLabelVisibility), typeof(Visibility), typeof(MainWindow),
            new PropertyMetadata(Visibility.Visible));

    public Visibility RailLabelVisibility
    {
        get => (Visibility)GetValue(RailLabelVisibilityProperty);
        private set => SetValue(RailLabelVisibilityProperty, value);
    }

    private void ResizeWorkspace(object sender, SizeChangedEventArgs e)
    {
        // 优先给表单留出双栏空间；折叠后仍可通过图标、提示和键盘切换。
        UpdateFrame();
        var size = e.NewSize;
        bool railOnly = size.Width < 854;
        Rail.Width = railOnly ? 64 : 164;
        RailLabelVisibility = railOnly ? Visibility.Collapsed : Visibility.Visible;
        bool small = size.Width < 640 || size.Height < 580;
        Toolbar.Height = small ? 52 : 64;
        Toolbar.Padding = new Thickness(small ? 12 : 18, 0, small ? 12 : 18, 0);
        SettingsHost.Margin = small ? new Thickness(10, 8, 10, 10) : new Thickness(16, 14, 16, 14);
        MetricCard.Padding = new Thickness(0, small ? 3 : 8, 0, small ? 3 : 8);
        MetricCard.Margin = new Thickness(0, 0, 0, small ? 8 : 12);
        bool twoRows = size.Width < 582;
        Metrics.Columns = twoRows ? 3 : 6;
        ProcessMetric.BorderThickness = twoRows ? new Thickness(0) : new Thickness(1, 0, 0, 0);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        UpdateFrame();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (WindowState == WindowState.Maximized) UpdateFrame();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        UpdateSinglePixelThickness(VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateSinglePixelThickness(newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateFrame);
    }

    // 输入框和导航描边跟随所在显示器的缩放，保持一个物理像素。
    private void UpdateSinglePixelThickness(DpiScale dpi)
    {
        double x = 1 / dpi.DpiScaleX, y = 1 / dpi.DpiScaleY;
        Resources["SinglePixelThickness"] = new Thickness(x, y, x, y);
    }

    private void UpdateFrame()
    {
        if (WindowSurface != null) WindowSurface.Margin = WindowWorkArea.GetInsets(this);
    }

    private void CacheTabVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.TabItem { Visibility: Visibility.Collapsed, IsSelected: true })
            SettingsTabs.SelectedIndex = 0;
    }

    private void ResizeSettings(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 342;
        LogCard.Padding = new Thickness(16, compact ? 5 : 11, 16, compact ? 5 : 11);
        LogHeader.Margin = new Thickness(0, 0, 0, compact ? 3 : 9);
        TaskScroller.MaxHeight = Math.Max(64, e.NewSize.Height - (compact ? 102 : 122));
    }

    private void Refresh(object sender, EventArgs e) =>
        UiLogText.Append(LogBox, model.Refresh(), model.LogLimit, AutoScroll.IsChecked == true);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // 窗口关闭时仍有焦点的编辑框也要提交。
        Keyboard.ClearFocus();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        timer.Tick -= Refresh;
        base.OnClosed(e);
    }
}
