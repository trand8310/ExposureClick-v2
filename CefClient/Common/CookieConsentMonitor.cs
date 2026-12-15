using CefSharp;
using CefSharp.DevTools;
using CefSharp.DevTools.Runtime;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CefClient.Common
{
    internal sealed class CookieConsentMonitor : IDisposable
    {
        private readonly IChromiumWebBrowserBase browser;
        private readonly DevToolsClient devTools;
        private readonly RuntimeClient runtime;
        private readonly Action<string> log;
        private readonly CancellationToken cancellationToken;
        private readonly TimeSpan closeTimeout;
        private readonly string binding = "__cookieConsent_" + Guid.NewGuid().ToString("N");
        private readonly Dictionary<int, string> contexts = new Dictionary<int, string>();
        private readonly Dictionary<int, string> visiblePopups = new Dictionary<int, string>();
        private readonly HashSet<int> mouseClicksSent = new HashSet<int>();
        private readonly object sync = new object();
        private TaskCompletionSource<bool> closed;
        private int clickPhase;
        private bool handlingEnabled;
        private bool disposed;

        private string FindButtonFunction => binding + "_findButton";

        public CookieConsentMonitor(IChromiumWebBrowserBase browser, DevToolsClient devTools, Action<string> log, CancellationToken cancellationToken, int timeoutSeconds = 30)
        {
            closeTimeout = TimeSpan.FromSeconds(timeoutSeconds);
            this.browser = browser;
            this.devTools = devTools;
            runtime = devTools.Runtime;
            this.log = log;
            this.cancellationToken = cancellationToken;
        }

        public void Start(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
                return;

            runtime.BindingCalled += OnBindingCalled;
            runtime.ExecutionContextCreated += OnContextCreated;
            runtime.ExecutionContextDestroyed += OnContextDestroyed;
            runtime.ExecutionContextsCleared += OnContextsCleared;

            _ = InstallAsync(expression);
        }

        private async Task InstallAsync(string expression)
        {
            try
            {
                var enabled = await runtime.EnableAsync();
                var added = await runtime.AddBindingAsync(binding);
                var pageEnabled = await devTools.Page.EnableAsync();
                if (!enabled.Success || !added.Success || !pageEnabled.Success)
                    throw new InvalidOperationException("无法启用 DevTools 监听。");

                var script = "((selectButton) => {\nconst findButtonKey = '" + FindButtonFunction + "';\n" +
                    "const notify = state => window." + binding + "?.(state);\n" +
                    ObserverScript + "\n})(() => (\n" + expression + "\n));";
                var installed = await devTools.Page.AddScriptToEvaluateOnNewDocumentAsync(script);
                if (string.IsNullOrEmpty(installed.Identifier))
                    throw new InvalidOperationException("无法安装弹窗监听脚本。");

                KeyValuePair<int, string>[] existingContexts;
                lock (sync)
                    existingContexts = contexts.ToArray();

                // Navigation can finish before the background registration does.
                await Task.WhenAll(existingContexts.Select(context => InstallInContextAsync(script, context)));
            }
            catch (Exception ex)
            {
                LogError("Cookie 弹窗监听启动失败：", ex);
            }
        }

        private async Task InstallInContextAsync(string script, KeyValuePair<int, string> context)
        {
            try
            {
                var evaluated = await runtime.EvaluateAsync(script, uniqueContextId: context.Value);
                if (evaluated.ExceptionDetails != null)
                    throw new InvalidOperationException(evaluated.ExceptionDetails.Text);
            }
            catch (DevToolsClientException)
            {
                lock (sync)
                {
                    if (contexts.TryGetValue(context.Key, out var current) && current == context.Value)
                        throw;
                }
            }
        }

        public void BeginClickPhase()
        {
            lock (sync)
            {
                clickPhase++;
                handlingEnabled = true;
                foreach (var popup in visiblePopups)
                    ScheduleClick(popup.Key, popup.Value);
            }
        }

        public void EndClickPhase()
        {
            lock (sync)
            {
                handlingEnabled = false;
                CompleteWaiters();
            }
        }

        private void ScheduleClick(int contextId, string marker)
        {
            if (closed == null)
                closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _ = ClickAfterDelayAsync(contextId, marker, clickPhase);
        }

        private async Task ClickAfterDelayAsync(int contextId, string marker, int phase)
        {
            try
            {
                await Task.Delay(new Random().Next(2000, 3000), cancellationToken);

                Task<EvaluateResponse> findButton;
                lock (sync)
                {
                    if (!IsCurrentPopup(contextId, marker, phase))
                        return;

                    var script = "window." + FindButtonFunction + "?.(" + JsonConvert.ToString(marker) + ");";
                    findButton = runtime.EvaluateAsync(script, contextId: contextId);
                }

                var evaluated = await findButton;
                if (evaluated.ExceptionDetails != null)
                    throw new InvalidOperationException(evaluated.ExceptionDetails.Text);

                var objectId = evaluated.Result?.ObjectId;
                if (string.IsNullOrEmpty(objectId))
                    return;

                try
                {
                    var box = await devTools.DOM.GetBoxModelAsync(objectId: objectId);
                    var border = box.Model?.Border;
                    if (border == null || border.Length != 8)
                        return;

                    var point = new Point(
                        (int)Math.Floor((border[0] + border[2] + border[4] + border[6]) / 4),
                        (int)Math.Floor((border[1] + border[3] + border[5] + border[7]) / 4));

                    lock (sync)
                    {
                        if (!IsCurrentPopup(contextId, marker, phase))
                            return;

                        cancellationToken.ThrowIfCancellationRequested();
                        CefSharpHelper.SendMouseClickEvent(browser.GetBrowserHost(), point);
                        mouseClicksSent.Add(contextId);
                    }
                }
                finally
                {
                    try { await runtime.ReleaseObjectAsync(objectId); }
                    catch (DevToolsClientException) { } // Navigation can release the object first.
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                LogError("Cookie 弹窗确认失败：", ex);
            }
        }

        private bool IsCurrentPopup(int contextId, string marker, int phase)
        {
            return !disposed && handlingEnabled && phase == clickPhase &&
                visiblePopups.TryGetValue(contextId, out var current) && current == marker;
        }

        private void LogError(string message, Exception ex)
        {
            lock (sync)
            {
                if (disposed || cancellationToken.IsCancellationRequested)
                    return;
            }
            log(message + ex.Message);
        }

        public Task WaitForClosedAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (sync)
            {
                return closed == null ? Task.CompletedTask : WaitWhileVisibleAsync(closed.Task, cancellationToken);
            }
        }

        private async Task WaitWhileVisibleAsync(Task notification, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(closeTimeout);
            try
            {
                while (notification != null)
                {
                    await notification.WaitAsync(timeout.Token).ConfigureAwait(false);
                    lock (sync) notification = closed?.Task;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Cookie 弹窗等待关闭超过 {closeTimeout.TotalSeconds} 秒");
            }
        }

        private void OnBindingCalled(object sender, BindingCalledEventArgs e)
        {
            if (e.Name != binding)
                return;

            const string visiblePrefix = "visible:";
            if (e.Payload.StartsWith(visiblePrefix, StringComparison.Ordinal))
            {
                lock (sync)
                {
                    if (disposed)
                        return;

                    var marker = e.Payload.Substring(visiblePrefix.Length);
                    visiblePopups[e.ExecutionContextId] = marker;
                    mouseClicksSent.Remove(e.ExecutionContextId);
                    if (handlingEnabled)
                        ScheduleClick(e.ExecutionContextId, marker);
                }
                log("Cookie 确认按钮已找到");
            }
            else if (e.Payload == "closed" || e.Payload == "confirmed")
            {
                bool confirmed;
                lock (sync)
                {
                    confirmed = e.Payload == "confirmed" && mouseClicksSent.Contains(e.ExecutionContextId);
                    RemovePopup(e.ExecutionContextId);
                }
                if (confirmed)
                    log("Cookie 确认点击成功，弹窗已关闭");
            }
        }

        private void OnContextCreated(object sender, ExecutionContextCreatedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Context.Name))
            {
                lock (sync)
                    contexts[e.Context.Id] = e.Context.UniqueId;
            }
        }

        private void OnContextDestroyed(object sender, ExecutionContextDestroyedEventArgs e)
        {
            lock (sync)
            {
                contexts.Remove(e.ExecutionContextId);
                RemovePopup(e.ExecutionContextId);
            }
        }

        private void RemovePopup(int contextId)
        {
            mouseClicksSent.Remove(contextId);
            if (visiblePopups.Remove(contextId) && visiblePopups.Count == 0)
                CompleteWaiters();
        }

        private void OnContextsCleared(object sender, EventArgs e)
        {
            lock (sync)
            {
                contexts.Clear();
                visiblePopups.Clear();
                mouseClicksSent.Clear();
                CompleteWaiters();
            }
        }

        private void CompleteWaiters()
        {
            closed?.TrySetResult(true);
            closed = null;
        }

        public void Dispose()
        {
            lock (sync)
                disposed = true;
            runtime.BindingCalled -= OnBindingCalled;
            runtime.ExecutionContextCreated -= OnContextCreated;
            runtime.ExecutionContextDestroyed -= OnContextDestroyed;
            runtime.ExecutionContextsCleared -= OnContextsCleared;
            OnContextsCleared(this, EventArgs.Empty);
        }

        private const string ObserverScript = @"
if (typeof window[findButtonKey] === 'function') return;
const documentMarker = Math.random().toString(36).slice(2);
let popup = null;
let appearance = 0;
let marker;
let clickedMarker;
let active = true;

function isVisible(element) {
    if (!element || !element.isConnected || !element.checkVisibility({checkOpacity: true, checkVisibilityCSS: true}))
        return false;
    const rect = element.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0;
}

function visibleButton() {
    try {
        const button = selectButton();
        return button instanceof Element && isVisible(button) ? button : null;
    } catch (_) {
        return null;
    }
}

function close() {
    if (!popup) return;
    popup = null;
    notify(clickedMarker === marker ? 'confirmed' : 'closed');
}

function check() {
    if (!active || (popup && isVisible(popup))) return;
    const button = visibleButton();
    if (!button) {
        close();
        return;
    }

    popup = button.closest('dialog, [role=dialog], [role=alertdialog], [aria-modal=true]') || button;
    marker = documentMarker + ':' + (++appearance);
    notify('visible:' + marker);
}

window[findButtonKey] = expectedMarker => {
    check();
    if (marker !== expectedMarker || !popup) return null;
    const button = visibleButton();
    if (!button || !popup.contains(button)) return null;
    const rect = button.getBoundingClientRect();
    const hit = button.getRootNode().elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
    return hit && button.contains(hit) ? button : null;
};

window.addEventListener('click', event => {
    if (!event.isTrusted || !popup) return;
    const button = visibleButton();
    if (button && popup.contains(button) && button.contains(event.composedPath()[0]))
        clickedMarker = marker;
}, true);

new MutationObserver(check).observe(document, {childList: true, subtree: true, attributes: true, characterData: true});
for (const event of ['load', 'resize', 'transitionend', 'animationend'])
    window.addEventListener(event, check, true);
window.addEventListener('pagehide', () => { active = false; close(); });
window.addEventListener('pageshow', () => { active = true; check(); });
check();";
    }
}
