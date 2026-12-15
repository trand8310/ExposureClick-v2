using MainClient.Common;
using SharedCommunication;
using MainClient.Services;
using System;
using Prism.Mvvm;
using System.Runtime.CompilerServices;

namespace MainClient.ViewModels;

internal sealed class SettingsViewModel(SettingsStore store, RunLog log) : BindableBase
{
    private AppSetting Data => store.Current;
    internal AdvancedSettings OpenAdvanced() => new(store);

    private void Changed([CallerMemberName] string property = null)
    {
        store.Normalize();
        try { store.Save(); }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "保存设置失败");
            log.Write("保存设置失败，" + ex.Message);
        }
        RaisePropertyChanged(property);
    }

    public string TaskApiUrl { get => Data.TaskApiUrl; set { Data.TaskApiUrl = value; Changed(); } }
    public string TaskIdentify { get => Data.TaskIdentify; set { Data.TaskIdentify = value; Changed(); } }
    public string AllIpApiUrl { get => Data.AllIpApiUrl; set { Data.AllIpApiUrl = value; Changed(); } }
    public string DevApiUrl { get => Data.DevApiUrl; set { Data.DevApiUrl = value; Changed(); } }
    public string SmsName { get => Data.SmsName; set { Data.SmsName = value; Changed(); } }
    public string SmsPhone { get => Data.SmsPhone; set { Data.SmsPhone = value; Changed(); } }

    public int GetTaskInterval { get => Data.GetTaskInterval; set { Data.GetTaskInterval = value; Changed(); } }
    public int MaxParallel { get => Data.MaxParallel; set { Data.MaxParallel = value; Changed(); } }
    public int Multiple { get => Data.Multiple; set { Data.Multiple = value; Changed(); } }
    public int IpValiditySeconds { get => Data.IpValiditySeconds; set { Data.IpValiditySeconds = value; Changed(); } }
    public int MainResetInterval { get => Data.MainResetInterval; set { Data.MainResetInterval = value; Changed(); } }
    public int SubResetInterval { get => Data.SubResetInterval; set { Data.SubResetInterval = value; Changed(); } }
    public int SendSmsTimeout { get => Data.SendSmsTimeout; set { Data.SendSmsTimeout = value; Changed(); } }

    public bool IsHiddenMode { get => Data.IsHiddenMode; set { Data.IsHiddenMode = value; Changed(); } }
    internal event Action CacheModeChanged;
    internal void NotifyCacheMode() => RaisePropertyChanged(nameof(EnableCache));
    public bool EnableCache
    {
        get => Data.EnableCache;
        set
        {
            if (value == Data.EnableCache) return;
            Data.EnableCache = value;
            Changed();
            CacheModeChanged?.Invoke();
        }
    }

    internal event Action CacheTypesChanged;
    public bool AllowSameCookieCache
    {
        get => Data.AllowSameCookieCache;
        set
        {
            if (Data.AllowSameCookieCache == value) return;
            Data.AllowSameCookieCache = value;
            CacheTypesChanged?.Invoke();
            Changed();
        }
    }

    public bool UseDefaultJsCacheDuration
    {
        get => Data.UseDefaultJsCacheDuration;
        set
        {
            if (Data.UseDefaultJsCacheDuration == value) return;
            Data.UseDefaultJsCacheDuration = value;
            CacheTypesChanged?.Invoke();
            Changed();
        }
    }

    public int DefaultJsCacheMinutes
    {
        get => Data.DefaultJsCacheMinutes;
        set
        {
            value = Math.Clamp(value, 1, CacheProtocol.MaxJsMinutes);
            if (Data.DefaultJsCacheMinutes == value) return;
            Data.DefaultJsCacheMinutes = value;
            CacheTypesChanged?.Invoke();
            Changed();
        }
    }

    private bool HasType(CacheTypes type) => (Data.SharedCacheTypes & type) != 0;
    private void SetType(CacheTypes type, bool on, [CallerMemberName] string property = null)
    {
        if (HasType(type) == on) return;
        Data.SharedCacheTypes = on ? Data.SharedCacheTypes | type : Data.SharedCacheTypes & ~type;
        CacheTypesChanged?.Invoke();
        Changed(property);
    }

    public bool CacheImages { get => HasType(CacheTypes.Images); set => SetType(CacheTypes.Images, value); }
    public bool CacheScript { get => HasType(CacheTypes.Script); set => SetType(CacheTypes.Script, value); }
    public bool CacheStyle { get => HasType(CacheTypes.Style); set => SetType(CacheTypes.Style, value); }
    public bool CacheFont { get => HasType(CacheTypes.Font); set => SetType(CacheTypes.Font, value); }
    public bool CacheVideo { get => HasType(CacheTypes.Video); set => SetType(CacheTypes.Video, value); }
    public bool CacheGif { get => HasType(CacheTypes.Gif); set => SetType(CacheTypes.Gif, value); }
    public bool CacheJpg { get => HasType(CacheTypes.Jpg); set => SetType(CacheTypes.Jpg, value); }
    public bool CacheJpeg { get => HasType(CacheTypes.Jpeg); set => SetType(CacheTypes.Jpeg, value); }
    public bool CachePng { get => HasType(CacheTypes.Png); set => SetType(CacheTypes.Png, value); }
    public bool CacheBmp { get => HasType(CacheTypes.Bmp); set => SetType(CacheTypes.Bmp, value); }
    public bool CacheWebp { get => HasType(CacheTypes.Webp); set => SetType(CacheTypes.Webp, value); }
    public bool CacheOtherImage { get => HasType(CacheTypes.OtherImage); set => SetType(CacheTypes.OtherImage, value); }

    public bool OnceClick { get => Data.OnceClick; set { Data.OnceClick = value; Changed(); } }
    public bool UsingSystemDevs { get => Data.UsingSystemDevs; set { Data.UsingSystemDevs = value; Changed(); } }
    public bool IsProxyMode { get => Data.IsProxyMode; set { Data.IsProxyMode = value; Changed(); } }
    public bool RealIp { get => Data.RealIp; set { Data.RealIp = value; Changed(); } }
    public bool CheckIp { get => Data.CheckIp; set { Data.CheckIp = value; Changed(); } }
    public bool SendSms { get => Data.SendSms; set { Data.SendSms = value; Changed(); } }

    public bool UseRandom
    {
        get => Data.UsingDevIndex == 1;
        set { if (value) SelectLibrary(1); }
    }

    public bool UseReal
    {
        get => Data.UsingDevIndex == 2;
        set { if (value) SelectLibrary(2); }
    }

    private void SelectLibrary(int index)
    {
        if (Data.UsingDevIndex == index) return;
        Data.UsingDevIndex = index;
        Changed(nameof(UseRandom));
        RaisePropertyChanged(nameof(UseReal));
    }
}
