namespace CefClient.Handler
{
    using CefSharp;
    using CefSharp.Handler;

    public sealed class DisableDownloadHandler : DownloadHandler
    {
        protected override bool CanDownload(
               IWebBrowser chromiumWebBrowser,
               IBrowser browser,
               string url,
               string requestMethod)
        {
            return false;
        }

        protected override bool OnBeforeDownload(IWebBrowser chromiumWebBrowser, IBrowser browser, DownloadItem downloadItem, IBeforeDownloadCallback callback)
        {
            // 释放回调以取消下载，返回 true 阻止 Chrome 使用默认下载处理。
            callback.Dispose();
            return true;
        }

        protected override void OnDownloadUpdated(IWebBrowser chromiumWebBrowser, IBrowser browser, DownloadItem downloadItem, IDownloadItemCallback callback)
        {
            if (callback != null && !callback.IsDisposed)
            {
                if (!downloadItem.IsCancelled && !downloadItem.IsComplete)
                {
                    callback.Cancel();
                }
            }
        }
    }
}
