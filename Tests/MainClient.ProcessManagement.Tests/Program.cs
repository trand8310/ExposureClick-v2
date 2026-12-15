using MainClient.Common;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "launcher") {
            var p = Process.Start(new ProcessStartInfo(args[1], "hwnd=1 clientId=stale spawn \"" + args[2] + "\"") { UseShellExecute = false });
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(args[2]) && DateTime.UtcNow < deadline) Thread.Sleep(30);
            return File.Exists(args[2]) ? 0 : 1;
        }
        if (args.Length > 0 && args[0].StartsWith("hwnd=")) {
            if (args.Length > 3 && args[2] == "spawn") {
                var sub = Process.Start(new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CefSharp.BrowserSubprocess.exe"), "sub") { UseShellExecute = false });
                File.WriteAllText(args[3], Process.GetCurrentProcess().Id + "," + sub.Id);
            }
            Thread.Sleep(60000); return 0;
        }
        if (args.Length > 0 && args[0] == "sub") { Thread.Sleep(60000); return 0; }
        var root = Path.Combine(Path.GetTempPath(), "cef-cleanup-test-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "CefClient"); Directory.CreateDirectory(dir);
        var client = Path.Combine(dir, "CefClient.exe"); var subprocess = Path.Combine(dir, "CefSharp.BrowserSubprocess.exe");
        // The .NET apphost looks for the original assembly, even when the host is renamed.
        var assembly = typeof(Program).Assembly.Location;
        var host = Path.ChangeExtension(assembly, ".exe");
        File.Copy(host, client);
        File.Copy(host, subprocess);
        foreach (var file in new[] { assembly, Path.ChangeExtension(assembly, ".deps.json"),
            Path.ChangeExtension(assembly, ".runtimeconfig.json"), typeof(Serilog.Log).Assembly.Location })
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        var liveFile = Path.Combine(root, "live.txt"); var staleFile = Path.Combine(root, "stale.txt");
        Process live = null; Process stale = null; Process staleSub = null; Process liveSub = null;
        try {
            live = Process.Start(new ProcessStartInfo(client, "hwnd=1 clientId=live spawn \"" + liveFile + "\"") { UseShellExecute = false });
            WaitFile(liveFile);
            liveSub = Process.GetProcessById(int.Parse(File.ReadAllText(liveFile).Split(',')[1]));
            using (var launcher = Process.Start(new ProcessStartInfo(host, "launcher \"" + client + "\" \"" + staleFile + "\"") { UseShellExecute = false })) {
                launcher.WaitForExit(); if (launcher.ExitCode != 0) throw new Exception("launcher failed");
            }
            var ids = File.ReadAllText(staleFile).Split(',');
            stale = Process.GetProcessById(int.Parse(ids[0])); staleSub = Process.GetProcessById(int.Parse(ids[1]));
            CefProcessCleanup.ClearOrphans(root);
            Assert(stale.WaitForExit(5000), "orphan CefClient survived");
            Assert(staleSub.WaitForExit(5000), "orphan Chromium child survived");
            Assert(!live.HasExited && !liveSub.HasExited, "active client or its subprocess was killed");
            Console.WriteLine("Orphan clients and subprocesses removed; active client and subprocess preserved."); return 0;
        }
        finally {
            foreach (var p in new[] { live, liveSub, stale, staleSub }) if (p != null) { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(); } } catch { } p.Dispose(); }
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
    private static void WaitFile(string path) { var end = DateTime.UtcNow.AddSeconds(10); while (!File.Exists(path) && DateTime.UtcNow < end) Thread.Sleep(30); if (!File.Exists(path)) throw new Exception("helper did not start"); }
    private static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
}
