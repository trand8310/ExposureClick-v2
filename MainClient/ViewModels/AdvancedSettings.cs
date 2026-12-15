using MainClient.Services;
using Prism.Mvvm;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace MainClient.ViewModels;

internal sealed class AdvancedOption(string key, string label, string initial, string unit = "",
    int min = 1, int max = 600000, string help = "") : BindableBase
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Unit { get; } = unit;
    public string Default { get; } = initial;
    public string Help { get; } = help;
    public bool IsSwitch => Key is "EnableSharedCache" or "WaitForTaskCompletion" or "TaskThroughputMetricsEnabled" or "RuntimeDiagnosticsEnabled";
    public bool IsUvMode => Key == "WaitForUvCompletion";
    public bool UseInterval
    {
        get => !Enabled;
        set { if (value) Enabled = false; }
    }
    public bool IsLevel => Key == "LogMinimumLevel";
    public bool IsText => Key is "LogDirectory" or "UpdateApiUrl";
    public string[] Levels => Enum.GetNames<LogEventLevel>();
    public string Range => $"{min} – {max}";
    private string valueText;

    public string Value
    {
        get => valueText;
        set
        {
            if (SetProperty(ref valueText, value))
            {
                RaisePropertyChanged(nameof(Enabled));
                if (IsUvMode) RaisePropertyChanged(nameof(UseInterval));
                RaisePropertyChanged(nameof(Error));
            }
        }
    }

    public bool Enabled
    {
        get => bool.TryParse(Value, out bool enabled) && enabled;
        set => Value = value ? "true" : "false";
    }

    public string Error
    {
        get
        {
            if (IsSwitch || IsUvMode) return bool.TryParse(Value, out _) ? null : "请重新选择开关";
            if (IsLevel) return Levels.Contains(Value) ? null : "请选择日志级别";
            if (Key == "UpdateApiUrl") return null;
            if (Key == "LogDirectory")
            {
                if (string.IsNullOrWhiteSpace(Value) || Value.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                    Value.IndexOfAny(['*', '?']) >= 0) return "请输入有效的日志目录";
                try { Path.GetFullPath(Value, AppContext.BaseDirectory); }
                catch (Exception) { return "请输入有效的日志目录"; }
                return null;
            }
            return int.TryParse(Value, out int number) && number >= min && number <= max
                ? null : $"请输入 {Range} 的整数";
        }
    }
}

internal sealed record OptionGroup(string Name, string Icon, params AdvancedOption[] Items);

internal sealed class AdvancedSettings : BindableBase
{
    private int uvInterval;
    public int UvInterval
    {
        get => uvInterval;
        set => SetProperty(ref uvInterval, Math.Clamp(value, 100, 99999));
    }

    private readonly SettingsStore store;
    private readonly string path;
    private readonly string original;

