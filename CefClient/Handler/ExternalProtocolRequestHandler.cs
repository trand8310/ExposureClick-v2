
using CefSharp;
using CefSharp.Handler;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CefClient.Handler
{
    /// <summary>
    /// 外部协议拦截 + 网络请求 Origin 收集。
    ///
    /// 1. 拦截不允许的外部协议导航。
    /// 2. 可选收集所有 HTTP/HTTPS 请求的 Origin。
    /// 3. 线程安全。
    /// 4. 仅对可共享的静态资源查询本机缓存，未命中时使用原生网络栈。
    /// </summary>
    public sealed class ExternalProtocolRequestHandler : RequestHandler
    {
        private static readonly HashSet<string> AllowedSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "http",
            "https",
            "ws",
            "wss",
            "about",
            "data",
            "blob",
            "devtools",
            "chrome-devtools"
        };

        private readonly ConcurrentDictionary<string, byte> _origins = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        private readonly OriginResourceRequestHandler _resourceHandler;

        // 0 = 不收集，1 = 收集
        private int _tracking;

        /// <summary>
        /// 是否正在收集 Origin。
        /// </summary>
        public bool EnableOriginTracking
        {
            get { return Volatile.Read(ref _tracking) == 1; }
            set { Interlocked.Exchange(ref _tracking, value ? 1 : 0); }
        }

        public ExternalProtocolRequestHandler(bool enableOriginTracking = false)
        {
            EnableOriginTracking = enableOriginTracking;
            _resourceHandler = new OriginResourceRequestHandler(this);
        }

        /// <summary>
        /// 判断导航协议是否允许。
        /// </summary>
        private static bool IsAllowedNavigation(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                return true;
            }
            return AllowedSchemes.Contains(uri.Scheme);
        }

        /// <summary>
        /// 原有外部协议拦截。
        /// </summary>
        protected override bool OnBeforeBrowse(
            IWebBrowser chromiumWebBrowser,
            IBrowser browser,
            IFrame frame,
            IRequest request,
            bool userGesture,
            bool isRedirect)
        {
            string url = request.Url ?? string.Empty;

            if (!IsAllowedNavigation(url))
                return true;

            // 额外记录导航 URL
            AddUrl(url);

            // false = 继续导航
            return false;
        }

        /// <summary>
        /// 返回资源请求处理器。
        /// </summary>
        protected override IResourceRequestHandler GetResourceRequestHandler(
            IWebBrowser chromiumWebBrowser,
            IBrowser browser,
            IFrame frame,
            IRequest request,
            bool isNavigation,
            bool isDownload,
            string requestInitiator,
            ref bool disableDefaultHandling)
        {
            if (EnableOriginTracking)
            {
                AddUrl(request?.Url);
                AddUrl(requestInitiator);
            }
            if (!isNavigation && !isDownload)
            {
                try
                {
                    var handler = StaticResourceCache.Create(browser, frame, request, requestInitiator);
                    if (handler != null) return handler;
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("共享缓存旁路: " + ex.Message); }
            }
            if (!EnableOriginTracking) return null;
            return _resourceHandler;
        }

        /// <summary>
        /// 将 URL 转换为 Origin，并去重保存。
        /// </summary>
        public void AddUrl(string url)
        {
            if (!EnableOriginTracking)
                return;

            if (string.IsNullOrWhiteSpace(url))
                return;

            Uri uri;

            if (!Uri.TryCreate(
                url,
                UriKind.Absolute,
                out uri))
            {
                return;
            }

            if (uri.Scheme != Uri.UriSchemeHttp &&
                uri.Scheme != Uri.UriSchemeHttps)
            {
                return;
            }

            string origin =
                uri.GetLeftPart(UriPartial.Authority);

            _origins.TryAdd(origin, 0);
        }

        /// <summary>
        /// 获取全部已收集的 Origin。
        /// </summary>
        public List<string> GetOrigins()
        {
            return _origins.Keys.ToList();
        }

        /// <summary>
        /// 获取 Origin 数量。
        /// </summary>
        public int OriginCount
        {
            get { return _origins.Count; }
        }

        /// <summary>
        /// 开始收集。
        /// </summary>
        public void StartTracking()
        {
            EnableOriginTracking = true;
        }

        /// <summary>
        /// 停止收集。
        /// 不删除已收集的数据。
        /// </summary>
        public void StopTracking()
        {
            EnableOriginTracking = false;
        }

        /// <summary>
        /// 清空收集结果。
        /// 适合新 UV 开始前调用。
        /// </summary>
        public void ClearOrigins()
        {
            _origins.Clear();
        }

        /// <summary>
        /// 内部资源请求处理器。
        /// </summary>
        private sealed class OriginResourceRequestHandler : ResourceRequestHandler
        {
            private readonly ExternalProtocolRequestHandler _owner;
            public OriginResourceRequestHandler(ExternalProtocolRequestHandler owner)
            {
                _owner = owner;
            }

            protected override CefReturnValue OnBeforeResourceLoad(
                IWebBrowser chromiumWebBrowser,
                IBrowser browser,
                IFrame frame,
                IRequest request,
                IRequestCallback callback)
            {
                if (_owner.EnableOriginTracking && request != null)
                {
                    _owner.AddUrl(request.Url);
                }
                // 继续使用 Chromium 原生网络栈
                return CefReturnValue.Continue;
            }
        }
    }
}
