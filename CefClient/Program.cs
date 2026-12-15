using CefClient.Common;
using CefSharp;
using CefSharp.WinForms;
using System;
using System.Linq;
using System.Windows.Forms;

namespace CefClient
{
    public class Program
    {
        // 保持句柄到进程退出；提前关闭会同时终止本进程。
        private static ChildProcessJob childJob;
        [STAThread]
        public static int Main(string[] args)
        {
            // 在 CEF 初始化之前加入作业，确保随后创建的所有 Chromium 子进程自动受管。
            SharedCacheClient.Initialize();
            string jobError = null;
            if (args.Any(x => x.StartsWith("hwnd=", StringComparison.OrdinalIgnoreCase)) &&
                args.Any(x => x.StartsWith("clientId=", StringComparison.OrdinalIgnoreCase)))
            {
                try { childJob = ChildProcessJob.Create(); }
                catch (Exception ex) { jobError = ex.Message; System.Diagnostics.Trace.TraceWarning("CefClient 子进程作业初始化失败: " + ex.Message); }
            }
            try { ManagedParentMonitor.Start(args); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("托管主进程不可用: " + ex.Message); return 1; }
            ApplicationConfiguration.Initialize();
            // 主线程在消息循环退出后显式关闭 CEF。
            CefSharpSettings.ShutdownOnExit = false;
            var consumerArgument = args.FirstOrDefault(x => x.StartsWith("--consumer-id=", StringComparison.OrdinalIgnoreCase));
            var settings = new CefSettings()
            {
                Locale = "zh-CN",
                LogSeverity = LogSeverity.Disable,
                UserAgent = "Mozilla/5.0 (Linux; Android 13; SM-G981B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/116.0.0.0 Mobile Safari/537.36",
            };
            if (consumerArgument != null)
            {
                try
                {
                    CefCachePaths.RootCachePath = CefCachePaths.GetConsumerRootCachePath(consumerArgument.Substring("--consumer-id=".Length));
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("CEF 根缓存目录无效: " + ex.Message); return 1; }
            }
 
            settings.RootCachePath = CefCachePaths.RootCachePath;
            settings.CefCommandLineArgs.Add("autoplay-policy", "no-user-gesture-required");
            settings.CefCommandLineArgs.Add("use-fake-ui-for-media-stream");
            settings.CefCommandLineArgs.Add("enable-usermedia-screen-capturing");
            settings.CefCommandLineArgs.Add("enable-media-stream", "1");
            try
            {
                if (!Cef.Initialize(settings, performDependencyCheck: true, browserProcessHandler: null))
                {
                    System.Diagnostics.Trace.TraceWarning("CEF 初始化失败（返回 false）");
                    return 1;
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("CEF 初始化异常: " + ex); return 1; }
            try { Run(args, jobError); }
            finally
            {
                Cef.Shutdown();
                GC.KeepAlive(childJob);
            }
            return 0;
        }

        private static void Run(string[] args, string jobError)
        {
            var hwndArgument = args.FirstOrDefault(x => x.StartsWith("hwnd=", StringComparison.OrdinalIgnoreCase));
            var clientArgument = args.FirstOrDefault(x => x.StartsWith("clientId=", StringComparison.OrdinalIgnoreCase));
            long mainHandle;
            if (hwndArgument != null && clientArgument != null && long.TryParse(hwndArgument.Substring(5), out mainHandle) && mainHandle != 0)
            {
                using var context = new BackgroundApplicationContext(new IntPtr(mainHandle), clientArgument.Substring("clientId=".Length), jobError);
                Application.Run(context);
            }
            else
            {
                var sessions = new BrowserSessionManager();
                using (var mainForm = new MainForm(sessions))
                {
                    mainForm.FormClosed += (sender, e) => sessions.CloseAll();
                    Application.Run(mainForm);
                }
            }
        }
    }
}
