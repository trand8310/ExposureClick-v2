using MainClient.Common;
using Newtonsoft.Json;
using System;
using System.IO;

namespace MainClient.Services;

internal sealed class SettingsStore
{
    internal const int DefaultUvInterval = 1000;
    private const string DefaultDeviceUrl = "http://117.21.200.18:9000/api/getdev.php";
    private readonly string path;
    public AppSetting Current { get; }

    public SettingsStore() : this(Path.Combine(AppContext.BaseDirectory, "appSetting.json")) { }

    internal SettingsStore(string path)
    {
        this.path = path;
        Current = new AppSetting
        {
            GetTaskInterval = 1000, UVInterval = DefaultUvInterval, MaxParallel = 1, Multiple = 1,
            UsingDevIndex = 1, SendSmsTimeout = 5, TaskIdentify = "", TaskApiUrl = "", AllIpApiUrl = ""
        };
        // 缺失字段沿用默认值，解析失败交给入口报告，避免覆盖原文件。
        bool exists = File.Exists(path);
        if (exists) JsonConvert.PopulateObject(File.ReadAllText(path), Current);
        Normalize();
        if (!exists) Save();
    }

    public void Normalize()
    {
        var s = Current;
        s.ApiHost = Uri.TryCreate(s.TaskApiUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? $"{uri.Scheme}://{uri.Authority}" : null;
        if (string.IsNullOrWhiteSpace(s.DevApiUrl)) s.DevApiUrl = DefaultDeviceUrl;
        s.UsingDevIndex = s.UsingDevIndex == 2 ? 2 : 1;
        s.DefaultJsCacheMinutes = Math.Clamp(s.DefaultJsCacheMinutes, 1, SharedCommunication.CacheProtocol.MaxJsMinutes);
        s.MaxParallel = Math.Clamp(s.MaxParallel, 1, 100);
        s.GetTaskInterval = Math.Clamp(s.GetTaskInterval, 100, 60000);
        s.UVInterval = Math.Clamp(s.UVInterval, 100, 99999);
        s.Multiple = Math.Clamp(s.Multiple, 0, 100);
        s.MultipleInterval = Math.Max(0, s.MultipleInterval);
        s.IpValiditySeconds = Math.Clamp(s.IpValiditySeconds, 0, 86400);
        s.MainResetInterval = Math.Clamp(s.MainResetInterval, 0, 1440);
        s.SubResetInterval = Math.Clamp(s.SubResetInterval, 0, 1440);
        s.SendSmsTimeout = Math.Clamp(s.SendSmsTimeout, 0, 60);
    }

    public void Save()
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonConvert.SerializeObject(Current, Formatting.Indented));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
