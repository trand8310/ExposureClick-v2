using MainClient.Common;
using MainClient.Interop;
using MainClient.Services;
using MainClient.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Prism.Container.DryIoc;
using Prism.DryIoc;
using Prism.Ioc;
using Serilog;
using System;
using System.Linq;
using System.Text;
using System.Windows;

namespace MainClient;

public partial class App : PrismApplication
{
    private string handoff;
    private bool restart;

    protected override void RegisterTypes(IContainerRegistry registry) =>
        RegisterClient(registry, new SettingsStore());

    internal static void RegisterClient(IContainerRegistry registry, SettingsStore settings)
    {
        // 让 Prism 与 HttpClientFactory 共用一个容器及释放周期。
        var http = new ServiceCollection();
        http.AddHttpClient();
        var container = (IServiceCollectionAware)registry;
        container.Populate(http);
        container.CreateServiceProvider();

        registry.RegisterInstance(settings);
        registry.RegisterInstance(settings.Current);
        registry.RegisterInstance(new ProxyTester());
        registry.RegisterSingleton<RunLog>();
        registry.RegisterSingleton<ProxyProvider>();
        registry.RegisterSingleton<NotificationService>();
        registry.RegisterSingleton<TaskApiService>();
        registry.RegisterSingleton<TaskRuntime>();
        registry.RegisterSingleton<CefWindowBridge>();
        registry.RegisterSingleton<SettingsViewModel>();
        registry.RegisterSingleton<MainViewModel>();
        registry.RegisterSingleton<Views.MainWindow>();
    }

    protected override Window CreateShell()
    {
        var window = Container.Resolve<Views.MainWindow>();
        var runtime = Container.Resolve<TaskRuntime>();
        var bridge = Container.Resolve<CefWindowBridge>();
        window.SourceInitialized += (_, _) => bridge.Attach(window, handoff);
        runtime.RestartRequested += window.Close;
        window.Closed += (_, _) =>
        {
            runtime.RestartRequested -= window.Close;
            bridge.Dispose();
        };
        return window;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Log.Logger = LoggingSetup.CreateLogger(AppContext.BaseDirectory);
        try
        {
            CefProcessCleanup.ClearOrphans(AppContext.BaseDirectory);
            var arg = e.Args.FirstOrDefault(x => x.StartsWith("handoff=", StringComparison.Ordinal));
            handoff = arg?["handoff=".Length..];
            restart = e.Args.Contains("restart");
            base.OnStartup(e);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "启动失败");
            MessageBox.Show("无法启动，请检查 appSetting.json 和程序日志。\n" + ex.GetBaseException().Message,
                "曝光点击", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        // Prism 显示主窗口并建立消息句柄后才可以恢复任务。
        if (restart) _ = Container.Resolve<MainViewModel>().Toggle.Execute();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Container?.GetContainer().Dispose();
            CefProcessCleanup.ClearOrphans(AppContext.BaseDirectory);
        }
        finally
        {
            Log.CloseAndFlush();
            base.OnExit(e);
        }
    }
}
