using SharedCommunication;
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;

internal static class MainWindowTest
{
    // 隔离可写配置、诊断日志和进程清理范围。可选的退出测试仅使用回环地址。
    public static void Run(string mainPath, bool visibleExit = false, bool sharedCache = false)
    {
        var source = new FileInfo(mainPath);
        var root = Directory.CreateTempSubdirectory("main-window-");
        try
        {
            var exe = Path.Combine(root.FullName, source.Name);
            source.CopyTo(exe);
            foreach (var pattern in new[] { "*.dll", "*.dll.config", "*.deps.json", "*.runtimeconfig.json" })
                foreach (var file in source.Directory.EnumerateFiles(pattern))
                    file.CopyTo(Path.Combine(root.FullName, file.Name));

            var cache = root.CreateSubdirectory("CacheService");
            foreach (var file in new DirectoryInfo(Path.Combine(source.DirectoryName, "CacheService")).EnumerateFiles())
                file.CopyTo(Path.Combine(cache.FullName, file.Name));
            var data = root.CreateSubdirectory("Data");
            for (int i = 1; i <= 9; i++)
            {
                var name = $"ua_{i}.txt";
                File.Copy(Path.Combine(source.DirectoryName, "Data", name), Path.Combine(data.FullName, name));
            }
            var workingDirectory = root.CreateSubdirectory("working").FullName;
            var settings = Path.Combine(root.FullName, "appSetting.json");
            if (visibleExit || sharedCache)
            {
                VisibleExitTest.Run(source.DirectoryName, root, exe, sharedCache);
                return;
            }
            OpenAndClose(exe, workingDirectory);
            using var saved = JsonDocument.Parse(File.ReadAllText(settings));
            if (saved.RootElement.GetProperty("MaxParallel").GetInt32() < 1)
                throw new Exception("Invalid default concurrency");

            File.WriteAllText(settings, """{"MaxParallel":0,"IpValiditySeconds":-1,"TaskIdentify":"离线测试"}""");
            OpenAndClose(exe, workingDirectory);
            Console.WriteLine("MainClient first launch, legacy settings, WM_COPYDATA and clean shutdown passed.");
        }
        finally
        {
            // 进程已退出后系统可能仍在卸载 CEF 映像。只重试本次测试的临时目录。
            for (int attempt = 0; ; attempt++)
            {
                try { root.Delete(recursive: true); break; }
                catch (Exception ex) when (attempt < 30 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(150);
                }
            }
        }
    }

    private static void OpenAndClose(string exe, string workingDirectory)
    {
        using var process = Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
            WindowStyle = ProcessWindowStyle.Minimized
        });
        try
        {
            var deadline = Stopwatch.StartNew();
            while (!process.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(20))
            {
                process.Refresh();
                if (process.MainWindowTitle.StartsWith("曝光点击-", StringComparison.Ordinal)) break;
                Thread.Sleep(100);
            }
            if (process.HasExited || !process.MainWindowTitle.StartsWith("曝光点击-", StringComparison.Ordinal))
                throw new Exception("MainClient window not found");

            const string log = """{"Msg":"OnTaskLogHandler","ClientId":"test","Data":{"Message":"本机通信测试"}}""";
            if (!CopyDataMessage.Send(process.MainWindowHandle, log, messageType: CopyDataMessage.LogMessage))
                throw new Exception("MainClient rejected log message");
            if (!process.CloseMainWindow() || !process.WaitForExit(15000) || process.ExitCode != 0)
                throw new Exception("MainClient failed to exit cleanly");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
        }
    }
}
