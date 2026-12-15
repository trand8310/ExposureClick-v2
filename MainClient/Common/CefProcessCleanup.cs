using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using Serilog;

namespace MainClient.Common
{
    // 清理本项目部署目录中的孤儿进程；保留仍有存活父进程的实例。
    internal static class CefProcessCleanup
    {
        private sealed class Entry
        {
            public int Id, ParentId;
            public string Path, CommandLine, Name;
            public DateTime? StartedUtc;
        }

        public static void ClearOrphans(string baseDirectory)
        {
            try
            {
                var root = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var entries = new Dictionary<int, Entry>();
                using (var search = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, Name, ExecutablePath, CommandLine, CreationDate FROM Win32_Process"))
                using (var results = search.Get())
                {
                    foreach (ManagementObject row in results)
                    using (row)
                    {
                        try
                        {
                            var entry = new Entry { Id = Convert.ToInt32(row["ProcessId"]), ParentId = Convert.ToInt32(row["ParentProcessId"]), Name = row["Name"] as string, Path = row["ExecutablePath"] as string, CommandLine = row["CommandLine"] as string };
                            var creation = row["CreationDate"] as string;
                            if (!string.IsNullOrEmpty(creation)) entry.StartedUtc = ManagementDateTimeConverter.ToDateTime(creation).ToUniversalTime();
                            entries[entry.Id] = entry;
                        }
                        catch (Exception ex) { Log.Debug(ex, "读取进程信息失败"); }
                    }
                }
                var stale = new HashSet<int>();
                foreach (var entry in entries.Values)
                {
                    if (!IsProjectBinary(root, entry.Path, "CefClient.exe") || string.IsNullOrEmpty(entry.CommandLine)) continue;
                    if (entry.CommandLine.IndexOf("hwnd=", StringComparison.OrdinalIgnoreCase) < 0 || entry.CommandLine.IndexOf("clientId=", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!HasLiveParent(entry, entries)) stale.Add(entry.Id);
                }
                bool changed;
                do
                {
                    changed = false;
                    foreach (var entry in entries.Values)
                    {
                        if (stale.Contains(entry.Id) || !IsProjectBinary(root, entry.Path, "CefSharp.BrowserSubprocess.exe")) continue;
                        if (stale.Contains(entry.ParentId) || !HasLiveParent(entry, entries)) changed |= stale.Add(entry.Id);
                    }
                } while (changed);
                foreach (var entry in entries.Values.Where(e => stale.Contains(e.Id)).OrderByDescending(e => string.Equals(e.Name, "CefSharp.BrowserSubprocess.exe", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!entry.StartedUtc.HasValue) continue;
                    try
                    {
                        using (var process = Process.GetProcessById(entry.Id))
                        {
                            if (process.HasExited || Math.Abs((process.StartTime.ToUniversalTime() - entry.StartedUtc.Value).TotalSeconds) > 1) continue;
                            // 再次核对路径，避免 PID 复用误伤其他程序。
                            if (!string.Equals(process.MainModule.FileName, entry.Path, StringComparison.OrdinalIgnoreCase)) continue;
                            process.Kill();
                            process.WaitForExit(3000);
                            Log.Information("已清理残留浏览器进程 {ProcessId} {ProcessName}", entry.Id, entry.Name);
                        }
                    }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                    catch (Exception ex) { Log.Warning(ex, "清理残留浏览器进程失败 {ProcessId}", entry.Id); }
                }
            }
            catch (Exception ex) { Log.Warning(ex, "扫描残留浏览器进程失败"); }
        }
        private static bool HasLiveParent(Entry entry, Dictionary<int, Entry> entries)
        {
            Entry parent;
            if (entry.ParentId <= 0 || !entries.TryGetValue(entry.ParentId, out parent)) return false;
            if (!entry.StartedUtc.HasValue || !parent.StartedUtc.HasValue) return true;
            return parent.StartedUtc.Value <= entry.StartedUtc.Value;
        }
        internal static bool IsProjectBinary(string root, string path, string expectedName)
        {
            if (string.IsNullOrEmpty(path) || !string.Equals(Path.GetFileName(path), expectedName, StringComparison.OrdinalIgnoreCase)) return false;
            string parent = Path.GetDirectoryName(Path.GetFullPath(path));
            if (string.Equals(parent, Path.Combine(root, "CefClient"), StringComparison.OrdinalIgnoreCase)) return true;
            var chrome = Path.Combine(root, "chrome");
            var parentDirectory = Directory.GetParent(parent);
            var folderName = Path.GetFileName(parent);
            if (parentDirectory == null || !string.Equals(parentDirectory.FullName, chrome, StringComparison.OrdinalIgnoreCase) || !folderName.StartsWith("CefClient", StringComparison.OrdinalIgnoreCase)) return false;
            var suffix = folderName.Substring("CefClient".Length);
            return suffix.Length > 0 && suffix.All(char.IsDigit);
        }
    }
}
