namespace MainClient.Common
{
    using Newtonsoft.Json.Linq;
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using static System.Net.WebRequestMethods;

    public class ProxyTester
    {
        private readonly List<string> _testUrls;
        private readonly TimeSpan _timeout;

        public ProxyTester(IEnumerable<string> testUrls = null, int timeoutSeconds = 30)
        {
            if (timeoutSeconds <= 0)
                throw new ArgumentOutOfRangeException("timeoutSeconds");

            if (testUrls == null || !testUrls.Any())
            {
                _testUrls = new List<string>
                {
                    "http://211.154.24.179:9000/api/dash/ipinfo.php",
                    "http://117.21.200.221/api/dash/ipinfo.php",
                    "http://117.21.200.18:9000/api/dash/ipinfo.php",
                    "http://ip-api.com/json/?lang=zh-CN",
                    "https://ipinfo.io/json"
                };
            }
            else
            {
                _testUrls = testUrls
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToList();
            }

            _timeout = TimeSpan.FromSeconds(timeoutSeconds);
        }

        #region 单代理检测

        /// <summary>
        /// 多接口并发检测代理。
        /// 第一个 HTTP 成功的接口优先返回。
        /// </summary>
        public async Task<ProxyTestResult> TestAsync(
            string proxyAddress = null,
            CancellationToken cancellationToken = default(CancellationToken),
            string protocol = null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(proxyAddress))
            {
                proxyAddress = ProxyFailureClassifier.Address(
                    proxyAddress, protocol);
            }

