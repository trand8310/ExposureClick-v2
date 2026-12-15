using SharedCommunication;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Text.Json;

namespace MainClient.Services;

internal sealed record CacheState(string Status, int Port = 0, CacheReport Report = null);

// 进程与主窗口同寿命。停止任务不清空缓存，也不反复启动服务。
internal sealed class CacheServiceHost(RunLog log, Common.AppSetting settings) : IDisposable
{
    private readonly object gate = new();
    private Process process;
    private int configuredPort;
    private int listeningPort;
    private string secret;
    private bool disposed;
    private long retryAt;

    internal volatile CacheState State;

    // 工作者只读一个共享整数，切换类型无需重启，也不必为已关闭的类型查询缓存服务。
    private readonly object filterGate = new();
    private MemoryMappedFile map;
    private MemoryMappedViewAccessor filters;
    private int FilterFlags => (int)(settings.SharedCacheTypes & CacheTypes.All) |
        (settings.AllowSameCookieCache ? CacheProtocol.SameCookieOption : 0) |
        (settings.UseDefaultJsCacheDuration ? settings.DefaultJsCacheMinutes << CacheProtocol.JsMinutesShift : 0);

    internal void UpdateTypes()
    {
        lock (filterGate) filters?.Write(0, FilterFlags);
    }

    internal static int ReadPort()
    {
        var settings = System.Configuration.ConfigurationManager.AppSettings;
        return int.TryParse(settings["SharedCachePort"], out var value) && value is >= 0 and <= 65535 ? value : 0;
    }

    internal Task EnsureAsync(int requested, Task previous) => Task.Run(async () =>
    {
        await previous.ConfigureAwait(false);
        Ensure(requested);
    });

    private void Ensure(int requested)
    {
        lock (gate)
        {
            if (disposed) return;
            if (requested < 0)
            {
                State = null;
                Stop();
                retryAt = 0;
                return;
            }
            if (requested == configuredPort && (process is { HasExited: false } || Environment.TickCount64 < retryAt)) return;
            Stop();
            configuredPort = requested;
            State = new("启动中");
            try
            {
                var folder = Path.Combine(AppContext.BaseDirectory, "CacheService");
                var start = new ProcessStartInfo(Path.Combine(folder, "CacheService.exe"))
                {
                    WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                };
                secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                map = MemoryMappedFile.CreateNew(CacheProtocol.FilterName(secret), sizeof(int));
                lock (filterGate)
                {
                    filters = map.CreateViewAccessor();
                    filters.Write(0, FilterFlags);
                }
                SetEnvironment(start, configuredPort);
                process = Process.Start(start) ?? throw new IOException("无法创建缓存进程");
                var ready = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                if (ready == null || !ready.StartsWith(CacheProtocol.ReadyPrefix, StringComparison.Ordinal) ||
                    !int.TryParse(ready.AsSpan(CacheProtocol.ReadyPrefix.Length), out listeningPort) ||
                    listeningPort is < 1 or > 65535 || (configuredPort != 0 && listeningPort != configuredPort))
                    throw new IOException(ready ?? "服务已退出");
                retryAt = 0;
                State = new("运行中", listeningPort);
                _ = ReadReportsAsync(process);
                log.Write($"共享静态资源缓存已启动，地址 127.0.0.1:{listeningPort}");
                Serilog.Log.Information("共享缓存服务已启动 Port={Port} PID={Pid}", listeningPort, process.Id);
            }
            catch (Exception ex)
            {
                Stop();
                State = new("启动失败，请查看运行日志");
                retryAt = Environment.TickCount64 + 5000;
                log.Write($"共享缓存服务启动失败（端口 {configuredPort}），将使用浏览器原有加载方式。{ex.Message}");
                Serilog.Log.Warning(ex, "共享缓存服务启动失败 Port={Port}", configuredPort);
            }
        }
    }

    private async Task ReadReportsAsync(Process owner)
    {
        try
        {
            while (await owner.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                var report = JsonSerializer.Deserialize<CacheReport>(line);
                if (report?.Types?.Length != Enum.GetValues<CacheKind>().Length) continue;
                lock (gate)
                {
                    if (process != owner) return;
                    State = new("运行中", listeningPort, report);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException)
        {
            Serilog.Log.Debug(ex, "共享缓存统计管道已关闭");
        }
        lock (gate)
        {
            if (process == owner) State = new("服务已断开", Report: State?.Report);
        }
    }

    private void SetEnvironment(ProcessStartInfo start, int port)
    {
        start.Environment[CacheProtocol.PortVariable] = port.ToString();
        start.Environment[CacheProtocol.SecretVariable] = secret;
    }

    public void ConfigureWorker(ProcessStartInfo start)
    {
        lock (gate)
        {
            start.Environment.Remove(CacheProtocol.PortVariable);
            start.Environment.Remove(CacheProtocol.SecretVariable);
            if (process is { HasExited: false }) SetEnvironment(start, listeningPort);
        }
    }

    private void Stop()
    {
        lock (filterGate)
        {
            filters?.Dispose();
            filters = null;
            map?.Dispose();
            map = null;
        }
        if (process == null) return;
        try
        {
            process.StandardInput.Close();
            // 服务收到 EOF 后会跳过批次间隔，把已接收的公开资源写完再退出。
            if (!process.WaitForExit(5000))
            {
                Serilog.Log.Warning("共享缓存服务退出超时，尚未落盘的缓存可能丢失");
                process.Kill();
            }
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "关闭共享缓存服务失败"); }
        finally { process.Dispose(); process = null; secret = null; }
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; Stop(); }
    }
}