    public OptionGroup[] Groups { get; } =
    [
        new("页面与投递", "LayersOutline",
            new("CefMaxActivePages", "全局取任务阈值", RuntimeOptions.DefaultMaxActivePages.ToString(), "页", 1, 10000, "全局页面数达到此值时暂停取新任务，低于此值自动恢复。已领取任务的 UV 继续投递，允许暂时超出。"),
            new("CefMaxPagesPerProcess", "每进程页面上限", RuntimeOptions.MaxPagesPerProcess.ToString(), "页", 1, RuntimeOptions.MaxPagesPerProcess,
                "同一进程会同时运行多条任务的页面。设为 1 时，上一页关闭后才能投递下一页。"),
            new("WaitForTaskCompletion", "任务执行结束后再取下一条", "true",
                help: "默认等待当前任务的全部页面结束，无论成功或失败。关闭后，工作者投递完即可取下一条。"),
            new("WaitForUvCompletion", "UV 执行方式（二选一）", "false",
                help: "控制同一任务内多个 UV 的投递顺序。前一个 UV 成功或失败都算执行结束。"),
            new("EnableSharedCache", "开启共享缓存", "false",
                help: "多个工作者共用静态资源。开启后自动关闭首页的本地缓存，运行中切换将在下次开始时生效。"),
            new("SharedCachePort", "共享缓存端口", "0", "", 0, 65535,
                "填 0 自动分配，填 1–65535 使用固定端口。仅监听本机。"),
            new("CefMaxConcurrentBrowserStarts", "同时初始化上限", "4", "页", 0, 10000, "所有工作进程共用。页面初始化完成即释放名额。设为 0 时仅取消初始化并发限制"),
            new("MultipleInterval", "倍数投递间隔", "0", "毫秒", 0, int.MaxValue, "任务倍数大于 1 时，每次入队后的等待时间"),
            new("CefBrowserStartTimeoutMs", "浏览器初始化超时", "90000", "毫秒", help: "等待浏览器就绪的最长时间"),
            new("CefPageTimeoutSeconds", "页面总时限", "600", "秒", 1, 86400, "包含加载、操作和停留时间，超时后关闭页面"),
            new("CefConsentTimeoutSeconds", "Cookie 弹窗超时", "30", "秒", 1, 3600, "单次等待弹窗关闭的最长时间")),
        new("进程与恢复", "TimerOutline",
            new("CefIdleTimeoutSeconds", "空闲回收时间", "300", "秒", 0, int.MaxValue, "队列和页面均为空时计时，0 表示不回收"),
            new("CefQueueStallTimeoutSeconds", "队列积压告警", "180", "秒", 0, int.MaxValue, "积压只记录告警，0 表示关闭"),
            new("MainRestartGraceSeconds", "主程序重启等待", "120", "秒", 1, 86400, "暂停生产、等待页面结束分别计时，超时恢复运行"),
            new("CefProcessRestartGraceSeconds", "子进程重启等待", "120", "秒", 0, 86400, "计划重启时等待当前页面结束，0 表示立即结束"),
            new("CefTaskAcknowledgementTimeoutMs", "任务接收确认超时", "10000", "毫秒"),
            new("CefTaskRecoveryGraceMs", "延迟确认等待", "30000", "毫秒", help: "接收确认超时后，继续等待状态回传"),
            new("CefProcessRetryMaxMs", "进程重试间隔上限", "30000", "毫秒")),
        new("消息与界面", "MessageTextOutline",
            new("CefCriticalMessageQueueCapacity", "状态消息队列容量", "4096", "条", 1, 1000000, "队列满时，发送方将重试"),
            new("CefLogMessageQueueCapacity", "日志消息队列容量", "8192", "条", 1, 1000000, "队列满时丢弃新日志"),
            new("CefUiLogQueueCapacity", "界面待显示日志", "8192", "条", 1, 1000000),
            new("CefMessageQueueMemoryMB", "单队列内存上限", "32", "MiB", 1, 1024, "状态、日志、界面队列分别计算"),
            new("UiLogTextMaxChars", "界面日志长度上限", "500000", "字符", 1, 10000000),
            new("UiRefreshIntervalMs", "界面刷新间隔", "200", "毫秒", 1, 60000, "影响日志和计数器的刷新频率")),
        new("统计与诊断", "ChartLine",
            new("TaskThroughputMetricsEnabled", "启用任务吞吐统计", "true"),
            new("TaskThroughputMetricsIntervalSeconds", "吞吐统计周期", "60", "秒", 1, 3600),
            new("RuntimeDiagnosticsEnabled", "启用运行诊断", "true", help: "记录资源使用、界面延迟和队列积压"),
            new("RuntimeDiagnosticsIntervalSeconds", "诊断采样间隔", "30", "秒", 5, 3600),
            new("RuntimeDiagnosticsMaxProcesses", "单次采样进程上限", "96", "个", 1, 10000),
            new("RuntimeDiagnosticsMaxSampleMs", "单次采样时间预算", "2000", "毫秒", 1, 60000),
            new("RuntimeDiagnosticsMaxGpuCounters", "GPU 计数器上限", "0", "个", 0, 256, "设为 0 时关闭 GPU 采样")),
        new("日志与维护", "FolderOutline",
            new("LogDirectory", "日志目录", "Logs", help: "可填写绝对路径，或相对于程序目录的路径"),
            new("LogMinimumLevel", "最低日志级别", "Debug"),
            new("LogFileSizeMB", "单个日志文件上限", "64", "MiB", 1, 4096, "按天滚动，达到上限时另建文件"),
            new("LogRetainedFileCount", "保留日志文件数", "14", "个", 0, int.MaxValue, "设为 0 时不自动删除旧日志"),
            new("UpdateApiUrl", "更新接口", "", help: "兼容旧配置，仅保存地址，当前版本不请求此接口"))
    ];

