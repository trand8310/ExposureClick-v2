using System;
using System.Collections.Generic;
using System.Text;

namespace MainClient.Common
{
    public class AppSetting
    {
        public const string AppVertion = "2022.09.25.32";

        /// <summary>
        /// 短信接口
        /// </summary>
        public const string SmsApiUrl = "http://117.21.200.18:9000/sendsms.php";

        /// <summary>
        /// IP区域查询
        /// </summary>
        public const string QueryIpApiUrl = "http://117.21.200.141/queryip.php";


        [Newtonsoft.Json.JsonExtensionData]
        public IDictionary<string, Newtonsoft.Json.Linq.JToken> Extra { get; set; }

        public string AllIpApiUrl { get; set; }
        public string ApiHost { get; set; }
        public string TaskApiUrl { get; set; }
        /// <summary>
        /// 设备API接口
        /// </summary>
        public string DevApiUrl { get; set; }
        public string UpdateApiUrl { get; set; }
        /// <summary>
        /// 获取任务间隔(毫秒)
        /// </summary>
        public int GetTaskInterval { get; set; }
        /// <summary>
        /// 独立任务标识
        /// </summary>
        public string TaskIdentify { get; set; }
        public int MaxParallel { get; set; }

        public int UVInterval { get; set; }

        public bool IsHiddenMode { get; set; }
        public bool IsProxyMode { get; set; }
        /// <summary>代理 IP 有效时长（秒）；0 表示不限制。</summary>
        public int IpValiditySeconds { get; set; }

        /// <summary>
        /// 任务倍数
        /// </summary>
        public int Multiple { get; set; }
        /// <summary>
        /// 任务倍数间隔
        /// </summary>
        public int MultipleInterval { get; set; }

        public bool RealIp { get; set; }

        /// <summary>
        /// 主进程重置时间
        /// </summary>
        public int MainResetInterval { get; set; }
        /// <summary>
        /// 子进程重置时间
        /// </summary>
        public int SubResetInterval { get; set; }
        /// <summary>
        /// 短信服务
        /// </summary>
        public bool SendSms { get; set; }
        /// <summary>
        /// 名称
        /// </summary>
        public string SmsName { get; set; }
        public string SmsPhone { get; set; }
        public int SendSmsTimeout { get; set; }
        /// <summary>
        /// 使用系统设备信息
        /// </summary>
        public bool UsingSystemDevs { get; set; }
        public int UsingDevIndex { get; set; }
        public bool CheckIp { get; set; }
        public bool OnceClick { get; set; }
        // 保留原有 EnableCache 配置键，两个入口写入同一个模式，允许都关闭。
        private enum CacheMode { Off, Local, Shared }
        private CacheMode cacheMode;
        public bool EnableCache
        {
            get => cacheMode == CacheMode.Local;
            set
            {
                if (value) cacheMode = CacheMode.Local;
                else if (EnableCache) cacheMode = CacheMode.Off;
            }
        }

        public bool EnableSharedCache
        {
            get => cacheMode == CacheMode.Shared;
            set
            {
                if (value) cacheMode = CacheMode.Shared;
                else if (EnableSharedCache) cacheMode = CacheMode.Off;
            }
        }

        public bool AllowSameCookieCache { get; set; }
        public bool UseDefaultJsCacheDuration { get; set; } = true;
        public int DefaultJsCacheMinutes { get; set; } = SharedCommunication.CacheProtocol.DefaultJsMinutes;

        [Newtonsoft.Json.JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
        public SharedCommunication.CacheTypes SharedCacheTypes { get; set; } = SharedCommunication.CacheTypes.All;

    }
}
