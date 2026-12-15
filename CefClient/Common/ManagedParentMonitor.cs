using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace CefClient.Common
{
    internal static class ManagedParentMonitor
    {
        public static void Start(string[] args)
        {
            var pidArgument = args.FirstOrDefault(x => x.StartsWith("--owner-pid=", StringComparison.OrdinalIgnoreCase));
            var startArgument = args.FirstOrDefault(x => x.StartsWith("--owner-start-ticks=", StringComparison.OrdinalIgnoreCase));
            if (pidArgument == null && startArgument == null) return; // 兼容直接调试和旧启动方式。
            int pid;
            long ticks;
            if (pidArgument == null || startArgument == null || !int.TryParse(pidArgument.Substring("--owner-pid=".Length), out pid) ||
                !long.TryParse(startArgument.Substring("--owner-start-ticks=".Length), out ticks) || pid <= 0 || ticks <= 0)
                throw new ArgumentException("无效的主进程身份");
            Process parent;
            try
            {
                parent = Process.GetProcessById(pid);
                if (parent.HasExited || Math.Abs(parent.StartTime.ToUniversalTime().Ticks - ticks) > TimeSpan.TicksPerSecond)
                {
                    parent.Dispose();
                    throw new InvalidOperationException("主进程已退出或进程编号已被复用");
                }
            }
            catch (ArgumentException) { throw new InvalidOperationException("主进程已退出"); }
            Task.Run(() =>
            {
                using (parent)
                {
                    try { parent.WaitForExit(); }
                    catch (Exception ex) { Trace.TraceWarning("等待主进程失败: " + ex.Message); }
                    // 父进程已退出或无法确认其状态；退出会关闭作业句柄并结束浏览器子进程。
                    Environment.Exit(0);
                }
            });
        }
    }
}
