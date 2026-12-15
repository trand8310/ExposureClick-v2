using CefSharp;
using CefSharp.DevTools.Page;
using CefSharp.WinForms;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace CefClient.Common
{
    internal static class LinkNavigator
    {
        private const int MaxAttempts = 3;
        private const int NavigationTimeoutMilliseconds = 5000;

        internal static async Task ClickRandomLinkAsync(ChromiumWebBrowser browser, PageClient page,
            CookieConsentMonitor consent, Action<string> log, CancellationToken cancellationToken)
        {
            var enabled = await page.EnableAsync();
            if (!enabled.Success)
            {
                log("随机链接点击结束，无法监听页面跳转");
                return;
            }

            var tree = await page.GetFrameTreeAsync();
            var mainFrame = tree.FrameTree.Frame;
            var initialUrl = DocumentUrl(mainFrame.Url);
            var navigation = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int clickDispatched = 0;

            void RecordNavigation(string url)
            {
                if (Volatile.Read(ref clickDispatched) == 0)
                    return;

                var destination = DocumentUrl(url);
                if (destination != null && destination != initialUrl)
                    navigation.TrySetResult(url);
            }

            EventHandler<FrameNavigatedEventArgs> onFrameNavigated = (sender, args) =>
            {
                if (string.IsNullOrEmpty(args.Frame.ParentId))
                    RecordNavigation(args.Frame.Url);
            };
            EventHandler<NavigatedWithinDocumentEventArgs> onRouteChanged = (sender, args) =>
            {
                if (args.FrameId == mainFrame.Id)
                    RecordNavigation(args.Url);
            };

            var triedUrls = new HashSet<string>(StringComparer.Ordinal);
            var selectedLinkKey = JsonConvert.ToString("__cefSelectedLink_" + Guid.NewGuid().ToString("N"));
            int clicks = 0;
            page.FrameNavigated += onFrameNavigated;
            page.NavigatedWithinDocument += onRouteChanged;

            try
            {
                for (int attempt = 0; attempt < MaxAttempts; attempt++)
                {
                    if (!await WaitForConsentAsync(consent, navigation.Task, cancellationToken))
                        break;

                    var selected = await browser.EvaluateScriptAsync(SelectLink + "(" + selectedLinkKey + ", " +
                        JsonConvert.SerializeObject(triedUrls) + ");");
                    if (!selected.Success || !(selected.Result is string url))
                        break;

                    triedUrls.Add(url);
                    if (!await WaitForConsentAsync(consent, navigation.Task, cancellationToken))
                        break;

                    // CEF 116 的滚动合成晚于 DOM 更新，后台窗口也需要留出绘制时间。
                    await Task.Delay(100, cancellationToken);
                    var measured = await browser.EvaluateScriptAsync(MeasureLink + "(" + selectedLinkKey + ");");
                    if (!measured.Success || !(measured.Result is List<object> coordinates) || coordinates.Count != 2)
                        continue;

                    if (navigation.Task.IsCompleted)
                        break;

                    cancellationToken.ThrowIfCancellationRequested();
                    var point = new Point(Convert.ToInt32(coordinates[0]), Convert.ToInt32(coordinates[1]));
                    log($"随机链接点击 {++clicks} {url} ({point.X}, {point.Y})");
                    Volatile.Write(ref clickDispatched, 1);
                    CefSharpHelper.SendMouseClickEvent(browser.GetBrowserHost(), point);

                    using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        var timeout = Task.Delay(NavigationTimeoutMilliseconds, wait.Token);
                        if (await Task.WhenAny(navigation.Task, timeout) == navigation.Task)
                        {
                            wait.Cancel();
                            break;
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                page.FrameNavigated -= onFrameNavigated;
                page.NavigatedWithinDocument -= onRouteChanged;
            }

            if (navigation.Task.IsCompleted)
                log($"随机链接跳转成功 {await navigation.Task}");
            else if (clicks == 0)
                log("随机链接点击结束，未找到可点击的页面链接");
            else
                log($"随机链接点击结束，点击 {clicks} 次后未检测到跳转");
        }

        private static async Task<bool> WaitForConsentAsync(CookieConsentMonitor consent, Task navigation,
            CancellationToken cancellationToken)
        {
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var closed = consent.WaitForClosedAsync(wait.Token);
                if (await Task.WhenAny(closed, navigation) == navigation)
                {
                    wait.Cancel();
                    return false;
                }

                await closed;
                return !navigation.IsCompleted;
            }
        }

        private static string DocumentUrl(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var url) ||
                (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
                return null;

            return url.GetLeftPart(UriPartial.Query);
        }

        private const string SelectLink = @"((key, tried) => {
    const pageUrl = new URL(location.href);
    pageUrl.hash = '';
    const targets = new Set(tried);
    const baseTarget = document.querySelector('base[target]')?.getAttribute('target');
    const links = [];
    for (const link of document.querySelectorAll('a[href]')) {
        const target = (link.getAttribute('target') || baseTarget || '_self').toLowerCase();
        if (target !== '_self' || link.hasAttribute('download') || link.closest('[aria-disabled=true], [inert]') ||
            !link.checkVisibility({checkOpacity: true, checkVisibilityCSS: true})) continue;
        let url;
        try { url = new URL(link.href); }
        catch (_) { continue; }
        url.hash = '';
        if ((url.protocol !== 'http:' && url.protocol !== 'https:') || url.href === pageUrl.href || targets.has(url.href)) continue;
        links.push({link, url: url.href, href: link.href});
        targets.add(url.href);
    }
    if (links.length === 0) return null;
    const selected = links[Math.floor(Math.random() * links.length)];
    window[key] = selected;
    selected.link.scrollIntoView({block: 'center', inline: 'center', behavior: 'instant'});
    return selected.url;
})";

        private const string MeasureLink = @"(key => {
    const selected = window[key];
    delete window[key];
    if (!selected || !selected.link.isConnected || selected.link.href !== selected.href) return null;
    const viewport = window.visualViewport;
    const offsetX = viewport?.offsetLeft ?? 0;
    const offsetY = viewport?.offsetTop ?? 0;
    const width = viewport?.width ?? window.innerWidth;
    const height = viewport?.height ?? window.innerHeight;
    const scale = viewport?.scale ?? 1;
    for (const rect of selected.link.getClientRects()) {
        const left = Math.max(offsetX, rect.left);
        const top = Math.max(offsetY, rect.top);
        const right = Math.min(offsetX + width, rect.right);
        const bottom = Math.min(offsetY + height, rect.bottom);
        if (right <= left || bottom <= top) continue;
        const x = (left + right) / 2;
        const y = (top + bottom) / 2;
        const hit = document.elementFromPoint(x, y);
        if (hit && selected.link.contains(hit))
            return [Math.floor((x - offsetX) * scale), Math.floor((y - offsetY) * scale)];
    }
    return null;
})";
    }
}
