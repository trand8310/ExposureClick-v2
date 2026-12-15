using MainClient.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MainClient.Common
{

    public class DevHelper
    {
        public static readonly WeightedRandom<DesktopScreenProfile>
            DesktopScreens = new WeightedRandom<DesktopScreenProfile>(

                // 1920×1080：30%
                (new DesktopScreenProfile(1920, 1080, 1.0), 22),
                (new DesktopScreenProfile(1920, 1080, 1.25), 3),
                (new DesktopScreenProfile(1920, 1080, 1.5), 3),
                (new DesktopScreenProfile(1920, 1080, 2.0), 2),

                // 1536×864：10%
                (new DesktopScreenProfile(1536, 864, 1.25), 8),
                (new DesktopScreenProfile(1536, 864, 1.0), 2),

                // 1366×768：9%
                (new DesktopScreenProfile(1366, 768, 1.0), 8),
                (new DesktopScreenProfile(1366, 768, 1.25), 1),

                // 2560×1440：8%
                (new DesktopScreenProfile(2560, 1440, 1.0), 6),
                (new DesktopScreenProfile(2560, 1440, 1.5), 1),
                (new DesktopScreenProfile(2560, 1440, 2.0), 1),

                // 1280×720：6%
                (new DesktopScreenProfile(1280, 720, 1.0), 4),
                (new DesktopScreenProfile(1280, 720, 1.5), 2),

                // 1280×1200：6%
                (new DesktopScreenProfile(1280, 1200, 1.0), 3),
                (new DesktopScreenProfile(1280, 1200, 1.5), 3),

                // 1600×900：4%
                (new DesktopScreenProfile(1600, 900, 1.0), 3),
                (new DesktopScreenProfile(1600, 900, 1.25), 1),

                // 1440×900：3%
                (new DesktopScreenProfile(1440, 900, 1.0), 2),
                (new DesktopScreenProfile(1440, 900, 2.0), 1),

                // 1680×1050：3%
                (new DesktopScreenProfile(1680, 1050, 1.0), 3),

                // 1920×1200：3%
                (new DesktopScreenProfile(1920, 1200, 1.0), 2),
                (new DesktopScreenProfile(1920, 1200, 1.25), 1),

                // 1280×800：3%
                (new DesktopScreenProfile(1280, 800, 1.0), 2),
                (new DesktopScreenProfile(1280, 800, 2.0), 1),

                // 1360×768：2%
                (new DesktopScreenProfile(1360, 768, 1.0), 2),

                // 3840×2160：2%
                (new DesktopScreenProfile(3840, 2160, 1.0), 2),

                // 1280×1024：2%
                (new DesktopScreenProfile(1280, 1024, 1.0), 2),

                // 1707×1067：2%
                (new DesktopScreenProfile(1707, 1067, 1.5), 2),

                // 2048×1152：2%
                (new DesktopScreenProfile(2048, 1152, 1.25), 2),

                // 3440×1440：2%
                (new DesktopScreenProfile(3440, 1440, 1.0), 2),

                // 1024×768：1%
                (new DesktopScreenProfile(1024, 768, 1.0), 1),

                // 1400×1050：1%
                (new DesktopScreenProfile(1400, 1050, 1.0), 1),

                // 2560×1600：1%
                (new DesktopScreenProfile(2560, 1600, 1.0), 1)
            );

        public static readonly WeightedRandom<DesktopScreenProfile>
            IPhoneScreens = new WeightedRandom<DesktopScreenProfile>(

                // iPhone 11 / XR：16%
                (new DesktopScreenProfile(414, 896, 2.0), 16),

                // iPhone 12 / 13 / 14 / 16e：19%
                (new DesktopScreenProfile(390, 844, 3.0), 19),

                // iPhone 14 Pro / 15 / 15 Pro / 16：15%
                (new DesktopScreenProfile(393, 852, 3.0), 15),

                // iPhone 16 Pro / 17 / 17 Pro：13%
                (new DesktopScreenProfile(402, 874, 3.0), 13),

                // iPhone 16 Pro Max / 17 Pro Max：9%
                (new DesktopScreenProfile(440, 956, 3.0), 9),

                // iPhone 14 Pro Max / 15 Plus / 15 Pro Max /
                // iPhone 16 Plus：7%
                (new DesktopScreenProfile(430, 932, 3.0), 7),

                // iPhone 12 Pro Max / 13 Pro Max / 14 Plus：5%
                (new DesktopScreenProfile(428, 926, 3.0), 5),

                // iPhone X / XS / 11 Pro：4%
                (new DesktopScreenProfile(375, 812, 3.0), 4),

                // iPhone 12 mini / 13 mini：4%
                (new DesktopScreenProfile(375, 812, 3.0), 4),

                // iPhone SE 2 / SE 3 / iPhone 8：3%
                (new DesktopScreenProfile(375, 667, 2.0), 3),

                // iPhone 6 Plus / 7 Plus / 8 Plus：2%
                (new DesktopScreenProfile(414, 736, 3.0), 2),

                // iPhone Air：2%
                (new DesktopScreenProfile(420, 912, 3.0), 2),

                // iPhone 6 / 7：1%
                (new DesktopScreenProfile(375, 667, 2.0), 1)
            );

        public static readonly WeightedRandom<DesktopScreenProfile>
            IPadScreens = new WeightedRandom<DesktopScreenProfile>(

                // iPad 9.7 / Air 早期 / mini 早期：15%
                (new DesktopScreenProfile(768, 1024, 2.0), 15),

                // iPad 10.2：14%
                (new DesktopScreenProfile(810, 1080, 2.0), 14),

                // iPad 10 / 11-inch (A16)：15%
                (new DesktopScreenProfile(820, 1180, 2.0), 15),

                // iPad Air 10.9 / Air 11：15%
                (new DesktopScreenProfile(820, 1180, 2.0), 15),

                // iPad mini 8.3：10%
                (new DesktopScreenProfile(744, 1133, 2.0), 10),

                // iPad Pro 11 (早期)：9%
                (new DesktopScreenProfile(834, 1194, 2.0), 9),

                // iPad Pro 11 (新款)：7%
                (new DesktopScreenProfile(834, 1210, 2.0), 7),

                // iPad Pro 12.9：6%
                (new DesktopScreenProfile(1024, 1366, 2.0), 6),

                // iPad Air 13：4%
                (new DesktopScreenProfile(1024, 1366, 2.0), 4),

                // iPad Pro 13：3%
                (new DesktopScreenProfile(1032, 1376, 2.0), 3),

                // iPad Air 10.5 / Pro 10.5：2%
                (new DesktopScreenProfile(834, 1112, 2.0), 2)
            );

        public static readonly WeightedRandom<DesktopScreenProfile>
            AndroidScreens = new WeightedRandom<DesktopScreenProfile>(

                // 360×800：16%
                (new DesktopScreenProfile(360, 800, 3.0), 10),
                (new DesktopScreenProfile(360, 800, 2.75), 4),
                (new DesktopScreenProfile(360, 800, 2.0), 2),

                // 384×832：12%
                (new DesktopScreenProfile(384, 832, 2.8125), 9),
                (new DesktopScreenProfile(384, 832, 3.0), 3),

                // 393×873：10%
                (new DesktopScreenProfile(393, 873, 2.75), 7),
                (new DesktopScreenProfile(393, 873, 3.0), 3),

                // 360×780：9%
                (new DesktopScreenProfile(360, 780, 3.0), 8),
                (new DesktopScreenProfile(360, 780, 2.75), 1),

                // 412×915：8%
                (new DesktopScreenProfile(412, 915, 2.625), 6),
                (new DesktopScreenProfile(412, 915, 2.75), 2),

                // 385×854：7%
                (new DesktopScreenProfile(385, 854, 2.8), 5),
                (new DesktopScreenProfile(385, 854, 3.0), 2),

                // 384×854：6%
                (new DesktopScreenProfile(384, 854, 2.8125), 4),
                (new DesktopScreenProfile(384, 854, 3.0), 2),

                // 412×892：5%
                (new DesktopScreenProfile(412, 892, 2.625), 4),
                (new DesktopScreenProfile(412, 892, 3.0), 1),

                // 360×806：5%
                (new DesktopScreenProfile(360, 806, 3.0), 4),
                (new DesktopScreenProfile(360, 806, 2.75), 1),

                // 393×851：4%
                (new DesktopScreenProfile(393, 851, 2.75), 4),

                // 412×924：4%
                (new DesktopScreenProfile(412, 924, 2.625), 4),

                // 360×760：3%
                (new DesktopScreenProfile(360, 760, 3.0), 3),

                // 432×960：3%
                (new DesktopScreenProfile(432, 960, 2.5), 3),

                // 393×852：2%
                (new DesktopScreenProfile(393, 852, 3.0), 2),

                // 384×857：2%
                (new DesktopScreenProfile(384, 857, 2.8125), 2),

                // 400×889：2%
                (new DesktopScreenProfile(400, 889, 2.7), 2),

                // 448×997：1%
                (new DesktopScreenProfile(448, 997, 3.0), 1),

                // 360×640：1%
                (new DesktopScreenProfile(360, 640, 2.0), 1)
            );



        private readonly AppSetting _setting = null;
        private readonly IHttpClientFactory _httpClientFactory = null;
        public static SemaphoreSlim _mutex = new SemaphoreSlim(1);
        public DevHelper(AppSetting setting, IHttpClientFactory httpClientFactory)
        {
            _setting = setting;
            _httpClientFactory = httpClientFactory;
        }


        private static long CreateIMEI(long imei)
        {
            var current = imei;
            var checksum = 0;
            for (int i = 0; i < 7; i++)
            {
                var d1 = (int)(current % 10) * 2;
                current = current / 10;
                var d0 = (int)(current % 10);
                current = current / 10;
                checksum += +d0 + d1 / 10 + d1 % 10;
            }
            checksum = 10 - (checksum % 10);
            if (checksum == 10)
                checksum = 0;
            return imei * 10 + checksum;
        }
        /// <summary>
        /// IMEI
        /// </summary>
        /// <returns></returns>
        public static string GetImei()
        {
            var imei = CreateIMEI(System.DateTime.Now.Ticks % 100000000000000).ToString();
            if (imei.Length > 15)
            {
                imei = imei.Substring(0, 15);
            }
            return imei;
        }
        /// <summary>
        /// AndroidId
        /// </summary>
        /// <returns></returns>
        public static string GetAndroidId()
        {
            long i = 1;
            foreach (byte b in Guid.NewGuid().ToByteArray())
                i *= ((int)b + 1);
            return string.Format("{0:x}", i - DateTime.Now.Ticks);
        }
        /// <summary>
        ///IDFA
        /// </summary>
        /// <returns></returns>
        public static string GetIdfa()
        {
            string uuid = Guid.NewGuid().ToString("D");
            if (uuid[14] != '4')
            {
                char[] ch = uuid.ToCharArray();
                ch[14] = '4';
                uuid = new string(ch);
            }
            return uuid;
        }
        //
        //__OS__//1位数字,取0~3。0表示Android，1表示iOS，2表示Windows Phone，3表示其他
        public static OSType GetOS(string userAgent)
        {
            var tmp = userAgent.ToLower();
            if (tmp.Contains("android"))
                return OSType.ANDROID;
            else if (tmp.Contains("iphone") || tmp.Contains("ipad"))
                return OSType.IOS;
            else if (tmp.ToLower().Contains("windows phone"))
                return OSType.WINDOWS_PHONE;
            return OSType.OTHER;
        }



        private async Task<(JArray Data, string Error)> ReadDevicesAsync(OSType os, string brand, CancellationToken token)
        {
            if (!Uri.TryCreate(_setting.DevApiUrl, UriKind.Absolute, out var endpoint) ||
                (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
                return (null, "设备接口地址无效");

            string query = os switch
            {
                OSType.IOS => "type=ios&count=200",
                OSType.WINDOWS => "count=1&type=win",
                OSType.ANDROID => "type=android&count=200",
                _ => throw new ArgumentOutOfRangeException(nameof(os))
            };
            if (!string.IsNullOrWhiteSpace(brand))
                query += "&brand=" + Uri.EscapeDataString(brand);
            var url = new UriBuilder(endpoint);
            url.Query = string.IsNullOrEmpty(endpoint.Query) ? query : endpoint.Query.TrimStart('?') + "&" + query;

            string json;
            await _mutex.WaitAsync(token);
            try
            {
                using var client = _httpClientFactory.CreateClient();
                using var response = await client.GetAsync(url.Uri, token);
                if (!response.IsSuccessStatusCode)
                    return (null, $"设备接口返回 HTTP {(int)response.StatusCode}");
                json = await response.Content.ReadAsStringAsync(token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return (null, "设备接口请求超时");
            }
            catch (HttpRequestException ex)
            {
                token.ThrowIfCancellationRequested();
                return (null, $"设备接口请求失败（{ex.HttpRequestError}）");
            }
            finally
            {
                _mutex.Release();
            }

            if (string.IsNullOrWhiteSpace(json)) return (null, "设备接口返回空内容");
            try
            {
                if (JToken.Parse(json) is not JObject response || response["data"] is not JArray items)
                    return (null, "设备接口响应缺少 data 数组");
                if (items.Count == 0) return (null, "设备接口返回的设备列表为空");
                return (items, null);
            }
            catch (JsonException)
            {
                return (null, "设备接口响应不是有效的 JSON");
            }
        }

        #region 设备缓存和品牌分配

        /// <summary>
        /// 一种系统设备对应一个池。Android 再按品牌分池。
        /// </summary>
        private sealed class DevicePool
        {
            // 只缓存已通过本批校验的设备。
            public ConcurrentQueue<JObject> Devices { get; } = new();

            public SemaphoreSlim RefillLock { get; } =
                new SemaphoreSlim(1, 1);
        }

        /// <summary>
        /// 一种品牌比例配置中的一个分配项。
        /// Brand 为 null 表示不指定品牌。
        /// </summary>
        private sealed class BrandAllocationItem
        {
            public string Brand { get; set; }

            public decimal Weight { get; set; }

            // 成功从设备池取出的数量。
            public long Consumed { get; set; }

            // 已选择该品牌，但尚未完成取设备的请求数量。
            public long Reserved { get; set; }
        }

        /// <summary>
        /// 一种品牌比例配置对应一套分配状态。
        /// 相同配置的多个任务共享这套状态。
        /// </summary>
        private sealed class BrandAllocation
        {
            public List<BrandAllocationItem> Items { get; set; }

            public object SyncRoot { get; } = new object();
        }

        /// <summary>
        /// 解析后的配置及其规范化键。
        /// </summary>
        private sealed class ParsedBrandConfiguration
        {
            public string Key { get; set; }

            public List<BrandAllocationItem> Items { get; set; }
        }

        // Android 按品牌共享缓存。
        // 空字符串表示不指定品牌。
        private readonly ConcurrentDictionary<string, DevicePool>
            _androidDevicePools =
                new ConcurrentDictionary<string, DevicePool>();

        // 同一套比例配置共享一套分配计数。
        private readonly ConcurrentDictionary<string, BrandAllocation>
            _brandAllocations =
                new ConcurrentDictionary<string, BrandAllocation>();

        private readonly DevicePool _iosDevicePool = new DevicePool();
        private readonly DevicePool _windowsDevicePool = new DevicePool();

        /// <summary>
        /// 获取设备信息。
        /// Android 按任务配置分配品牌。iOS 和 Windows 使用各自的设备池。
        /// </summary>
        public async Task<JToken> GetDevByOS(OSType os, string deviceBrands = null) =>
            (await FetchDeviceAsync(os, deviceBrands, CancellationToken.None)).Device;

        internal async Task<(JObject Device, string Error)> FetchDeviceAsync(
            OSType os, string deviceBrands, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (os == OSType.IOS)
                return await GetDeviceFromPool(os, _iosDevicePool, null, token);
            if (os == OSType.WINDOWS)
                return await GetDeviceFromPool(os, _windowsDevicePool, null, token);
            if (os != OSType.ANDROID)
                return (null, "不支持的设备类型");

            BrandAllocation allocation =
                GetOrCreateAllocation(deviceBrands);

            BrandAllocationItem selected;

            lock (allocation.SyncRoot)
            {
                selected = SelectBrand(allocation);

                // 在异步取设备之前预留配额。
                selected.Reserved++;
            }

            bool succeeded = false;

            try
            {
                var pool = GetOrCreateAndroidPool(selected.Brand);
                var result = await GetDeviceFromPool(os, pool, selected.Brand, token);
                succeeded = result.Device != null;
                return result;
            }
            finally
            {
                lock (allocation.SyncRoot)
                {
                    selected.Reserved--;

                    if (succeeded)
                    {
                        selected.Consumed++;
                    }
                }
            }
        }

        /// <summary>
        /// 获取或创建某个品牌的 Android 设备池。
        /// brand 为 null 或空字符串时，表示不指定品牌。
        /// </summary>
        private DevicePool GetOrCreateAndroidPool(string brand)
        {
            string key = string.IsNullOrWhiteSpace(brand)
                ? string.Empty
                : brand.Trim().ToLowerInvariant();

            return _androidDevicePools.GetOrAdd(
                key,
                _ => new DevicePool());
        }

        /// <summary>
        /// 根据任务配置获取或创建品牌分配状态。
        /// 配置内容相同但行顺序不同，也会使用同一套状态。
        /// </summary>
        private BrandAllocation GetOrCreateAllocation(string deviceBrands)
        {
            ParsedBrandConfiguration parsed =
                ParseBrandConfiguration(deviceBrands);

            return _brandAllocations.GetOrAdd(
                parsed.Key,
                _ => new BrandAllocation
                {
                    Items = parsed.Items
                });
        }

        /// <summary>
        /// 解析并校验品牌比例配置。
        /// 示例：
        /// vivo:50
        /// oppo:40
        /// 剩余 10% 自动作为不指定品牌。
        /// </summary>
        private ParsedBrandConfiguration ParseBrandConfiguration(
            string deviceBrands)
        {
            // 品牌名、手动填写的比例；null 表示没有填写比例。
            var brands = new Dictionary<string, decimal?>(
                StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(deviceBrands))
            {
                // 支持 <br>、<br/>、<br /> 以及普通换行。
                string normalized = System.Text.RegularExpressions.Regex.Replace(
                    deviceBrands,
                    @"<br\s*/?>",
                    "\n",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                string[] lines = normalized.Split(
                    new[] { '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries);

                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim();

                    if (line.Length == 0)
                    {
                        continue;
                    }

                    string[] parts = line.Split(':');

                    if (parts.Length > 2)
                    {
                        throw new FormatException(
                            $"设备品牌配置格式错误：{line}。");
                    }

                    string brand = parts[0].Trim().ToLowerInvariant();

                    if (string.IsNullOrWhiteSpace(brand))
                    {
                        throw new FormatException(
                            $"设备品牌不能为空：{line}。");
                    }

                    if (brands.ContainsKey(brand))
                    {
                        throw new FormatException(
                            $"设备品牌重复：{brand}。");
                    }

                    decimal? weight = null;

                    if (parts.Length == 2)
                    {
                        string weightText = parts[1].Trim();

                        if (!decimal.TryParse(
                                weightText,
                                NumberStyles.Number,
                                CultureInfo.InvariantCulture,
                                out decimal parsedWeight)
                            || parsedWeight < 0
                            || parsedWeight > 100)
                        {
                            throw new FormatException(
                                $"设备品牌比例必须在 0 到 100 之间：{line}。");
                        }

                        weight = parsedWeight;
                    }

                    brands.Add(brand, weight);
                }
            }

            bool hasSpecifiedWeight = brands.Values.Any(x => x.HasValue);
            bool hasUnspecifiedWeight = brands.Values.Any(x => !x.HasValue);

            if (hasSpecifiedWeight && hasUnspecifiedWeight)
            {
                throw new FormatException(
                    "设备品牌配置不能混用指定比例和不指定比例的写法。");
            }

            var items = new List<BrandAllocationItem>();

            if (hasSpecifiedWeight)
            {
                decimal totalWeight = brands.Values.Sum(x => x.Value);

                if (totalWeight > 100m)
                {
                    throw new FormatException(
                        $"设备品牌比例之和不能超过 100，当前为 {totalWeight}。");
                }

                items.AddRange(
                    brands
                        .OrderBy(x => x.Key, StringComparer.Ordinal)
                        .Select(x => new BrandAllocationItem
                        {
                            Brand = x.Key,
                            Weight = x.Value.Value
                        }));

                decimal otherWeight = 100m - totalWeight;

                if (otherWeight > 0)
                {
                    items.Add(new BrandAllocationItem
                    {
                        Brand = null,
                        Weight = otherWeight
                    });
                }
            }
            else if (brands.Count > 0)
            {
                // 不指定比例时平均分配。
                decimal averageWeight = 100m / brands.Count;

                items.AddRange(
                    brands.Keys
                        .OrderBy(x => x, StringComparer.Ordinal)
                        .Select(brand => new BrandAllocationItem
                        {
                            Brand = brand,
                            Weight = averageWeight
                        }));
            }
            else
            {
                // 配置为空时，100% 不指定品牌。
                items.Add(new BrandAllocationItem
                {
                    Brand = null,
                    Weight = 100m
                });
            }

            string key = JsonConvert.SerializeObject(
                items.Select(x => new
                {
                    x.Brand,
                    x.Weight
                }));

            return new ParsedBrandConfiguration
            {
                Key = key,
                Items = items
            };
        }
        /// <summary>
        /// 选择当前最需要补足的品牌。
        /// 调用此方法时必须持有 allocation.SyncRoot。
        /// </summary>
        private BrandAllocationItem SelectBrand(
            BrandAllocation allocation)
        {
            long total = allocation.Items.Sum(
                x => x.Consumed + x.Reserved);

            return allocation.Items
                .Where(x => x.Weight > 0)
                .OrderByDescending(x =>
                    (total + 1) * x.Weight / 100m
                    - (x.Consumed + x.Reserved))
                .First();
        }

        /// <summary>
        /// 优先从缓存取设备，缓存为空时按系统和品牌补货。
        /// </summary>
        private async Task<(JObject Device, string Error)> GetDeviceFromPool(
            OSType os, DevicePool pool, string brand, CancellationToken token)
        {
            if (pool.Devices.TryDequeue(out var device)) return (device, null);

            await pool.RefillLock.WaitAsync(token);
            try
            {
                if (pool.Devices.TryDequeue(out device)) return (device, null);
                // 同一 UV 使用同一设备池。整批不合格才补下一批，避免重复计算品牌配额。
                const int maxBatches = 3;
                string rejected = null;
                for (int batch = 0; batch < maxBatches; batch++)
                {
                    token.ThrowIfCancellationRequested();
                    var (items, error) = await ReadDevicesAsync(os, brand, token);
                    if (error != null) return (null, error);

                    // 第一条合格设备留给当前 UV，其余合格设备按顺序分给后续 UV。
                    JObject first = null;
                    string invalid = null;
                    foreach (var item in items)
                    {
                        token.ThrowIfCancellationRequested();
                        if (item is JObject candidate && MobileDeviceFilter.RejectionReason(os, candidate) is string reason)
                        {
                            rejected = reason;
                            continue;
                        }
                        var result = ValidateDevice(item);
                        if (result.Device == null) { invalid = result.Error; continue; }
                        if (first == null) first = result.Device;
                        else pool.Devices.Enqueue(result.Device);
                    }
                    if (first != null) return (first, null);
                    if (invalid != null && rejected == null) return (null, invalid);
                }
                return (null, $"连续 {maxBatches} 批未取得合适的手机设备，最近过滤原因：{rejected}");
            }
            finally
            {
                pool.RefillLock.Release();
            }
        }

        private static (JObject Device, string Error) ValidateDevice(JToken item)
        {
            if (item is not JObject device) return (null, "设备接口返回的设备记录格式有误");
            if (device["ua"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)device["ua"]))
                return (null, "设备信息缺少有效UA");
            return (device, null);
        }

        #endregion














        /// <summary>
        /// 获取设备信息
        /// </summary>
        /// <param name="os"></param>
        /// <returns></returns>
        public JObject GetRandomDevByOS(OSType os)
        {
            if (os == OSType.IOS)
            {
                var jo = new JObject();
                jo.Add("idfa", DevHelper.GetIdfa());
                jo.Add("imei", DevHelper.GetImei());
                jo.Add("mac", CommonHelper.GetRandomMacAddress());
                return jo;
            }
            else if (os == OSType.ANDROID)
            {

                var jo = new JObject();
                jo.Add("android_id", DevHelper.GetAndroidId());
                jo.Add("imei", DevHelper.GetImei().ToLower());
                jo.Add("mac", CommonHelper.GetRandomMacAddress().ToUpper());
                return jo;
            }
            return null;
        }


        public enum DeviceScreenType
        {
            Auto = 0,
            Desktop = 1,
            IPhone = 2,
            IPad = 3,
            Android = 4
        }

        public DesktopScreenProfile GetDevScreen(
            string ua,
            DeviceScreenType deviceType = DeviceScreenType.Auto)
        {
            // 如果调用方已经明确设备类型，优先使用
            if (deviceType != DeviceScreenType.Auto)
            {
                return GetScreenByType(deviceType);
            }
            if (string.IsNullOrWhiteSpace(ua))
            {
                return DesktopScreens.Next();
            }
            // 忽略大小写
            string agent = ua.ToLowerInvariant();

            // 1. iPad / iPadOS
            if (agent.Contains("ipad"))
            {
                return IPadScreens.Next();
            }
            // 2. iPhone / iPod touch / iOS
            if (agent.Contains("iphone") || agent.Contains("ipod"))
            {
                return IPhoneScreens.Next();
            }
            // 3. Android
            if (agent.Contains("android"))
            {
                return AndroidScreens.Next();
            }
            // 4. Windows / macOS / Linux / 未识别
            return DesktopScreens.Next();
        }

        private DesktopScreenProfile GetScreenByType(DeviceScreenType type)
        {
            switch (type)
            {
                case DeviceScreenType.IPhone:
                    return IPhoneScreens.Next();
                case DeviceScreenType.IPad:
                    return IPadScreens.Next();
                case DeviceScreenType.Android:
                    return AndroidScreens.Next();
                default:
                    return DesktopScreens.Next();
            }
        }


    }
}
