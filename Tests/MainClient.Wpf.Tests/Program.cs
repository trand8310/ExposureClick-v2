using MainClient;
using SharedCommunication;
using MainClient.Controls;
using MainClient.Services;
using MainClient.TaskManagement;
using Newtonsoft.Json.Linq;
using MainClient.ViewModels;
using MainClient.Views;
using Prism.Container.DryIoc;
using Prism.Ioc;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var folder = Directory.CreateTempSubdirectory("WpfLayout-");
        try
        {
            DeviceRequestTest.VerifyAsync().GetAwaiter().GetResult();
            TestRestartHandoff();
            string file = Path.Combine(folder.FullName, "appSetting.json");
            File.WriteAllText(file, "{");
            try { _ = new SettingsStore(file); throw new Exception("invalid config accepted"); }
            catch (Newtonsoft.Json.JsonException) { Assert(File.ReadAllText(file) == "{", "broken config overwritten"); }
            File.WriteAllText(file, """{"MaxParallel":0,"IpValiditySeconds":-1,"FutureField":17,"UsingDevIndex":2}""");
            var settings = new SettingsStore(file);
            Assert(settings.Current.MaxParallel == 1 && settings.Current.IpValiditySeconds == 0, "legacy values");
            // 直接加载样式，避免 Application 的启动回调另开主窗口或清理进程。
            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                Resources = new ResourceDictionary
                {
                    Source = new Uri($"/{typeof(App).Assembly.GetName().Name};component/Themes/Controls.xaml", UriKind.Relative)
                }
            };
            TestUiLogLimit();
            var services = new DryIocContainerExtension();
            using var container = services.Instance;
            App.RegisterClient(services, settings);
            using var client = services.Resolve<System.Net.Http.IHttpClientFactory>().CreateClient("test");
            // 样式初始化期间的绑定失败可能在窗口显示前已自行恢复。
            PresentationTraceSources.Refresh();
            var bindings = PresentationTraceSources.DataBindingSource;
            bindings.Switch.Level = SourceLevels.Error;
            using var bindingErrors = new StringWriter();
            using var listener = new TextWriterTraceListener(bindingErrors);
            bindings.Listeners.Add(listener);
            var window = services.Resolve<MainWindow>();
            var model = services.Resolve<MainViewModel>();
            Assert(window.DataContext == model && model.Toggle.CanExecute() && model.Clear.CanExecute(), "Prism command registration");
            model.TestSms.Execute().GetAwaiter().GetResult();
            Assert(model.Refresh().Contains("请先填写") && model.TestSms.CanExecute(), "Prism command validation");
            Assert(model.Settings.UseReal, "library selection");
            model.Settings.UseRandom = true;
            model.Settings.IsHiddenMode = true;
            model.Settings.TaskApiUrl = "https://example.com/api/tasks/list?group=default";
            model.Settings.DevApiUrl = "https://example.com/api/devices";
            model.Settings.AllIpApiUrl = "https://example.com/api/proxies";
            var saved = new SettingsStore(file).Current;
            Assert(saved.UsingDevIndex == 1 && saved.ApiHost == "https://example.com" &&
                (int)saved.Extra["FutureField"] == 17, "configuration round trip");

            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();
            try
            {
                CheckAdvancedSettings(settings, folder.FullName, args.Length == 1 ? args[0] : null);
                var api = services.Resolve<TaskApiService>();
                var batch = api.ParseBatch("""{"task":[{}, {}, {}]}""");
                Assert(batch.Count == 3, "raw task count");
                UiLogText.Append(window.LogBox, model.Refresh(), model.LogLimit);
                Assert(window.LogBox.Text.Contains("3 条任务") && window.LogBox.Text.Split('\n').Length == 2 &&
                    model.Refresh().Length == 0, "one line per batch");
                Assert(window.CacheTab.Visibility == Visibility.Collapsed, "cache page should be hidden by default");
                var names = new[] { "MainWindow", "MainWindowNetwork", "MainWindowSystem" };
                foreach (var (width, height) in new[] { (980, 630), (890, 610), (855, 550), (760, 520), (720, 480), (585, 475), (500, 406), (610, 810) })
                {
                    window.Width = width;
                    window.Height = height;
                    for (int page = 0; page < 3; page++)
                    {
                        window.SettingsTabs.SelectedIndex = page;
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        window.UpdateLayout();
                        Assert(app.Windows.Count == 1 && app.MainWindow == window, "unexpected application startup");
                        var panel = Find<SettingsPanel>(window).Single();
                        var top = panel.Children[0].TranslatePoint(new Point(), panel);
                        var second = panel.Children[1].TranslatePoint(new Point(), panel);
                        Assert((second.Y > top.Y) == (panel.ActualWidth < 640), "column switch");
                        CheckNavigation(window, page, width);
                        var scroller = page == 0 ? window.TaskScroller : (ScrollViewer)window.SettingsTabs.SelectedContent;
                        if (width >= 760)
                            Assert(scroller.ScrollableHeight < 1, $"unexpected scroll at {width} on page {page}");
                        if (page == 0) Assert(window.LogBox.ActualHeight >= 32, "log not visible");
                        Assert(panel.Children.OfType<MaterialDesignThemes.Wpf.Card>().Count() == 2, "missing Material cards");
                        Assert(Find<NumberBox>(panel).All(box => box.ActualWidth <= 80 && box.ActualWidth > 60), "numeric width");
                        Assert(Find<TextBox>(panel).Any(t => t.ActualWidth > 150), "missing text field");
                        Assert(Find<TextBlock>(panel).All(t => t.ActualWidth + 1 >= t.DesiredSize.Width - t.Margin.Left - t.Margin.Right), "clipped label");
                        if (width == 980)
                        {
                            var font = window.FontFamily.Source;
                            foreach (var text in Find<TextBlock>(window).Where(t => t.IsVisible && !string.IsNullOrWhiteSpace(t.Text)))
                                Assert(text.FontFamily.Source == font, $"font for {text.Text}: {text.FontFamily.Source}");
                            foreach (var field in Find<TextBox>(window).Where(t => t.IsVisible))
                                Assert(field.FontFamily.Source == font, $"input font: {field.FontFamily.Source}");
                        }
                        var preview = (width, page) switch
                        {
                            (980, _) => names[page],
                            (760, 0) => "MainWindowRail",
                            (610, 0) => "MainWindowCompact",
                            (500, 0) => "MainWindowSmall",
                            _ => null
                        };
                        if (args.Length == 1 && preview != null)
                            Capture(window, Path.Combine(args[0], preview + ".png"));
                        if (width == 980 && page == 0)
                            CheckInputBorders(window, panel, args.Length == 1 ? args[0] : null);
                        if (width == 500)
                        {
                            Assert(scroller.ScrollableHeight > 0, "settings should scroll");
                            scroller.ScrollToBottom();
                            window.UpdateLayout();
                            Assert(scroller.VerticalOffset == scroller.ScrollableHeight, "end of settings unreachable");
                            scroller.ScrollToTop();
                        }
                    }
                    var sample = new CacheReport([new(53, 17, 1843904), new(16, 4, 548234), new(7, 3, 154331),
                        new(3, 1, 87313), new(0, 0, 0)], 85, 5237760, 1024, new CacheBufferStats(2097152, 3, 55, 24, 0, 0));
                    model.UpdateCache(new CacheState("运行中", 49236, sample));
                    window.UpdateLayout();
                    Assert(window.CacheTab.IsVisible && model.Cache.Total.Hits == 79 && model.Cache.Total.Misses == 25 &&
                        model.Cache.Rows[4].Rate == "—", "live cache page and statistics");
                    window.SettingsTabs.SelectedItem = window.CacheTab;
                    window.UpdateLayout();
                    CheckNavigation(window, 3, width);
                    var cacheView = Find<CacheStatisticsView>(window).Single();
                    Assert(Find<TextBlock>(cacheView).Any(t => t.Text.Contains("127.0.0.1:49236")) &&
                        Find<TextBlock>(cacheView).Any(t => t.Text == model.Cache.Total.Rate), "statistics not displayed");
                    Assert(Find<TextBlock>(cacheView).Any(t => t.Text.Contains("待写 3 项") &&
                        t.ToolTip?.ToString().Contains("内存 55 次，磁盘 24 次") == true), "cache memory and disk diagnostics");
                    Assert(Find<CheckBox>(cacheView).Count() == 14, "cache type controls");
                    if (width == 980)
                    {
                        if (args.Length == 1) Capture(window, Path.Combine(args[0], "SharedCache.png"), settle: false);
                        var jsBox = Find<CheckBox>(cacheView).Single(x => (string)x.Content == "JS");
                        var fallback = Find<CheckBox>(cacheView).Single(x => (string)x.Content == "无明确有效期的静态 JS 缓存");
                        var minutes = Find<NumberBox>(cacheView).Single();
                        Assert(fallback.IsChecked == true && minutes.IsEnabled && minutes.Value == 5, "default JS duration");
                        minutes.SetCurrentValue(NumberBox.ValueProperty, 7);
                        fallback.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                        var savedJs = new SettingsStore(file).Current;
                        Assert(!minutes.IsEnabled && !savedJs.UseDefaultJsCacheDuration && savedJs.DefaultJsCacheMinutes == 7,
                            "saving JS duration");
                        fallback.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                        jsBox.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                        Assert(!fallback.IsEnabled && !minutes.IsEnabled, "disabled JS type");
                        jsBox.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                        Assert(fallback.IsEnabled && minutes.IsEnabled && minutes.Value == 7, "restored JS choice");
                        minutes.SetCurrentValue(NumberBox.ValueProperty, 5);
                        var cookieBox = Find<CheckBox>(cacheView).Single(x => (string)x.Content == "允许相同 Cookie 复用缓存");
                        Assert(cookieBox.IsChecked == false, "cookie reuse must default to off");
                        cookieBox.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                        Assert(new SettingsStore(file).Current.AllowSameCookieCache && model.Settings.AllowSameCookieCache,
                            "cookie reuse option did not persist");
                        cookieBox.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                        Assert(!new SettingsStore(file).Current.AllowSameCookieCache, "cookie reuse did not turn off");
                        var imageBox = Find<CheckBox>(cacheView).Single(x => (string)x.Content == "图片");
                        var jpg = Find<CheckBox>(cacheView).Single(x => (string)x.Content == "JPG");
                        jpg.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                        imageBox.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                        Assert(!jpg.IsEnabled && !model.Settings.CacheJpg && model.Settings.CacheJpeg, "image selection");
                        imageBox.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                        var types = new SettingsStore(file).Current.SharedCacheTypes;
                        Assert(jpg.IsEnabled && types == (CacheTypes.All & ~CacheTypes.Jpg), "saved independent types");
                    }
                    if (width == 500 && args.Length == 1)
                    {
                        var cacheScroll = (ScrollViewer)window.SettingsTabs.SelectedContent;
                        Capture(window, Path.Combine(args[0], "CacheSmall.png"), settle: false);
                        cacheScroll.ScrollToBottom();
                        window.UpdateLayout();
                        Capture(window, Path.Combine(args[0], "CacheSmallBottom.png"), settle: false);
                        cacheScroll.ScrollToTop();
                    }
                    var message = $"切换页面时的日志 {width}";
                    UiLogText.Append(window.LogBox, message + Environment.NewLine, model.LogLimit);
                    model.UpdateCache(null);
                    window.UpdateLayout();
                    Assert(!window.CacheTab.IsVisible && window.SettingsTabs.SelectedIndex == 0 &&
                        window.LogBox.IsVisible && window.LogBox.Text.Contains(message), "return to task page with log preserved");
                }
                window.SettingsTabs.SelectedIndex = 0;
                window.UpdateLayout();
                var hidden = Find<CheckBox>(window).Single(x => (string)x.Content == "隐藏模式");
                var indicator = Find<ToggleButton>(hidden).Single();
                Assert(indicator.IsChecked == true, "initial switch state");
                hidden.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                Assert(!new SettingsStore(file).Current.IsHiddenMode && indicator.IsChecked == false, "switch to settings");
                model.Settings.IsHiddenMode = true;
                Assert(indicator.IsChecked == true, "Prism change notification to switch");
                var number = Find<NumberBox>(window).First();
                Assert(number.Value == 1000, "initial numeric binding");
                number.SetCurrentValue(NumberBox.ValueProperty, 2200);
                Assert(new SettingsStore(file).Current.GetTaskInterval == 2200, "two-way numeric binding");
                CheckLogScroll(window);
                WindowShellTest.Verify(window);
                bindings.Flush();
                Assert(bindingErrors.GetStringBuilder().Length == 0, $"WPF binding errors: {bindingErrors}");
                Console.WriteLine("WPF binding errors: 0.");
                Console.WriteLine("WPF startup, settings, navigation, log scrolling and conditional shared cache tab at eight sizes passed.");
            }
            finally
            {
                bindings.Listeners.Remove(listener);
                if (window.IsVisible) window.Close();
            }
        }
        finally { folder.Delete(true); }
    }

    private static void CheckAdvancedSettings(SettingsStore store, string folder, string previews)
    {
        var config = Path.Combine(folder, "test.dll.config");
        File.WriteAllText(config, """<configuration><appSettings><!--keep--><add key="Future" value="a"/></appSettings></configuration>""");
        var model = new AdvancedSettings(store, config);
        var dialog = new AdvancedSettingsWindow(model)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000
        };
        dialog.Show();
        try
        {
            dialog.UpdateLayout();
            Assert(dialog.Categories.SelectedIndex == 0 && dialog.Editors.Items.Count > 0, "empty settings on first open");
            for (int i = 0; i < model.Groups.Length; i++)
            {
                dialog.Categories.SelectedIndex = i;
                dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                dialog.UpdateLayout();
                if (previews != null) Capture(dialog, Path.Combine(previews, $"Advanced{i}.png"));
                var items = model.Groups[i].Items;
                Assert(dialog.Editors.Items.Count == items.Length, "advanced group missing");
                Assert(Find<TextBox>(dialog.Editors).Count(t => t.IsVisible) == items.Count(item => !item.IsSwitch && !item.IsLevel), "wrong option editor");
                Assert(Find<CheckBox>(dialog.Editors).Count() == items.Count(item => item.IsSwitch), "switch missing");
                Assert(Find<ComboBox>(dialog.Editors).Count() == items.Count(item => item.IsLevel), "log level missing");
            }
            dialog.Categories.SelectedIndex = 0;
            dialog.UpdateLayout();
            Assert(model.Options.All(o => o.Error == null), "switching groups invalidated an option");
            var mode = model.Options.Single(o => o.IsUvMode);
            var choices = Find<RadioButton>(dialog.Editors).ToArray();
            var interval = Find<NumberBox>(dialog.Editors).Single();
            Assert(choices.Length == 2 && choices[0].IsChecked == true && choices[1].IsChecked == false &&
                interval.IsEnabled && interval.Value == store.Current.UVInterval, "initial UV mode");
            interval.SetCurrentValue(NumberBox.ValueProperty, 1450);
            choices[1].SetCurrentValue(RadioButton.IsCheckedProperty, true);
            dialog.UpdateLayout();
            Assert(mode.Enabled && choices[0].IsChecked == false && !interval.IsEnabled &&
                model.UvInterval == 1450 && store.Current.UVInterval != 1450, "serial UV mode or edit isolation");
            if (previews != null) Capture(dialog, Path.Combine(previews, "AdvancedUvSerial.png"));
            choices[0].SetCurrentValue(RadioButton.IsCheckedProperty, true);
            Assert(!mode.Enabled && choices[1].IsChecked == false && interval.IsEnabled && interval.Value == 1450,
                "UV interval should survive mode changes");
            mode.Enabled = true;
            model.ResetGroup(model.Groups[0]);
            Assert(choices[0].IsChecked == true && choices[1].IsChecked == false && interval.IsEnabled &&
                interval.Value == 1000, "UV mode and interval reset");
            Find<TextBox>(dialog.Editors).First().SetCurrentValue(TextBox.TextProperty, "0");
            Assert(model.Options.First().Error != null, "minimum not checked");
            try { model.Save(); throw new Exception("invalid value saved"); }
            catch (InvalidDataException) { }
        }
        finally { dialog.Close(); }
        Assert(!File.ReadAllText(config).Contains("CefMaxActivePages"), "cancel wrote settings");
        var options = new AdvancedSettings(store, config);
        var byKey = options.Options.ToDictionary(o => o.Key);
        var defaults = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "DefaultSettings.config"))
            .Descendants("add").ToDictionary(x => (string)x.Attribute("key"), x => (string)x.Attribute("value"));
        Assert(defaults.Count + 3 == byKey.Count && defaults.All(pair => byKey[pair.Key].Default == pair.Value),
            "advanced options must cover all app settings with matching defaults");
        Assert(byKey["WaitForTaskCompletion"].IsSwitch && byKey["WaitForTaskCompletion"].Enabled,
            "workers should wait for task completion by default");
        Assert(byKey["WaitForUvCompletion"].IsUvMode && !byKey["WaitForUvCompletion"].Enabled,
            "UVs should use the configured interval by default");
        byKey["WaitForUvCompletion"].Enabled = true;
        options.UvInterval = 2375;
        var port = byKey["SharedCachePort"];
        var shared = byKey["EnableSharedCache"];
        Assert(shared.Label == "开启共享缓存" && shared.IsSwitch && !shared.Enabled && port.Value == "0",
            "shared cache should be off with automatic port by default");
        store.Current.EnableCache = true;
        shared.Enabled = true;
        Assert(store.Current.EnableCache && !store.Current.EnableSharedCache, "unsaved cache mode leaked");
        port.Value = "65536";
        Assert(port.Error != null, "invalid cache service port accepted");
        port.Value = "0";
        Assert(port.Error == null, "automatic service port must be allowed");
        port.Value = "17891";
        var pageLimit = byKey["CefMaxPagesPerProcess"];
        Assert(pageLimit.Value == "20" && byKey["CefMaxActivePages"].Value == "500", "default page limits");
        pageLimit.Value = "21";
        Assert(pageLimit.Error != null, "process limit must not exceed 20");
        pageLimit.Value = "1";
        byKey["WaitForTaskCompletion"].Enabled = false;
        byKey["CefMaxActivePages"].Value = "3";
        byKey["RuntimeDiagnosticsEnabled"].Enabled = false;
        byKey["LogDirectory"].Value = "A&B";
        byKey["MultipleInterval"].Value = "125";
        byKey["UpdateApiUrl"].Value = "https://example.invalid/update";
        options.Save();
        var settingsFile = Path.Combine(folder, "appSetting.json");
        var saved = new SettingsStore(settingsFile);
        Assert(saved.Current.EnableSharedCache && !saved.Current.EnableCache, "shared mode must disable local cache");
        var loaded = new AdvancedSettings(saved, config);
        Assert(loaded.UvInterval == 2375 && loaded.Options.All(o => o.Value == byKey[o.Key].Value && o.Error == null), "option round trip");
        var home = new SettingsViewModel(store, new RunLog());
        home.EnableCache = true;
        var local = new SettingsStore(settingsFile);
        Assert(local.Current.EnableCache && !local.Current.EnableSharedCache &&
            !new AdvancedSettings(local, config).Options.Single(o => o.Key == "EnableSharedCache").Enabled,
            "local mode must disable shared cache after reload");
        home.EnableCache = false;
        Assert(!store.Current.EnableCache && !store.Current.EnableSharedCache, "both caches may be off");
        Assert(File.ReadAllText(config).Contains("<!--keep-->") && File.ReadAllText(config).Contains("Future"), "unknown XML lost");
        Assert(!TaskRuntime.ValidJob(new JObject()) && !TaskRuntime.ValidJob(new JValue(42)) &&
            TaskRuntime.ValidJob(JObject.Parse("""{"title":"test","client":"7","uv":1}""")), "invalid jobs");
        Console.WriteLine($"Advanced settings: {byKey.Count} options, input validation, cancellation and round trip passed.");
    }

    private static void CheckInputBorders(MainWindow window, SettingsPanel panel, string snapshots)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var field = Find<TextBox>(panel).First(t => t.Style != null);
        var number = Find<NumberBox>(panel).First();
        var editor = Find<TextBox>(number).Single();
        var outline = (Border)field.Template.FindName("OuterBorder", field);
        var frame = (Border)number.Content;

        void Check(Border border)
        {
            var t = border.BorderThickness;
            Assert(t.Left == t.Right && t.Top == t.Bottom &&
                Math.Abs(t.Left * dpi.DpiScaleX - 1) < 0.001 &&
                Math.Abs(t.Top * dpi.DpiScaleY - 1) < 0.001, $"input outline: {t} at {dpi.PixelsPerInchX} DPI");
        }

        Check(outline);
        Check(frame);
        foreach (var (input, border, name) in new[] { (field, outline, "MainWindowInputFocus"), (editor, frame, "MainWindowNumberFocus") })
        {
            var normal = border.BorderBrush;
            Assert(input.Focus(), $"input focus: {name}");
            window.UpdateLayout();
            Check(border);
            Assert(border.BorderBrush != normal, $"missing focus color: {name}");
            if (snapshots != null) Capture(window, Path.Combine(snapshots, name + ".png"));
        }
        System.Windows.Input.Keyboard.ClearFocus();
        Console.WriteLine($"Text and number inputs retain a 1 px outline before and during focus at {dpi.PixelsPerInchX} DPI.");
    }

    private static void CheckNavigation(MainWindow window, int selected, int width)
    {
        var tabs = window.SettingsTabs.Items.Cast<TabItem>().ToArray();
        Assert(window.SettingsTabs.TabStripPlacement == Dock.Left, "tab placement");
        Assert(window.PageTitle.Text == (string)tabs[selected].Header, "page title out of sync");
        Assert(window.SettingsHost.Content == tabs[selected].Content, "wrong settings shown");
        Assert(window.Toolbar.IsVisible && window.MetricCard.IsVisible == (selected == 0) &&
            window.LogCard.IsVisible == (selected == 0), "only the task page should show task metrics and logs");
        var content = (FrameworkElement)tabs[selected].Content;
        var available = window.Toolbar.Parent as DockPanel;
        Assert(Math.Abs(content.ActualHeight - (available.ActualHeight - window.Toolbar.ActualHeight -
            window.SettingsHost.Margin.Top - window.SettingsHost.Margin.Bottom)) <= 2, "page must fill the area below the toolbar");
        Assert(window.RailLabelVisibility == (width < 854 ? Visibility.Collapsed : Visibility.Visible), "rail mode");
        var previousBottom = 0.0;
        foreach (var tab in tabs.Where(t => t.IsVisible))
        {
            var pos = tab.TranslatePoint(new Point(), window);
            Assert(pos.Y >= previousBottom && pos.X + tab.ActualWidth <= window.Rail.ActualWidth + 1, "tab outside rail");
            Assert(tab.ActualHeight >= 36 && tab.ToolTip?.ToString() == tab.Header.ToString(), "rail accessibility");
            var marker = (Border)tab.Template.FindName("SelectedMarker", tab);
            Assert(marker.IsVisible == (tab == tabs[selected]), "navigation selection marker");
            if (tab.IsSelected)
            {
                var surface = (Border)tab.Template.FindName("Surface", tab);
                var dpi = VisualTreeHelper.GetDpi(tab);
                Assert(Math.Abs(surface.BorderThickness.Left * dpi.DpiScaleX - 1) < .001 &&
                    Math.Abs(surface.BorderThickness.Top * dpi.DpiScaleY - 1) < .001, "navigation outline thickness");
            }
            previousBottom = pos.Y + tab.ActualHeight;
        }
    }

    private static void CheckLogScroll(MainWindow window)
    {
        var box = window.LogBox;
        UiLogText.Append(box, string.Concat(Enumerable.Repeat("本地日志测试\r\n", 100)), 4096);
        window.UpdateLayout();
        Assert(box.VerticalOffset > 0, "expected live log to follow latest message");
        box.ScrollToHome();
        window.UpdateLayout();
        UiLogText.Append(box, "新日志\r\n", 4096, autoScroll: false);
        window.UpdateLayout();
        Assert(box.VerticalOffset == 0 && box.Text.Contains("新日志"), "reading position changed");
    }

    private static void TestUiLogLimit()
    {
        var box = new TextBox { Style = null, IsUndoEnabled = false };
        for (int i = 0; i < 5000; i++)
        {
            UiLogText.Append(box, "日志" + i + Environment.NewLine, 1024);
            Assert(box.Text.Length <= 1024, "UI log exceeded configured limit");
        }
        Assert(box.Text.Contains("日志4999") && !box.Text.Contains("日志0\r\n"), "UI log did not retain recent content");
        UiLogText.Append(box, new string('z', 2048), 1024);
        Assert(box.Text.Length == 1024 && box.Text.EndsWith(new string('z', 64)), "oversized log was not bounded");
        Console.WriteLine("UI log text remains bounded and retains newest messages.");
    }

    private static void TestRestartHandoff()
    {
        var now = DateTime.Now;
        var token = Guid.NewGuid().ToString("N");
        var item = RestartHandoff.Tag(new JObject { ["id"] = "local" }, now);
        RestartHandoff.Create(token, new[] { item });
        var handoff = RestartHandoff.Load(token);
        var copy = handoff.Snapshot().Single();
        Assert((string)copy["id"] == "local" && RestartHandoff.IsCurrentHour(copy, now) &&
            !RestartHandoff.IsCurrentHour(copy, now.AddHours(1)), "restart snapshot");
        handoff.Complete(copy);
        Assert(RestartHandoff.Load(token).Snapshot().Length == 0, "restart completion");
        handoff.DeleteIfEmpty();
    }

    private static IEnumerable<T> Find<T>(DependencyObject node) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static void Capture(Window window, string file, bool settle = true)
    {
        // 使用预设统计数据时，在定时器刷新为真实服务状态之前截图。
        if (settle)
        {
            var frame = new DispatcherFrame();
            var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(460) };
            delay.Tick += (_, _) => { delay.Stop(); frame.Continue = false; };
            delay.Start();
            Dispatcher.PushFrame(frame);
        }
        var visual = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var dpi = VisualTreeHelper.GetDpi(visual);
        var image = new RenderTargetBitmap((int)Math.Round(visual.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(visual.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
