using MainClient.Common;
using MainClient.Services;
using System;
using Prism.Mvvm;
using System.Runtime.CompilerServices;

namespace MainClient.ViewModels;

internal sealed class SettingsViewModel(SettingsStore store, RunLog log) : BindableBase
{
    private AppSetting Data => store.Current;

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
    public int UVInterval { get => Data.UVInterval; set { Data.UVInterval = value; Changed(); } }
    public int MaxParallel { get => Data.MaxParallel; set { Data.MaxParallel = value; Changed(); } }
    public int Multiple { get => Data.Multiple; set { Data.Multiple = value; Changed(); } }
    public int IpValiditySeconds { get => Data.IpValiditySeconds; set { Data.IpValiditySeconds = value; Changed(); } }
    public int MainResetInterval { get => Data.MainResetInterval; set { Data.MainResetInterval = value; Changed(); } }
    public int SubResetInterval { get => Data.SubResetInterval; set { Data.SubResetInterval = value; Changed(); } }
    public int SendSmsTimeout { get => Data.SendSmsTimeout; set { Data.SendSmsTimeout = value; Changed(); } }

    public bool IsHiddenMode { get => Data.IsHiddenMode; set { Data.IsHiddenMode = value; Changed(); } }
    public bool EnableCache { get => Data.EnableCache; set { Data.EnableCache = value; Changed(); } }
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
