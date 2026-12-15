using MainClient.Common;
using MainClient.Services;
using Prism.Commands;
using Prism.Mvvm;
using System;
using System.Threading.Tasks;

namespace MainClient.ViewModels;

internal sealed class MainViewModel : BindableBase
{
    private readonly TaskRuntime runtime;
    private readonly RunLog log;
    private readonly SettingsStore store;
    private bool busy;
    private bool restarting;
    private bool lastRunning;
    private string transition;
    private (int Submitted, long Uv, long Pv, int Minutes, int Processes) stats;

    public SettingsViewModel Settings { get; }
    public AsyncDelegateCommand Toggle { get; }
    public AsyncDelegateCommand Clear { get; }
    public AsyncDelegateCommand TestSms { get; }
    public DelegateCommand OpenStartup { get; }
    public DelegateCommand OpenDirectory { get; }
    public string Version => "v" + AppSetting.AppVertion;
    public string Title => "曝光点击-" + AppSetting.AppVertion;
    public int Cpu => Environment.ProcessorCount;
    public int Submitted => stats.Submitted;
    public long Uv => stats.Uv;
    public long Pv => stats.Pv;
    public int Minutes => stats.Minutes;
    public int Processes => stats.Processes;
    public string StartText => transition ?? (runtime.IsRunning ? "停止" : "开始");
    public string Status => restarting ? "交接中" : transition ?? (IsRunning ? "运行中" : "待机中");
    public bool IsRunning => runtime.IsRunning;
    public int RefreshMs => log.IntervalMs;
    public int LogLimit => log.MaxLength;

    public MainViewModel(TaskRuntime runtime, SettingsViewModel settings, SettingsStore store,
        NotificationService notifications, RunLog log)
    {
        this.runtime = runtime;
        this.store = store;
        this.log = log;
        Settings = settings;
        Settings.CacheTypesChanged += runtime.UpdateCacheTypes;
        Settings.CacheModeChanged += ReloadSharedCache;
        Toggle = new AsyncDelegateCommand(() => RunExclusiveAsync(true), () => !busy).Catch(Report);
        Clear = new AsyncDelegateCommand(() => RunExclusiveAsync(false), CanOperate).Catch(Report);
        TestSms = new AsyncDelegateCommand(() =>
        {
            var name = Settings.SmsName;
            var phone = Settings.SmsPhone;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(phone))
            {
                log.Write("请先填写短信名称和接收电话");
                return Task.CompletedTask;
            }
            return Task.Run(() => notifications.SendSms(name, phone));
        }).Catch(Report);
        OpenStartup = new DelegateCommand(DesktopService.OpenStartup).Catch(Report);
        OpenDirectory = new DelegateCommand(() => DesktopService.OpenFolder(AppContext.BaseDirectory)).Catch(Report);
    }

    private bool CanOperate() => !busy && !runtime.IsRestarting;

    private void Report(Exception error)
    {
        Serilog.Log.Error(error, "执行命令失败");
        log.Write("操作失败，" + error.Message);
    }

    private async Task RunExclusiveAsync(bool toggle)
    {
        busy = true;
        if (toggle) transition = runtime.IsRunning ? "停止中" : "启动中";
        RefreshCommands();
        try
        {
            if (!toggle) await runtime.ClearAsync();
            else if (runtime.IsRunning) await runtime.StopAsync();
            else
            {
                store.Save();
                await runtime.StartAsync();
            }
        }
        finally
        {
            busy = false;
            transition = null;
            RefreshCommands();
        }
    }

    private void RefreshCommands()
    {
        Toggle.RaiseCanExecuteChanged();
        Clear.RaiseCanExecuteChanged();
        RaisePropertyChanged(nameof(StartText));
        RaisePropertyChanged(nameof(Status));
        RaisePropertyChanged(nameof(IsRunning));
    }

    private CacheState lastCache;
    public CacheStatistics Cache { get; private set; }

    internal void ReloadSharedCache()
    {
        Settings.NotifyCacheMode();
        runtime.ReloadSharedCache();
        UpdateCache(runtime.CacheStatus);
    }

    internal void UpdateCache(CacheState current)
    {
        if (ReferenceEquals(lastCache, current)) return;
        lastCache = current;
        Cache = current == null ? null : new CacheStatistics(current);
        RaisePropertyChanged(nameof(Cache));
    }

    public string Refresh()
    {
        if (restarting != runtime.IsRestarting || lastRunning != runtime.IsRunning)
        {
            lastRunning = runtime.IsRunning;
            restarting = runtime.IsRestarting;
            RefreshCommands();
        }
        UpdateCache(runtime.CacheStatus);
        var previous = stats;
        stats = runtime.Statistics;
        if (previous.Submitted != stats.Submitted) RaisePropertyChanged(nameof(Submitted));
        if (previous.Uv != stats.Uv) RaisePropertyChanged(nameof(Uv));
        if (previous.Pv != stats.Pv) RaisePropertyChanged(nameof(Pv));
        if (previous.Minutes != stats.Minutes) RaisePropertyChanged(nameof(Minutes));
        if (previous.Processes != stats.Processes) RaisePropertyChanged(nameof(Processes));
        return log.Drain();
    }
}