            using (var cts = CancellationTokenSource
                .CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(_timeout);

                var tasks = _testUrls.Select(url =>
                    TryRequestAsync(url, proxyAddress, cts.Token)
                ).ToList();

                var failures = new List<string>();

                try
                {
                    while (tasks.Count > 0)
                    {
                        var finished = await Task.WhenAny(tasks)
                            .ConfigureAwait(false);

                        tasks.Remove(finished);

                        var result = await finished.ConfigureAwait(false);

                        cancellationToken.ThrowIfCancellationRequested();

                        if (result.IsValid)
                        {
                            cts.Cancel();
                            return result;
                        }

                        failures.Add(
                            result.SuccessUrl + ": " +
                            result.ErrorMessage);
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    return new ProxyTestResult
                    {
                        Proxy = proxyAddress ?? "",
                        IsValid = false,
                        ErrorMessage = "全部测试站点请求失败: " +
                                       string.Join(" | ", failures)
                    };
                }
                finally
                {
                    cts.Cancel();

                    // TryRequestAsync 内部已处理请求异常。
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region 批量代理检测

        /// <summary>
        /// 批量检测代理，保留输入顺序。
        /// </summary>
        public async Task<List<ProxyTestResult>> TestManyAsync(
            IEnumerable<string> proxies,
            int maxDegreeOfParallelism = 10)
        {
            if (proxies == null)
                throw new ArgumentNullException("proxies");

            if (maxDegreeOfParallelism <= 0)
                throw new ArgumentOutOfRangeException(
                    "maxDegreeOfParallelism");

            using (var throttler = new SemaphoreSlim(
                maxDegreeOfParallelism))
            {
                var tasks = proxies.Select(async proxy =>
                {
                    await throttler.WaitAsync().ConfigureAwait(false);

                    try
                    {
                        return await TestAsync(proxy)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        throttler.Release();
                    }
                }).ToArray();

                var results = await Task.WhenAll(tasks)
                    .ConfigureAwait(false);

                return results.ToList();
            }
        }

        #endregion

        #region 获取代理出口 IP

        /// <summary>
        /// 多个 IP 查询接口同时请求。
        /// 返回最快成功解析出的 IP。
        /// 全部失败返回 null。
        /// </summary>
        public async Task<string> GetIpInfo(
            string proxy,
            string fields = "query",
            CancellationToken cancellationToken = default(CancellationToken),
            string protocol = null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(proxy))
            {
                proxy = ProxyFailureClassifier.Address(proxy, protocol);
            }

            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(_timeout);
                var tasks = _testUrls.Select(url => TryGetIpAsync(url, proxy, fields, cts.Token)).ToList();
                try
                {
                    while (tasks.Count > 0)
                    {
                        var finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                        tasks.Remove(finished);
                        string ip = await finished.ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!string.IsNullOrWhiteSpace(ip))
                        {
                            cts.Cancel();
                            return ip;
                        }
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    return null;
                }
                finally
                {
                    cts.Cancel();

                    // 等待其他请求响应取消并释放连接。
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// 单个接口获取 IP。
        /// </summary>
        private async Task<string> TryGetIpAsync(
            string url,
            string proxy,
            string fields,
            CancellationToken cancellationToken)
        {
            try
            {
                using (var handler = CreateHandler(proxy))
                using (var client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(30);// Timeout.InfiniteTimeSpan;

                    // ip-api 支持指定返回字段。
                    if (url.IndexOf("ip-api.com",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string requestedFields =
                            string.IsNullOrWhiteSpace(fields)
                                ? "query"
                                : fields;

                        // 必须包含 query，才能取得 IP。
                        bool hasQuery = requestedFields
                            .Split(',')
                            .Any(x => x.Trim().Equals(
                                "query",
                                StringComparison.OrdinalIgnoreCase));

                        if (!hasQuery)
                            requestedFields += ",query";

                        // 避免原 URL 已经指定 fields 后重复追加。
                        if (url.IndexOf("fields=", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            url += (url.Contains("?") ? "&" : "?")
                                + "fields="
                                + Uri.EscapeDataString(requestedFields);
                        }
                    }

                    using (var response = await client.GetAsync(
                        url,
                        HttpCompletionOption.ResponseContentRead,
                        cancellationToken).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                            return null;

                        string data = await response.Content
                            .ReadAsStringAsync()
                            .ConfigureAwait(false);

                        return ParseIp(data);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("TryGetIpAsync: " + url + " " + ex.Message);

                return null;
            }
        }

        #endregion

        #region HTTP 请求

        /// <summary>
        /// 单个 URL 的代理连通性检测。
        /// </summary>
        private async Task<ProxyTestResult> TryRequestAsync(string url, string proxyAddress, CancellationToken cancellationToken)
        {
            var result = new ProxyTestResult
            {
                Proxy = proxyAddress ?? "",
                SuccessUrl = url
            };

            var sw = Stopwatch.StartNew();

            try
            {
                using (var handler = CreateHandler(proxyAddress))
                using (var client = new HttpClient(handler))
                {
                    client.Timeout = Timeout.InfiniteTimeSpan;

                    using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
                    {
                        result.StatusCode = response.StatusCode;
                        result.IsValid = response.IsSuccessStatusCode;
                        if (result.IsValid)
                        {
                            result.Data = await response.Content
                                .ReadAsStringAsync()
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            result.ErrorMessage = "HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                result.IsValid = false;
                result.ErrorMessage = "请求已取消或超时";
            }
            catch (Exception ex)
            {
                result.IsValid = false;
                result.ErrorMessage = ex.Message;
            }
            finally
            {
                sw.Stop();
                result.ElapsedMilliseconds = sw.ElapsedMilliseconds;
            }

            return result;
        }

        #endregion

        #region 公共 HTTP 配置

        /// <summary>
        /// 创建 HTTP 请求 Handler。
        /// </summary>
        private static HttpClientHandler CreateHandler(string proxy)
        {
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                UseProxy = !string.IsNullOrWhiteSpace(proxy)
            };

            if (handler.UseProxy)
            {
                handler.Proxy = new WebProxy(proxy, false);
            }

            return handler;
        }

        #endregion

        #region IP 解析

        /// <summary>
        /// 解析不同接口返回的 IP。
        /// </summary>
        private static string ParseIp(string data)
        {
            if (string.IsNullOrWhiteSpace(data))
                return null;

            data = data.Trim();

            // 兼容直接返回纯 IP。
            IPAddress address;

            if (IPAddress.TryParse(data, out address))
                return address.ToString();

            try
            {
                var json = JToken.Parse(data);

                // ip-api 返回 status=fail 时直接放弃。
                var status = json.Type == JTokenType.Object
                    ? json["status"]
                    : null;

                if (status != null &&
                    string.Equals(status.ToString(), "fail",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                string[] keys =
                {
                    "query",
                    "ip",
                    "ipAddress",
                    "ip_address",
                    "client_ip",
                    "origin"
                };

                string[] prefixes =
                {
                    "",
                    "data.",
                    "result."
                };

                foreach (string prefix in prefixes)
                {
                    foreach (string key in keys)
                    {
                        JToken token = json.SelectToken(prefix + key);

                        if (token == null ||
                            token.Type == JTokenType.Null)
                            continue;

                        string value = token.ToString().Trim();

                        // 支持普通 IPv4 / IPv6。
                        if (IPAddress.TryParse(value, out address))
                            return address.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ParseIp: " + ex.Message);
            }

            return null;
        }

        #endregion
    }

    /// <summary>
    /// 代理测试结果。
    /// </summary>
    public class ProxyTestResult
    {
        public string Proxy { get; set; } = "";

        public bool IsValid { get; set; }

        public string SuccessUrl { get; set; }

        public long ElapsedMilliseconds { get; set; }

        public HttpStatusCode? StatusCode { get; set; }

        public string ErrorMessage { get; set; }

        public string Data { get; set; }
    }

    public enum ProxyFailureKind
    {
        Connection,
        Authentication,
        Configuration,
        TargetRoute
    }

    /// <summary>
    /// 代理失败类型分类器。
    /// TargetRoute 表示当前代理到目标站点的路由失败，
    /// 并不代表该代理整体不可用。
    /// </summary>
    public static class ProxyFailureClassifier
    {
        /// <summary>
        /// 根据 Chromium/CEF 错误消息判断代理失败类型。
        /// 无法确定时返回 null。
        /// </summary>
        public static ProxyFailureKind? Classify(
            string message,
            bool proxyEnabled,
            bool mainNavigation)
        {
            if (!proxyEnabled || string.IsNullOrWhiteSpace(message))
                return null;

            string code = Regex.Match(
                message,
                @"\bERR_[A-Z_]+\b"
            ).Value;

            switch (code)
            {
                case "ERR_PROXY_CONNECTION_FAILED":
                    return ProxyFailureKind.Connection;

                case "ERR_PROXY_AUTH_REQUESTED":
                case "ERR_PROXY_AUTH_UNSUPPORTED":
                    return ProxyFailureKind.Authentication;

                case "ERR_NO_SUPPORTED_PROXIES":
                case "ERR_MANDATORY_PROXY_CONFIGURATION_FAILED":
                case "ERR_PROXY_CERTIFICATE_INVALID":
                    return ProxyFailureKind.Configuration;

                case "ERR_TUNNEL_CONNECTION_FAILED":
                case "ERR_SOCKS_CONNECTION_FAILED":
                case "ERR_SOCKS_CONNECTION_HOST_UNREACHABLE":
                    return mainNavigation
                        ? (ProxyFailureKind?)ProxyFailureKind.TargetRoute
                        : null;

                default:
                    return null;
            }
        }

        /// <summary>
        /// 标准化代理地址。
        /// 支持 http、https、socks5。
        /// 未指定协议时默认 http。
        /// </summary>
        public static string Address(string address, string protocol = null)
        {
            if (string.IsNullOrWhiteSpace(address))
                throw new ArgumentException("Proxy address cannot be empty.", "address");

            string scheme;

            if (string.IsNullOrWhiteSpace(protocol))
            {
                scheme = address.IndexOf(
                    "://",
                    StringComparison.Ordinal) >= 0
                    ? new Uri(address).Scheme.ToLowerInvariant()
                    : "http";
            }
            else
            {
                scheme = protocol.ToLowerInvariant();
            }

            if (scheme != "http" &&
                scheme != "https" &&
                scheme != "socks5")
            {
                throw new ArgumentException(
                    "Unsupported proxy protocol: " + scheme);
            }

            string normalizedAddress =
                address.IndexOf("://", StringComparison.Ordinal) >= 0
                    ? address
                    : scheme + "://" + address;

            Uri uri = new Uri(normalizedAddress, UriKind.Absolute);

            if (!string.Equals(uri.Scheme, scheme,
                    StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(uri.Host) ||
                uri.Port <= 0 ||
                uri.Port > 65535 ||
                uri.UserInfo.Length != 0 ||
                uri.AbsolutePath != "/" ||
                uri.Query.Length != 0 ||
                uri.Fragment.Length != 0)
            {
                throw new ArgumentException(
                    "Invalid proxy endpoint or protocol mismatch.",
                    "address");
            }

            return uri.GetLeftPart(UriPartial.Authority);
        }
    }


}