    internal IEnumerable<AdvancedOption> Options => Groups.SelectMany(group => group.Items);
    private static bool IsJson(string key) => key is "MultipleInterval" or "UpdateApiUrl" or "EnableSharedCache";

    public AdvancedSettings(SettingsStore store, string configPath = null)
    {
        this.store = store;
        UvInterval = store.Current.UVInterval;
        path = configPath ?? ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None).FilePath;
        original = File.Exists(path) ? File.ReadAllText(path) : null;
        var settings = ReadDocument().Root.Element("appSettings");
        foreach (var item in Options)
        {
            item.Value = item.Key switch
            {
                "EnableSharedCache" => store.Current.EnableSharedCache ? "true" : "false",
                "MultipleInterval" => store.Current.MultipleInterval.ToString(),
                "UpdateApiUrl" => store.Current.UpdateApiUrl ?? "",
                _ => (string)Find(settings, item.Key)?.Attribute("value") ?? item.Default
            };
            // 旧版的 0（仅限全局）和超过新上限的值，按运行时实际采用的上限显示。
            if (item.Key == "CefMaxPagesPerProcess" && int.TryParse(item.Value, out var pages) &&
                (pages == 0 || pages > RuntimeOptions.MaxPagesPerProcess))
                item.Value = item.Default;
            if (item.IsLevel)
                item.Value = item.Levels.FirstOrDefault(x => x.Equals(item.Value, StringComparison.OrdinalIgnoreCase)) ?? item.Value;
        }
    }

    private XDocument ReadDocument() => original == null ? new XDocument(new XElement("configuration"))
        : XDocument.Parse(original, LoadOptions.PreserveWhitespace);

    private static XElement Find(XElement section, string key) => section?.Elements("add")
        .LastOrDefault(x => string.Equals((string)x.Attribute("key"), key, StringComparison.OrdinalIgnoreCase));

    internal void ResetGroup(OptionGroup group)
    {
        foreach (var item in group.Items)
        {
            item.Value = item.Default;
            if (item.IsUvMode) UvInterval = SettingsStore.DefaultUvInterval;
        }
    }

    public void Save()
    {
        var options = Options.ToDictionary(x => x.Key);
        foreach (var item in options.Values)
            if (item.Error != null) throw new InvalidDataException($"{item.Label}，{item.Error}");

        if ((File.Exists(path) ? File.ReadAllText(path) : null) != original)
            throw new IOException("配置文件已被修改，请重新打开设置后再保存。");

        var document = ReadDocument();
        var section = document.Root.Element("appSettings");
        if (section == null) document.Root.Add(section = new XElement("appSettings"));
        foreach (var item in options.Values.Where(x => !IsJson(x.Key)))
        {
            var entry = Find(section, item.Key);
            if (entry == null) section.Add(entry = new XElement("add", new XAttribute("key", item.Key)));
            entry.SetAttributeValue("value", item.Value.Trim());
        }

        var current = store.Current;
        var oldLocal = current.EnableCache;
        var oldShared = current.EnableSharedCache;
        var shared = options["EnableSharedCache"].Enabled;
        var oldUvInterval = current.UVInterval;
        var oldInterval = current.MultipleInterval;
        var oldUrl = current.UpdateApiUrl;
        var interval = int.Parse(options["MultipleInterval"].Value);
        var url = options["UpdateApiUrl"].Value.Trim();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            document.Save(temp, SaveOptions.DisableFormatting);
            bool jsonChanged = shared != oldShared || UvInterval != oldUvInterval || interval != oldInterval || url != (oldUrl ?? "");
            bool jsonSaved = false;
            try
            {
                if (jsonChanged)
                {
                    current.EnableSharedCache = shared;
                    current.UVInterval = UvInterval;
                    current.MultipleInterval = interval;
                    current.UpdateApiUrl = url;
                    store.Save();
                    jsonSaved = true;
                }
                File.Move(temp, path, true);
            }
            catch
            {
                current.EnableSharedCache = oldShared;
                current.EnableCache = oldLocal;
                current.UVInterval = oldUvInterval;
                current.MultipleInterval = oldInterval;
                current.UpdateApiUrl = oldUrl;
                if (jsonSaved) store.Save();
                throw;
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
