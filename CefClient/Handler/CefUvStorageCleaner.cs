
namespace CefClient.Handler
{



    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using CefSharp;
    using CefSharp.DevTools;
    using CefSharp.DevTools.Network;
    using CefSharp.DevTools.Page;

    public sealed class CefUvStorageCleaner : IDisposable
    {
        private readonly DevToolsClient _client;
        private readonly IRequestContext _context;

        private readonly ConcurrentDictionary<string, byte> _origins =
            new ConcurrentDictionary<string, byte>(
                StringComparer.OrdinalIgnoreCase);

        private bool _started;
        private bool _disposed;

        public CefUvStorageCleaner(
            DevToolsClient client,
            IRequestContext context)
        {
            if (client == null)
                throw new ArgumentNullException(nameof(client));

            if (context == null)
                throw new ArgumentNullException(nameof(context));

            _client = client;
            _context = context;
        }

        /// <summary>
        /// 开始监听，必须在首次导航前执行。
        /// </summary>
        public async Task StartAsync()
        {
            ThrowIfDisposed();

            if (_started)
                return;

            _client.Network.RequestWillBeSent += OnRequestWillBeSent;
            _client.Page.FrameNavigated += OnFrameNavigated;

            try
            {
                await _client.Network.EnableAsync();
                await _client.Page.EnableAsync();

                _started = true;
            }
            catch
            {
                _client.Network.RequestWillBeSent -= OnRequestWillBeSent;
                _client.Page.FrameNavigated -= OnFrameNavigated;
                throw;
            }
        }

        private void OnRequestWillBeSent(
            object sender,
            RequestWillBeSentEventArgs e)
        {
            if (e.Request != null)
                AddUrl(e.Request.Url);

            AddUrl(e.DocumentURL);
        }

        private void OnFrameNavigated(
            object sender,
            FrameNavigatedEventArgs e)
        {
            if (e.Frame != null)
                AddUrl(e.Frame.Url);
        }

        /// <summary>
        /// 允许外部额外添加 URL。
        /// </summary>
        public void AddUrl(string url)
        {
            if (_disposed || string.IsNullOrWhiteSpace(url))
                return;

            Uri uri;

            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
                return;

            if (uri.Scheme != Uri.UriSchemeHttp &&
                uri.Scheme != Uri.UriSchemeHttps)
                return;

            string origin = uri.GetLeftPart(UriPartial.Authority);

            _origins.TryAdd(origin, 0);
        }

        public List<string> GetOrigins()
        {
            ThrowIfDisposed();

            return _origins.Keys.ToList();
        }

        /// <summary>
        /// 停止收集新的 Origin。
        /// 不关闭外部的 DevToolsClient。
        /// </summary>
        public void StopTracking()
        {
            if (!_started)
                return;

            _client.Network.RequestWillBeSent -= OnRequestWillBeSent;
            _client.Page.FrameNavigated -= OnFrameNavigated;

            _started = false;
        }

        /// <summary>
        /// 清理网站存储，保留 HTTP Cache。
        /// 调用前应确保旧 UV 已停止活动。
        /// </summary>
        public async Task ClearStorageAsync()
        {
            ThrowIfDisposed();

            const string storageTypes =
                "local_storage,indexeddb," +
                "service_workers,cache_storage," +
                "file_systems,websql";

            List<string> origins = GetOrigins();
            List<string> failed = new List<string>();

            foreach (string origin in origins)
            {
                try
                {
                    var result = await _client.Storage
                        .ClearDataForOriginAsync(
                            origin, storageTypes);

                    if (!result.Success)
                        failed.Add(origin);
                }
                catch
                {
                    failed.Add(origin);
                }
            }

            if (failed.Count > 0)
            {
                throw new InvalidOperationException(
                    "Storage cleanup failed: " +
                    string.Join(", ", failed));
            }
        }

        /// <summary>
        /// 清除 RequestContext 内的全部 Cookie。
        /// </summary>
        public async Task ClearCookiesAsync()
        {
            ThrowIfDisposed();

            using (var manager =
                await _context.GetCookieManagerAsync())
            {
                if (manager == null)
                    throw new InvalidOperationException(
                        "CookieManager initialization failed.");

                int deleted = await manager.DeleteCookiesAsync();

                if (deleted < 0)
                    throw new InvalidOperationException(
                        "Cookie deletion failed.");

                await manager.FlushStoreAsync();
            }
        }

        /// <summary>
        /// 一次性清理网站存储和 Cookie。
        /// 不清理 HTTP Cache。
        /// </summary>
        public async Task ClearAllAsync()
        {
            ThrowIfDisposed();

            StopTracking();

            // 即使网站存储清理失败，也尝试清理 Cookie。
            Exception storageError = null;
            Exception cookieError = null;

            try
            {
                await ClearStorageAsync();
            }
            catch (Exception ex)
            {
                storageError = ex;
            }

            try
            {
                await ClearCookiesAsync();
            }
            catch (Exception ex)
            {
                cookieError = ex;
            }

            if (storageError != null || cookieError != null)
            {
                var errors = new List<Exception>();

                if (storageError != null)
                    errors.Add(storageError);

                if (cookieError != null)
                    errors.Add(cookieError);

                throw new AggregateException(
                    "UV identity cleanup failed.", errors);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(
                    nameof(CefUvStorageCleaner));
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            StopTracking();

            _disposed = true;

            // DevToolsClient 由外部 using 负责释放。
            // RequestContext 由外部负责管理。
        }
    }
}
