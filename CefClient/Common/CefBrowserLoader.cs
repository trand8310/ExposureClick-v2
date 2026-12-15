
using CefSharp;
using CefSharp.WinForms;
using Newtonsoft.Json;
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace CefClient.Common
{
    public enum NavigationWaitMode
    {
        MainFrame = 0,
        FullLoad = 1
    }

    public static class CefBrowserLoader
    {
        // 每个浏览器独立锁，不同 UV 互不阻塞
        private static readonly ConditionalWeakTable<
            ChromiumWebBrowser, SemaphoreSlim> NavigationLocks =
            new ConditionalWeakTable<
                ChromiumWebBrowser, SemaphoreSlim>();

        /// <summary>
        /// 主动加载 URL，并等待导航完成。
        /// </summary>
        public static Task LoadUrlAsync(
            ChromiumWebBrowser browser,
            string url,
            int timeoutMilliseconds = 30000,
            CancellationToken cancellationToken = default(CancellationToken),
            NavigationWaitMode mode = NavigationWaitMode.FullLoad)
        {
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentNullException(nameof(url));

            return WaitCoreAsync(
                browser,
                timeoutMilliseconds,
                cancellationToken,
                mode,
                () => { browser.Load(url); return Task.FromResult(true); });
        }

        /// <summary>
        /// 从当前页面通过 JS 跳转。
        /// 适用于需要以当前网页上下文执行导航的场景。
        /// </summary>
        public static Task NavigateFromCurrentPageAsync(
            ChromiumWebBrowser browser,
            string targetUrl,
            int timeoutMilliseconds = 30000,
            CancellationToken cancellationToken = default(CancellationToken),
            NavigationWaitMode mode = NavigationWaitMode.FullLoad)
        {
            if (string.IsNullOrWhiteSpace(targetUrl))
                throw new ArgumentNullException(nameof(targetUrl));

            return WaitCoreAsync(
                browser,
                timeoutMilliseconds,
                cancellationToken,
                mode,
                () =>
                {
                    string json = JsonConvert.SerializeObject(targetUrl);

                    return ExecuteNavigationScriptAsync(browser, json);

                });
        }

        /// <summary>
        /// 等待浏览器当前已有的加载完成。
        /// 不主动导航；如果当前已空闲，则直接返回。
        /// </summary>
        public static Task WaitForLoadingCompleteAsync(
            ChromiumWebBrowser browser,
            int timeoutMilliseconds = 30000,
            CancellationToken cancellationToken = default(CancellationToken),
            NavigationWaitMode mode = NavigationWaitMode.FullLoad)
        {
            return WaitCoreAsync(
                browser,
                timeoutMilliseconds,
                cancellationToken,
                mode,
                null);
        }

        private static async Task WaitCoreAsync(
            ChromiumWebBrowser browser,
            int timeoutMilliseconds,
            CancellationToken cancellationToken,
            NavigationWaitMode mode,
            Func<Task> startNavigation)
        {
            if (browser == null)
                throw new ArgumentNullException(nameof(browser));

            if (timeoutMilliseconds <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(timeoutMilliseconds));
            if (mode != NavigationWaitMode.MainFrame && mode != NavigationWaitMode.FullLoad)
                throw new ArgumentOutOfRangeException(nameof(mode));

            cancellationToken.ThrowIfCancellationRequested();

            var gate = NavigationLocks.GetValue(
                browser,
                b => new SemaphoreSlim(1, 1));

            // 一个统一的截止时间，包括等待锁的时间。
            using (var deadline = CancellationTokenSource
                .CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(timeoutMilliseconds);

                bool locked = false;
                bool navigationIssued = false;

                try
                {
                    await WaitLockAsync(
                        gate,
                        deadline.Token,
                        cancellationToken,
                        timeoutMilliseconds)
                        .ConfigureAwait(false);

                    locked = true;

                    if (browser.IsDisposed)
                        throw new ObjectDisposedException(
                            nameof(ChromiumWebBrowser));

                    if (!browser.IsBrowserInitialized)
                        throw new InvalidOperationException(
                            "CEF 浏览器尚未初始化");

                    // 纯等待调用：已经加载完成，立即返回。
                    if (startNavigation == null && !browser.IsLoading)
                        return;

                    var completed = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);

                    // 使用原子变量，避免 CEF 事件线程的竞态。
                    int active = 1;
                    int armed = 0;
                    int sawLoading = 0;
                    int mainStarted = 0;
                    int mainEnded = 0;

                    EventHandler<FrameLoadStartEventArgs> onStart =
                        (sender, args) =>
                        {
                            if (Volatile.Read(ref active) == 0 || Volatile.Read(ref armed) == 0)
                                return;

                            if (args.Frame == null ||
                                !args.Frame.IsMain)
                                return;

                            Interlocked.Exchange(ref mainStarted, 1);
                            Interlocked.Exchange(ref mainEnded, 0);
                        };

                    EventHandler<FrameLoadEndEventArgs> onEnd =
                        (sender, args) =>
                        {
                            if (Volatile.Read(ref active) == 0 || Volatile.Read(ref armed) == 0)
                                return;

                            if (args.Frame == null ||
                                !args.Frame.IsMain)
                                return;

                            // 避免没有关联开始事件的结束事件
                            if (Volatile.Read(ref mainStarted) == 0)
                                return;

                            if (args.HttpStatusCode >= 400)
                            {
                                completed.TrySetException(
                                    new InvalidOperationException(
                                        "主页面 HTTP 错误：" +
                                        args.HttpStatusCode));
                                return;
                            }

                            Interlocked.Exchange(ref mainEnded, 1);

                            if (mode == NavigationWaitMode.MainFrame ||
                                (Volatile.Read(ref sawLoading) != 0 && !browser.IsLoading))
                                completed.TrySetResult(true);
                        };

                    EventHandler<LoadErrorEventArgs> onError =
                        (sender, args) =>
                        {
                            if (Volatile.Read(ref active) == 0 || Volatile.Read(ref armed) == 0)
                                return;

                            if (args.Frame == null ||
                                !args.Frame.IsMain)
                                return;

                            // 重定向/取消旧请求通常会产生 Aborted
                            if (args.ErrorCode == CefErrorCode.Aborted)
                                return;

                            var error = "主页面加载失败：" + args.ErrorCode + " " + args.ErrorText;
                            completed.TrySetException(ProxyConnectionException.IsProxyError(args.ErrorCode)
                                ? (Exception)new ProxyConnectionException(error) : new InvalidOperationException(error));
                        };

                    EventHandler<LoadingStateChangedEventArgs> onState =
                        (sender, args) =>
                        {
                            if (Volatile.Read(ref active) == 0 || Volatile.Read(ref armed) == 0)
                                return;

                            if (args.IsLoading)
                            {
                                Interlocked.Exchange(ref sawLoading, 1);
                                return;
                            }

                            if (Volatile.Read(ref sawLoading) == 0)
                                return;

                            // 主动导航要求已经观察到主框架结束；已有加载只能
                            // 保守等待整体空闲，不能假定此前主框架的结果。
                            if (startNavigation == null ||
                                (mode == NavigationWaitMode.FullLoad &&
                                 Volatile.Read(ref mainStarted) != 0 && Volatile.Read(ref mainEnded) != 0))
                                completed.TrySetResult(true);
                        };

                    EventHandler onDisposed = (sender, args) =>
                    {
                        completed.TrySetException(
                            new ObjectDisposedException(
                                nameof(ChromiumWebBrowser)));
                    };

                    browser.FrameLoadStart += onStart;
                    browser.FrameLoadEnd += onEnd;
                    browser.LoadError += onError;
                    browser.LoadingStateChanged += onState;
                    browser.Disposed += onDisposed;

                    try
                    {
                        deadline.Token.ThrowIfCancellationRequested();

                        Interlocked.Exchange(ref armed, 1);
                        if (startNavigation == null)
                        {
                            // 观察当前正在进行的加载。
                            // 它的 Start 事件可能早已触发。
                            Interlocked.Exchange(ref sawLoading, 1);
                            Interlocked.Exchange(ref mainStarted, 1);

                            // 订阅事件期间如果刚好加载完毕，
                            // 避免漏掉结束事件。
                            if (!browser.IsLoading)
                                completed.TrySetResult(true);
                        }
                        else
                        {
                            navigationIssued = true;

                            // 事件已全部注册，然后才发起导航。
                            var command = startNavigation();
                            if (command != null)
                                _ = ObserveCommandAsync(command, completed, () => Volatile.Read(ref active) != 0,
                                    () => Volatile.Read(ref mainStarted) != 0);
                        }

                        await WaitForTaskAsync(
                            completed.Task,
                            deadline.Token,
                            cancellationToken,
                            timeoutMilliseconds)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref active, 0);

                        browser.FrameLoadStart -= onStart;
                        browser.FrameLoadEnd -= onEnd;
                        browser.LoadError -= onError;
                        browser.LoadingStateChanged -= onState;
                        browser.Disposed -= onDisposed;
                    }
                }
                catch (OperationCanceledException)
                {
                    if (locked && navigationIssued)
                        TryStop(browser);

                    // 区分调用者主动取消和加载超时
                    cancellationToken.ThrowIfCancellationRequested();

                    throw new TimeoutException(
                        "页面加载超时，Timeout=" +
                        timeoutMilliseconds + "ms");
                }
                catch (TimeoutException)
                {
                    if (locked && navigationIssued)
                        TryStop(browser);

                    throw;
                }
                finally
                {
                    if (locked)
                        gate.Release();
                }
            }
        }

        private static async Task ExecuteNavigationScriptAsync(ChromiumWebBrowser browser, string json)
        {
            var result = await browser.EvaluateScriptAsync("window.location.assign(" + json + ");").ConfigureAwait(false);
            if (!result.Success) throw new InvalidOperationException("导航脚本执行失败：" + result.Message);
        }

        private static async Task ObserveCommandAsync(Task command, TaskCompletionSource<bool> completed,
            Func<bool> isActive, Func<bool> hasStarted)
        {
            try { await command.ConfigureAwait(false); }
            catch (Exception ex)
            {
                // 跨页跳转可能导致旧 JS 上下文先销毁；给主框架开始事件
                // 一点时间到达，已经开始的跳转仍由浏览器事件判定。
                await Task.Delay(200).ConfigureAwait(false);
                if (isActive() && !hasStarted())
                    completed.TrySetException(new InvalidOperationException("发起页面跳转失败", ex));
            }
        }

        private static async Task WaitLockAsync(
            SemaphoreSlim gate,
            CancellationToken deadlineToken,
            CancellationToken cancellationToken,
            int timeoutMilliseconds)
        {
            try
            {
                await gate.WaitAsync(deadlineToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();

                throw new TimeoutException(
                    "等待浏览器导航锁超时，Timeout=" +
                    timeoutMilliseconds + "ms");
            }
        }

        /// <summary>
        /// .NET Framework 4.6.2 的异步超时等待。
        /// 不使用 .NET 6 Task.WaitAsync。
        /// </summary>
        private static async Task WaitForTaskAsync(
            Task task,
            CancellationToken deadlineToken,
            CancellationToken cancellationToken,
            int timeoutMilliseconds)
        {
            var signal = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using (deadlineToken.Register(
                () => signal.TrySetResult(true)))
            {
                Task winner = await Task.WhenAny(
                    task,
                    signal.Task
                ).ConfigureAwait(false);

                // 完成与超时同时发生时，以已完成任务为准。
                if (winner == task)
                {
                    await task.ConfigureAwait(false);
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();

                throw new TimeoutException(
                    "页面加载超时，Timeout=" +
                    timeoutMilliseconds + "ms");
            }
        }

        private static void TryStop(ChromiumWebBrowser browser)
        {
            try
            {
                if (!browser.IsDisposed &&
                    browser.IsBrowserInitialized)
                {
                    browser.Stop();
                }
            }
            catch
            {
                // 浏览器释放期间忽略 Stop 异常
            }
        }
    }
}
