using CefClient.Common;
using CefClient.Handler;
using CefSharp;
using CefSharp.DevTools.Emulation;
using CefSharp.WinForms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharedCommunication;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CefClient
{
    // Owns one browser and its task; all host creation and disposal happens on the WinForms thread.
    internal sealed class BrowserSession
    {
        private readonly JObject _args;
        private readonly BrowserHostWindow host;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private ChromiumWebBrowser browser;
        private CefSharp.RequestContext requestContext;
        private long browserInitializedTicks;
        private Timer proxyExpiryTimer;
        private Timer pageTimer;
        private int proxyExpired;
        private string caption = "浏览器";
        private bool isHiddenMode;
        private char[] delimiters = { '\r', '\n' };
        public bool TaskSucceeded { get; private set; }
        public bool WindowClosedByUser { get; private set; }
        public string TaskError { get; private set; }
        public event Action<string> Log;
        public event Action<BrowserSession> Closed;
        public event Action<BrowserSession> Ready;
        public event Action<int> TargetUrlLoaded;
        public event Action<BrowserSession, string> ProxyFailed;
        public string ProxyGroupId { get { return (string)_args["proxyGroupId"]; } }
        private int targetUrlLoadedCount;
        private static int targetLoadFailures;
        internal BrowserStartupTiming StartupTiming { get; private set; }
        private void LogWriteLine(string message) { Log?.Invoke(message); }
        private ChromiumWebBrowser CreateChromiumWebBrowser(string address = null, int uv = 1, bool enableCache = false)
        {
            var browserSettings = new BrowserSettings()
            {

            };

            var requestContextSettings = new RequestContextSettings
            {

            };
            if (enableCache)
            {
                requestContextSettings.CachePath = CefCachePaths.GetBrowserCachePath(uv);
            }


            requestContext = new CefSharp.RequestContext(requestContextSettings);
            var browser = new ChromiumWebBrowser(address ?? "about:blank", requestContext)
            {
                BrowserSettings = browserSettings
            };

            browser.JavascriptObjectRepository.Settings.JavascriptBindingApiGlobalObjectName = "nativeBridge";
            browser.JavascriptObjectRepository.Settings.JavascriptBindingApiEnabled = false;
            browser.JavascriptObjectRepository.Settings.LegacyBindingEnabled = false;

            browser.LifeSpanHandler = new CfxLifeSpanHandler();
            browser.JsDialogHandler = new CfxJsDialogHandler();

            if (!isHiddenMode)
            {
                browser.FrameLoadEnd += (sender, args) =>
                {
                    if (args.Frame.IsMain)
                    {
                        if (_args.SelectToken("showDevTools")?.Value<bool>() ?? false)
                        {
                            (sender as ChromiumWebBrowser).GetBrowserHost().ShowDevTools();
                        }
                    }
                };

                browser.TitleChanged += (s, args) =>
                {
                    host.InvokeOnUiThreadIfRequired(() =>
                    {
                        var title = args.Title;
                        if (string.IsNullOrWhiteSpace(title))
                            title = args.Browser.MainFrame.Url;
                        title = $"{caption}{title}";
                        host.Text = title;

                    });
                };

                browser.AddressChanged += (s, args) =>
                {
                    host.InvokeOnUiThreadIfRequired(() =>
                    {
                        host.AddressText = args.Address;

                    });
                };
            }
            return browser;
        }

        public BrowserSession(JObject args, bool forceHidden, BrowserStartupTiming timing)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            StartupTiming = timing ?? new BrowserStartupTiming { ClockFrequency = Stopwatch.Frequency, CefUiStartTicks = Stopwatch.GetTimestamp() };
            _args = (JObject)args.DeepClone();
            if (forceHidden) _args["isHiddenMode"] = true;
            host = new BrowserHostWindow(forceHidden || (_args.SelectToken("isHiddenMode")?.Value<bool>() ?? false));
            StartupTiming.HostCreatedTicks = Stopwatch.GetTimestamp();
            host.FormClosing += (_, e) =>
            {
                WindowClosedByUser = !isHiddenMode &&
                    (e.CloseReason is System.Windows.Forms.CloseReason.UserClosing or System.Windows.Forms.CloseReason.TaskManagerClosing) &&
                    !TaskSucceeded && TaskError == null && !cancellation.IsCancellationRequested;
            };
            host.Disposed += (sender, e) =>
            {
                Interlocked.Exchange(ref pageTimer, null)?.Dispose();
                cancellation.Cancel();
                var timer = Interlocked.Exchange(ref proxyExpiryTimer, null);
                if (timer != null) timer.Dispose();
                if (requestContext != null) requestContext.Dispose();
                Closed?.Invoke(this);
            };
        }

        public void Start()
        {
            var deadline = (_args.SelectToken("isProxyMode")?.Value<bool>() ?? false)
                ? (_args.SelectToken("proxyDeadlineTimestamp")?.Value<long>() ?? 0) : 0;
            if (deadline > 0 && Stopwatch.GetTimestamp() >= deadline)
                throw new TimeoutException("代理IP已到期");
            var args = _args;
            var uv = _args.SelectToken("uv")?.Value<int>() ?? 1;
            var consumer_id = _args.SelectToken("consumer_id")?.Value<int>() ?? 1;

            caption = $"local[{consumer_id}_{uv}]:";
            isHiddenMode = Convert.ToBoolean(this._args["isHiddenMode"].ToString());
            var enableCache = Convert.ToBoolean(this._args["enableCache"]?.ToString() ?? "false");

            var isProxyMode = _args.SelectToken("isProxyMode")?.Value<bool>() ?? false;
            var realip = _args.SelectToken("realip")?.Value<string>();
            var proxy_server = _args.SelectToken("proxy_server")?.Value<string>();
            if (isProxyMode && !string.IsNullOrWhiteSpace(proxy_server))
            {
                caption = $"proxy[{proxy_server}]:";
            }

            isHiddenMode = _args.SelectToken("isHiddenMode")?.Value<bool>() ?? false;
            var dev = _args.SelectToken("dev")?.Value<JObject>();
            var os = _args.SelectToken("os")?.Value<int>() ?? 1;
            var ua = _args.SelectToken("dev.ua")?.Value<string>();
            var make = _args.SelectToken("dev.make")?.Value<string>() ?? "default";
            var model = _args.SelectToken("dev.model")?.Value<string>() ?? "";
            int sw = _args.SelectToken("dev.sw")?.Value<int>() ?? 1920;
            int sh = _args.SelectToken("dev.sh")?.Value<int>() ?? 1080;
            bool mobile = os == 1 || os == 2;
            var devProfile = mobile
                ? DeviceViewportMatcher.Match(sw, sh, os == 2 ? DeviceSystemType.IOS : DeviceSystemType.Android, model, make, ua)
                : null;
            float ratio = _args.SelectToken("dev.ratio")?.Value<float>() ?? _args.SelectToken("dev.pixelRatio")?.Value<float>() ?? 1.0f;
            if (ratio > 0 && devProfile != null)
            {
                devProfile.DeviceScaleFactor = ratio;
            }
            browser = CreateChromiumWebBrowser("about:blank", uv, enableCache);
            StartupTiming.BrowserCreatedTicks = Stopwatch.GetTimestamp();
            browser.IsBrowserInitializedChanged += (sender, eventArgs) =>
            {
                if (browser.IsBrowserInitialized)
                    Interlocked.CompareExchange(ref browserInitializedTicks, Stopwatch.GetTimestamp(), 0);
            };







            StartupTiming.AttachStartedTicks = Stopwatch.GetTimestamp();
            host.AttachBrowser(browser);
            StartupTiming.AttachFinishedTicks = Stopwatch.GetTimestamp();
            //LogWriteLine($"Size:{browser.Size}");
            StartupTiming.ShowStartedTicks = Stopwatch.GetTimestamp();
            host.Show();



            //var viewport = mobile ? new Size(devProfile.CssScreenWidth, devProfile.CssScreenHeight) : new Size(sw, sh);
            //host.SetViewport(viewport, mobile);
            //LogWriteLine($"ClientSize:{browser.ClientSize.ToString()}");



            var scaleFactor = _args.SelectToken("scaleFactor")?.Value<float>() ?? 1.0f;
            var screen = System.Windows.Forms.Screen.FromControl(browser);
            var bounds = screen.Bounds;
            var workingArea = screen.WorkingArea;
            // 获取所属窗体
            var form = browser.FindForm();
            // 计算窗体标题栏和边框占用的空间
            int extraWidth = form != null
                ? form.Width - form.ClientSize.Width
                : 0;
            int extraHeight = form != null
                ? form.Height - form.ClientSize.Height
                : 0;
            // 计算最大可用客户区域
            //int maxWidth = workingArea.Width - extraWidth;
            //int maxHeight = workingArea.Height - extraHeight;

            var width = os == 1 || os == 2
            ? devProfile.CssScreenWidth
            : (sw - (extraWidth / scaleFactor)) / scaleFactor;

            var height = os == 1 || os == 2
                ? devProfile.CssScreenHeight - (extraHeight / scaleFactor)
                : (sh - (extraHeight / scaleFactor)) / scaleFactor;

            if (os == 1 || os == 2)
            {
                // 设置浏览器尺寸
                browser.ClientSize = new System.Drawing.Size(
                    (int)Math.Ceiling(width * scaleFactor),
                    (int)Math.Ceiling(height * scaleFactor)
                );
            }
            else
            {
                // 设置浏览器尺寸
                browser.ClientSize = new System.Drawing.Size(
                    (int)Math.Ceiling(width * scaleFactor),
                    (int)Math.Ceiling(height * scaleFactor)
                );

            }


            LogWriteLine($"ClientSize:{browser.ClientSize.ToString()}");






            StartupTiming.HostShownTicks = Stopwatch.GetTimestamp();
            if (deadline > 0)
            {
                var remainingMs = (deadline - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency;
                if (remainingMs <= 0) throw new TimeoutException("代理IP已到期");
                proxyExpiryTimer = new Timer(_ => ExpireProxy(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                proxyExpiryTimer.Change(TimeSpan.FromMilliseconds(Math.Min(remainingMs, int.MaxValue)), Timeout.InfiniteTimeSpan);
            }

            var pageTimeout = Math.Clamp((int?)args["pageTimeoutSeconds"] ?? 600, 1, 86400);
            var consentTimeout = Math.Clamp((int?)args["consentTimeoutSeconds"] ?? 30, 1, 3600);
            pageTimer = new Timer(_ =>
            {
                try
                {
                    host.InvokeOnUiThreadIfRequired(() =>
                    {
                        if (!host.IsDisposed && !TaskSucceeded && !cancellation.IsCancellationRequested)
                        {
                            TaskError = $"页面运行超过 {pageTimeout} 秒";
                            cancellation.Cancel();
                            host.Close();
                        }
                    });
                }
                catch (InvalidOperationException) { } // 窗口已关闭
            }, null, TimeSpan.FromSeconds(pageTimeout), Timeout.InfiniteTimeSpan);

            Task.Run(async () =>
            {
                StartupTiming.WorkerStartedTicks = Stopwatch.GetTimestamp();
                try
                {
                    var enableOriginTracking = true;
                    if (enableCache)
                    {
                        enableOriginTracking = false;
                    }
                    var requestHandler = new ExternalProtocolRequestHandler(enableOriginTracking: enableOriginTracking);
                    browser.RequestHandler = requestHandler;
                    browser.DownloadHandler = new DisableDownloadHandler();
                    StartupTiming.HandlersReadyTicks = Stopwatch.GetTimestamp();
                    using (var initialTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
                    {
                        var initialLoad = browser.WaitForInitialLoadAsync();
                        var initialTimeout = Task.Delay(TimeSpan.FromSeconds(30), initialTimeoutCts.Token);
                        if (await Task.WhenAny(initialLoad, initialTimeout) != initialLoad)
                        {
                            cancellation.Token.ThrowIfCancellationRequested();
                            throw new TimeoutException("浏览器初始化超时");
                        }
                        initialTimeoutCts.Cancel();
                        await initialLoad;
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    StartupTiming.BrowserReadyTicks = Stopwatch.GetTimestamp();
                    StartupTiming.BrowserInitializedTicks = Interlocked.Read(ref browserInitializedTicks);
                    #region 代理设置
                    if (isProxyMode)
                    {
                        var proxyServer = _args.SelectToken("proxy_server")?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(proxyServer))
                        {
                            await Cef.UIThreadTaskFactory.StartNew(() =>
                            {
                                var preferences = new Dictionary<string, object>
                                {
                                    ["mode"] = "fixed_servers",
                                    ["server"] = proxyServer
                                };
                                var success = browser.RequestContext.SetPreference("proxy", preferences, out var error);
                                LogWriteLine($"Set proxy server={proxyServer}, success={success}, error={error}");
                                if (!success) throw new ProxyConnectionException("设置代理失败: " + error);
                            });
                        }

                    }
                    #endregion
                    Ready?.Invoke(this);


                    var task = _args.SelectToken("task")?.Value<JObject>();
                    #region sleep
                    int sleep = 0;
                    if (task.ContainsKey("sleep") && !string.IsNullOrWhiteSpace(task["sleep"].ToString()))
                    {
                        var text = task["sleep"].ToString();
                        try
                        {
                            if (text.Contains("-"))
                            {
                                var values = text.Split('-');
                                sleep = new Random().Next(Convert.ToInt32(values[0]), Convert.ToInt32(values[1]));
                            }
                            else
                            {
                                sleep = Convert.ToInt32(text);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(ex.Message);
                        }
                    }
                    else
                    {
                        sleep = new Random().Next(10, 15);
                    }
                    #endregion

                    string current_url = string.Empty;
                    List<string> urls = new List<string>();
                    List<string> referers = new List<string>();
                    if (_args["url"] is JArray)
                        urls.AddRange(_args["url"].Select(s => s.ToString()));
                    else
                        urls.Add(_args["url"].Value<string>());

                    if (_args["referer"] is JArray)
                        referers.AddRange(_args["referer"].Select(s => s.ToString()));
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(_args["referer"].Value<string>()))
                        {
                            referers.Add(_args["referer"].Value<string>());
                        }

                    }

                    int pvTotal = task.SelectToken("pv")?.Value<int>() ?? 1;
                    var onceClick = Convert.ToBoolean(_args["onceClick"]?.ToString() ?? "false");
                    var clickJump = !onceClick && Convert.ToBoolean(_args["click_jump"]?.ToString() ?? "false");
                    var consentExpression = onceClick || clickJump
                        ? System.Web.HttpUtility.UrlDecode((string)task["gdpr_js"])
                        : null;
                    int.TryParse(task["gdpr_delay"]?.ToString(), out int consentDelayMilliseconds);

                    using (var devToolsClient = browser.GetDevToolsClient())
                    using (var consent = new CookieConsentMonitor(browser, devToolsClient, LogWriteLine, cancellation.Token, consentTimeout))
                    {

                        if (os == 1 || os == 2)
                        {
                            await devToolsClient.Emulation.SetDeviceMetricsOverrideAsync(
                                width: 0,
                                height: 0,
                                deviceScaleFactor: ratio,
                                mobile: true,
                                scale: 1.0,
                                positionX: 0, positionY: 0,
                                screenWidth: devProfile.CssScreenWidth,
                                screenHeight: devProfile.CssScreenHeight,
                                dontSetVisibleSize: false,
                                screenOrientation: new CefSharp.DevTools.Emulation.ScreenOrientation()
                                {
                                    Type = CefSharp.DevTools.Emulation.ScreenOrientationType.PortraitPrimary,
                                    Angle = 0
                                }
                                );
                            await devToolsClient.Emulation.SetTouchEmulationEnabledAsync(true, 5);
                            if (os == 1)
                            {
                                var osv = _args.SelectToken("dev.osv")?.Value<string>();

                                var metadata = new UserAgentMetadata
                                {
                                    Platform = "Android",
                                    PlatformVersion = osv ?? string.Empty,
                                    Architecture = "",
                                    Model = model ?? "",
                                    Mobile = true,
                                    Brands = new List<UserAgentBrandVersion>
                                    {
                                    },
                                    FullVersionList = new List<UserAgentBrandVersion>
                                    {
                                    }
                                };

                                //await devToolsClient.Emulation.SetHardwareConcurrencyOverrideAsync(8);
                                await devToolsClient.Emulation.SetUserAgentOverrideAsync(userAgent: ua, platform: "Linux aarch64", userAgentMetadata: metadata);
                            }
                            else
                            {
                                await devToolsClient.Emulation.SetUserAgentOverrideAsync(userAgent: ua, platform: "iPhone");
                            }
                            await devToolsClient.Emulation.SetEmitTouchEventsForMouseAsync(true, CefSharp.DevTools.Emulation.SetEmitTouchEventsForMouseConfiguration.Mobile);
                            await devToolsClient.Emulation.SetScrollbarsHiddenAsync(true);
                        }
                        else
                        {
                            //width,height 为0 ,代表不强制覆盖视口
                            await devToolsClient.Emulation.SetDeviceMetricsOverrideAsync(
                                width: 0,
                                height: 0,
                                deviceScaleFactor: ratio,
                                mobile: false,
                                scale: 1.0,
                                screenWidth: (int)Math.Ceiling(sw / ratio),
                                screenHeight: (int)Math.Ceiling(sh / ratio));

                            if (ua.Contains("Macintosh"))
                                await devToolsClient.Emulation.SetUserAgentOverrideAsync(userAgent: ua, platform: "MacIntel");
                            else
                            {
                                var osv = _args.SelectToken("dev.osv")?.Value<string>();
                                var full_version = _args.SelectToken("dev.full_version")?.Value<string>() ?? "";
                                var metadata = new UserAgentMetadata
                                {
                                    Platform = "Windows",
                                    PlatformVersion = osv ?? string.Empty,
                                    Architecture = "x86",
                                    Model = "",
                                    Mobile = false,
                                    Bitness = "64",
                                    FullVersion = full_version,
                                    Brands = new List<UserAgentBrandVersion>
                                    {
                                    },
                                    FullVersionList = new List<UserAgentBrandVersion>
                                    {
                                    }
                                };
                                await devToolsClient.Emulation.SetUserAgentOverrideAsync(userAgent: ua, platform: "Win32", userAgentMetadata: metadata);
                            }

                        }

                        consent.Start(consentExpression);

                        for (int pv = 1; pv <= pvTotal; pv++)
                        {
                            if (referers.Count() > 0)
                            {
                                #region 来源处理
                                for (int i = 0; i < Math.Min(urls.Count, referers.Count); i++)
                                {
                                    var referer = referers[i];
                                    var url = urls[i];
                                    if (!referer.Equals("_"))
                                    {
                                        await CefBrowserLoader.LoadUrlAsync(browser, referer, timeoutMilliseconds: 30000, cancellationToken: cancellation.Token);
                                        LogWriteLine($"曝光来源:{referer}");
                                        await CefBrowserLoader.NavigateFromCurrentPageAsync(browser, url, timeoutMilliseconds: 30000, cancellationToken: cancellation.Token);
                                        LogWriteLine($"曝光网址:{url}");
                                    }
                                    else
                                    {
                                        await CefBrowserLoader.LoadUrlAsync(browser, url, timeoutMilliseconds: 30000, cancellationToken: cancellation.Token);
                                        LogWriteLine($"曝光网址:{url}");
                                    }

                                }
                                TargetUrlLoaded?.Invoke(++targetUrlLoadedCount);
                                #endregion
                            }
                            else
                            {

                                #region 曝光网址
                                for (int i = 0; i < urls.Count(); i++)
                                {
                                    try
                                    {
                                        var url = urls[i];

                                        await AddUrls(consumer_id, url);
                                        await CefBrowserLoader.LoadUrlAsync(browser, url, timeoutMilliseconds: 30000, cancellationToken: cancellation.Token);
                                        LogWriteLine($"曝光网址:{url}");
                                        TargetUrlLoaded?.Invoke(++targetUrlLoadedCount);
                                    }
                                    catch (OperationCanceledException) { throw; }
                                    catch (ProxyConnectionException) when (isProxyMode) { throw; }
                                    catch (Exception ex)
                                    {
                                        // 原来仅输出到调试器，正式运行时无法解释 PV 为什么没有增加。
                                        var failures = Interlocked.Increment(ref targetLoadFailures);
                                        if (failures == 1 || failures % 100 == 0)
                                        {
                                            LogWriteLine("目标URL加载未完成，不回传PV: " + ex.Message);
                                        }
                                    }
                                }
                                #endregion
                            }

                            if (onceClick || clickJump)
                            {
                                if (consentDelayMilliseconds > 0)
                                    await Delay(consentDelayMilliseconds);

                                consent.BeginClickPhase();
                                await consent.WaitForClosedAsync(cancellation.Token);
                            }
                            if (onceClick)
                            {
                                #region 单次点击
                                LogWriteLine($"准备点击");
                                await Delay(new Random().Next(5000, 8000));
                                int scrollCount = new Random().Next(1, 3);
                                int totalOffsetY = 0;
                                LogWriteLine($"随机滑动{scrollCount}次");

                                for (int i = 1; i <= scrollCount; i++)
                                {
                                    await consent.WaitForClosedAsync(cancellation.Token);
                                    int y = new Random().Next(300, 500);
                                    totalOffsetY += y;
                                    CefSharpHelper.SendMouseWheelEvent(browser.GetBrowserHost(), 50, 100, 0, -y);
                                    await Delay(new Random().Next(300, 500));
                                }
                                await consent.WaitForClosedAsync(cancellation.Token);
                                CefSharpHelper.SendMouseWheelEvent(browser.GetBrowserHost(), new Random().Next(50, 100), new Random().Next(50, 100), 0, totalOffsetY);

                                await Delay(new Random().Next(3000, 5000));

                                if (task != null && task.ContainsKey("jstext") && !string.IsNullOrWhiteSpace(task["jstext"].ToString()))
                                {
                                    var jstext = System.Web.HttpUtility.UrlDecode(task["jstext"].ToString());
                                    LogWriteLine($"查找位置:{jstext}");
                                    JavascriptResponse response = null;
                                    int try_redo_count = 1;
                                redo_frame:
                                    await consent.WaitForClosedAsync(cancellation.Token);
                                    var frames = browser.GetBrowser().GetFrameNames();
                                    if (frames.Count > 1)
                                    {
                                        LogWriteLine($"FRAMES:{frames.Count}");
                                        if (frames.Count < 3 && try_redo_count++ < 3)
                                        {
                                            await Delay(new Random().Next(2000, 3000));
                                            goto redo_frame;
                                        }
                                        for (int i = 0; i < frames.Count; i++)
                                        {
                                            using var f = browser.GetBrowser().GetFrameByName(frames[i]);
                                            if (f == null || !f.IsValid) continue;
                                            if (!f.Url.Equals("about:blank") && (f.Url.StartsWith("http://") || f.Url.StartsWith("https://") || f.Url.StartsWith("://") || f.Url.StartsWith("//")))
                                            {
                                                await consent.WaitForClosedAsync(cancellation.Token);
                                                response = await f.EvaluateScriptAsync(jstext);
                                                if (response.Success && response.Result != null)
                                                {
                                                    LogWriteLine($"查找结果,成功:{response.Result}");
                                                    break;
                                                }
                                            }
                                        }
                                    }
                                    else
                                    {
                                        response = await browser.EvaluateScriptAsync(jstext);
                                    }

                                    if (response != null && response.Success && !string.IsNullOrWhiteSpace(response.Result?.ToString()))
                                    {
                                        try
                                        {
                                            List<object> tagParams = (List<object>)response.Result;
                                            LogWriteLine($"tagParams:{tagParams.Count},{string.Join(",", tagParams)}");
                                            var target_query = tagParams[4]?.ToString();


                                            var target_express = tagParams[5]?.ToString();
                                            var target_selector = target_query.Replace("{selector}", target_express);
                                            await Delay(1000);
                                            var rect = new List<int>() { Convert.ToInt32(tagParams[0]), Convert.ToInt32(tagParams[1]) };
                                            LogWriteLine($"rect:{rect.Count},{string.Join(",", rect)}");

                                            int _y = new Random().Next(0, rect[1] / 3);

                                            await consent.WaitForClosedAsync(cancellation.Token);
                                            CefSharpHelper.SendMouseWheelEvent(browser.GetBrowserHost(), new Random().Next(50, 100), new Random().Next(50, 100), 0, -_y);
                                            await Delay(1000);
                                            await consent.WaitForClosedAsync(cancellation.Token);
                                            var pt = new Point(rect[0], rect[1]);
                                            current_url = browser.Address;
                                            LogWriteLine($"开始点击:{browser.GetMainFrame().Url},{pt.ToString()}");
                                            if (!string.IsNullOrWhiteSpace(target_query) && !target_query.Equals("fixed"))
                                            {
                                                CefSharpHelper.SendMouseClickEvent(browser.GetBrowserHost(), pt, new Random().Next(10, 100), new Random().Next(10, 50));
                                            }
                                            else
                                            {
                                                CefSharpHelper.SendMouseClickEvent(browser.GetBrowserHost(), pt, new Random().Next(10, 200), new Random().Next(10, 50));
                                            }
                                            LogWriteLine($"点击结束");

                                        }
                                        catch (OperationCanceledException) { throw; }
                                        catch (Exception ex)
                                        {
                                            LogWriteLine($"执行结果,失败:{ex.Message}");

                                        }

                                    }
                                    else
                                    {
                                        LogWriteLine($"查找结果,失败:{response.Success},{response.Message},{response.Result}");
                                    }
                                }
                                #endregion
                            }
                            else
                            {
                                #region 点击动作
                                if (clickJump)
                                {
                                    LogWriteLine($"随机点击开始");
                                    if (task != null && task.ContainsKey("jstext") && !string.IsNullOrWhiteSpace(task["jstext"].ToString()))
                                    {
                                        var jstext = System.Web.HttpUtility.UrlDecode(task["jstext"].ToString());
                                        int scrollCount = new Random().Next(3, 10);
                                        LogWriteLine($"随机滑动{scrollCount}次");
                                        for (int i = 1; i <= scrollCount; i++)
                                        {
                                            await consent.WaitForClosedAsync(cancellation.Token);
                                            CefSharpHelper.SendMouseWheelEvent(browser.GetBrowserHost(), 50, 100, 0, -new Random().Next(550, 850));
                                            await Delay(new Random().Next(300, 500));
                                        }
                                        await consent.WaitForClosedAsync(cancellation.Token);
                                        LogWriteLine($"查找链接:{jstext}");
                                        JavascriptResponse response = null;
                                        var frames = browser.GetBrowser().GetFrameNames();
                                        if (frames.Count > 1)
                                        {
                                            for (int i = 0; i < frames.Count; i++)
                                            {
                                                using var f = browser.GetBrowser().GetFrameByName(frames[i]);
                                                if (f == null || !f.IsValid) continue;
                                                if (!f.Url.Equals("about:blank") && (f.Url.StartsWith("http://") || f.Url.StartsWith("https://") || f.Url.StartsWith("://") || f.Url.StartsWith("//")))
                                                {
                                                    await consent.WaitForClosedAsync(cancellation.Token);
                                                    response = await f.EvaluateScriptAsync(jstext);
                                                    if (response.Success && response.Result != null)
                                                    {
                                                        LogWriteLine($"查找结果:{response.Result}");
                                                        break;
                                                    }
                                                }
                                            }
                                        }
                                        else
                                        {

                                            response = await browser.EvaluateScriptAsync(jstext);
                                        }
                                        if (response != null && response.Success && !string.IsNullOrWhiteSpace(response.Result?.ToString()))
                                        {
                                            List<object> tagParams = (List<object>)response.Result;
                                            var target_query = tagParams[4]?.ToString();
                                            var target_express = tagParams[5]?.ToString();
                                            var target_selector = target_query.Replace("{selector}", target_express);
                                            await Delay(1000);
                                            var redo_click_count = 5;
                                            var redo_click_index = 1;
                                        redo_click:
                                            await consent.WaitForClosedAsync(cancellation.Token);
                                            var rect = CefSharpHelper.GetElementRect(browser, target_selector);
                                            if (rect != null)
                                            {
                                                await consent.WaitForClosedAsync(cancellation.Token);
                                                var pt = new Point(rect[0], rect[1]);
                                                current_url = browser.Address;
                                                LogWriteLine($"点击开始:{browser.GetMainFrame().Url},{pt.ToString()}");
                                                CefSharpHelper.SendMouseClickEvent(browser.GetBrowserHost(), pt, new Random().Next(5, 20), new Random().Next(5, 10));
                                                await Delay(new Random().Next(2000, 3000));

                                            }
                                            var target_url = browser.Address;
                                            if (target_url.Equals(current_url))
                                            {
                                                if (redo_click_index < redo_click_count)
                                                {
                                                    redo_click_index++;
                                                    LogWriteLine($"没点中,再来一次");
                                                    await consent.WaitForClosedAsync(cancellation.Token);
                                                    CefSharpHelper.SendMouseWheelEvent(browser.GetBrowserHost(), 50, 100, 0, -new Random().Next(100, 550));
                                                    await Delay(new Random().Next(1000, 2000));
                                                    goto redo_click;
                                                }
                                            }
                                            await Delay(2000);

                                            scrollCount = new Random().Next(3, 10);
                                            LogWriteLine($"随机滑动{scrollCount}次");
                                            for (int i = 1; i <= scrollCount; i++)
                                            {
                                                await consent.WaitForClosedAsync(cancellation.Token);
                                                CefSharpHelper.SendMouseWheelEvent(browser.GetBrowserHost(), 50, 100, 0, -new Random().Next(550, 850));
                                                await Delay(new Random().Next(300, 500));
                                            }
                                            LogWriteLine($"点击结束:{target_url}");
                                        }

                                    }
                                    else
                                    {
                                        await LinkNavigator.ClickRandomLinkAsync(browser, devToolsClient.Page,
                                            consent, LogWriteLine, cancellation.Token);
                                    }
                                }
                                else
                                {
                                    //LogWriteLine($"本次不点击");
                                }
                                #endregion
                            }

                            if (pv < pvTotal)
                            {
                                await Delay(sleep * 1000);
                                await consent.WaitForClosedAsync(cancellation.Token);
                                consent.EndClickPhase();
                            }
                        }


                        await TaskDelay(sleep, "关闭浏览器");
                        await consent.WaitForClosedAsync(cancellation.Token);

                        if (enableCache)
                        {
                            // 1. 停止当前页面并卸载旧网页
                            await StopCurrentPageAsync();

                            // 2. 停止 Origin 收集
                            requestHandler.StopTracking();
                            // 3. 固定 Origin 集合
                            List<string> origins = requestHandler.GetOrigins();
                            //LogWriteLine("UV 页面卸载完成，收集到 Origin：" + origins.Count);
                            const string storageTypes = "local_storage,indexeddb,service_workers,cache_storage,file_systems,websql";
                            foreach (string origin in origins)
                            {
                                var result = await devToolsClient.Storage.ClearDataForOriginAsync(origin, storageTypes);

                                if (!result.Success)
                                {
                                    throw new InvalidOperationException("清理网站存储失败：" + origin);
                                }
                            }
                            using (var manager = await requestContext.GetCookieManagerAsync())
                            {
                                if (manager == null)
                                    throw new InvalidOperationException("CookieManager initialization failed.");
                                int deleted = await manager.DeleteCookiesAsync();
                                if (deleted < 0)
                                    throw new InvalidOperationException("Cookie deletion failed.");
                                await manager.FlushStoreAsync();
                            }
                        }

                    }
                    TaskSucceeded = true;
                }
                catch (OperationCanceledException)
                {

                }
                catch (ProxyConnectionException ex) when (isProxyMode)
                {
                    TaskError = ex.Message;
                    host.InvokeOnUiThreadIfRequired(() => ProxyFailed?.Invoke(this, ex.Message));
                }
                catch (Exception ex)
                {
                    TaskError = ex.ToString();
                    LogWriteLine(ex.Message);
                }
                finally
                {
                    host.InvokeOnUiThreadIfRequired(() => host.Close());
                }
            });
        }



        /// <summary>
        /// 停止当前 UV 页面活动，并卸载旧网页。
        /// 保留 Chromium 实例，供后续 CDP 清理使用。
        /// </summary>
        private async Task StopCurrentPageAsync()
        {
            if (browser == null || !browser.IsBrowserInitialized)
                return;
            // 1. 停止当前页面加载
            browser.Stop();
            // 2. 导航到 about:blank，卸载原页面
            // 注意：不能使用已经取消的 cancellation.Token
            await CefBrowserLoader.LoadUrlAsync(browser, "about:blank", timeoutMilliseconds: 10000, cancellationToken: CancellationToken.None);
            // 3. 确认主页面已经切换
            string currentUrl = browser.GetMainFrame().Url;
            if (!string.Equals(currentUrl, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UV 页面卸载失败，当前页面：" + currentUrl);
            }
            //LogWriteLine("UV 页面已卸载，当前地址：about:blank");
        }


        public void CancelProxy(string reason)
        {
            TaskError = reason;
            cancellation.Cancel();
            if (!host.IsDisposed) host.Close();
        }
        private void ExpireProxy()
        {
            if (Interlocked.Exchange(ref proxyExpired, 1) != 0) return;
            TaskError = "代理IP已到期";
            try { cancellation.Cancel(); } catch (ObjectDisposedException) { return; }
            try { host.InvokeOnUiThreadIfRequired(() => { if (!host.IsDisposed) host.Close(); }); }
            catch (InvalidOperationException) { }
        }
        private Task Delay(int milliseconds) { return Task.Delay(milliseconds, cancellation.Token); }





        private async Task TaskDelay(
            int interval,
            string text = "结束")
        {
            var token = cancellation.Token;

            token.ThrowIfCancellationRequested();

            if (interval <= 0)
                return;

            // 隐藏模式：一次性等待，不逐秒唤醒
            if (isHiddenMode)
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(interval),
                    token);

                return;
            }

            var stopwatch = Stopwatch.StartNew();
            int lastRemaining = -1;

            while (true)
            {
                token.ThrowIfCancellationRequested();

                double remainingSeconds =
                    interval - stopwatch.Elapsed.TotalSeconds;

                if (remainingSeconds <= 0)
                    break;

                int remaining =
                    (int)Math.Ceiling(remainingSeconds);

                if (remaining != lastRemaining)
                {
                    lastRemaining = remaining;

                    string title = string.Format(
                        "{0}{1}秒后{2}.",
                        caption,
                        remaining,
                        text);

                    try
                    {
                        host.InvokeOnUiThreadIfRequired(() =>
                        {
                            if (!token.IsCancellationRequested &&
                                !host.IsDisposed &&
                                host.IsHandleCreated)
                            {
                                host.Text = title;
                            }
                        });
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }
                }

                int waitMilliseconds = Math.Max(
                    1,
                    Math.Min(
                        1000,
                        (int)Math.Ceiling(
                            remainingSeconds * 1000)));

                await Task.Delay(waitMilliseconds, token);
            }

            token.ThrowIfCancellationRequested();
        }




        public void Close() { if (!host.IsDisposed) { host.Close(); if (!host.IsDisposed) host.Dispose(); } }


        SemaphoreSlim _semaphore = new SemaphoreSlim(1);
        private async Task AddUrls(int index, string url)
        {
            await _semaphore.WaitAsync();
            try
            {
                System.IO.File.AppendAllText($"./tmp/urls_{index}.log", $"{url}{System.Environment.NewLine}");
            }
            catch (Exception)
            {


            }
            finally
            {
                _semaphore.Release();
            }
        }

        SemaphoreSlim _semaphore_dev = new SemaphoreSlim(1);
        private async Task AddDevs(int index, JObject dev)
        {
            await _semaphore_dev.WaitAsync();
            try
            {
                System.IO.File.AppendAllText($"./tmp/dev_{index}.log", $"{JsonConvert.SerializeObject(dev, Formatting.None)}{System.Environment.NewLine}");
            }
            catch (Exception)
            {


            }
            finally
            {
                _semaphore_dev.Release();
            }
        }
    }
}

