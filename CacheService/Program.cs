using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using SharedCommunication;
using System.Text.Json;

namespace CacheService;

internal static class Program
{
    private static readonly CacheCounts[] Counts = Enum.GetValues<CacheKind>().Select(_ => new CacheCounts(0, 0, 0)).ToArray();
    private static readonly MemoryCache Sessions = new(64 * 1024 * 1024);
    private static readonly SemaphoreSlim Clients = new(256);
    private static readonly SemaphoreSlim Transfers = new(12);

    public static async Task<int> Main()
    {
        try
        {
            int port = int.Parse(Environment.GetEnvironmentVariable(CacheProtocol.PortVariable));
            byte[] secret = Convert.FromHexString(Environment.GetEnvironmentVariable(CacheProtocol.SecretVariable));
            if (port is < 0 or > 65535 || secret.Length != 32) return 2;
            using var server = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            // 自动重启时旧实例可能仍在退出。
            for (int retry = 0; ; retry++)
            {
                try { server.Start(128); break; }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse && retry < 12)
                { await Task.Delay(100); }
            }
            // 使用配置值区分缓存目录，自动分配时始终复用同一份数据。
            var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Data", port.ToString()));
            using var lease = await AcquireDirectoryAsync(Path.Combine(directory.FullName, "cache.lock"));
            var disk = new DiskCache(directory.FullName);
            await using var cache = new BufferedCache(disk);
            using var shutdown = new CancellationTokenSource();
            Console.WriteLine(CacheProtocol.ReadyPrefix + ((IPEndPoint)server.LocalEndpoint).Port);
            // 主进程退出（包括异常退出）会关闭匿名管道。不要在服务中启动浏览器或访问外网。
            _ = ReportAsync(disk, cache, shutdown.Token);
            var closed = Task.Run(() => Console.ReadLine());
            while (!closed.IsCompleted)
            {
                var accept = server.AcceptTcpClientAsync();
                if (await Task.WhenAny(closed, accept) == closed) break;
                var client = await accept;
                if (!Clients.Wait(0)) { client.Dispose(); continue; }
                _ = ServeAsync(client, secret, cache, shutdown.Token);
            }
            server.Stop();
            await shutdown.CancelAsync();
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.Message); return 1; }
    }

    // 主进程通过已有的标准输出管道接收统计，无需轮询服务或传输网址。
    private static async Task ReportAsync(DiskCache disk, BufferedCache cache, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            CacheReport previous = null;
            do
            {
                var (files, used) = disk.Usage();
                var buffer = cache.Stats();
                CacheCounts[] types;
                lock (Counts) types = [.. Counts];
                var sessionBytes = Sessions.Used;
                if (previous?.Files == files && previous.Used == used && previous.SessionBytes == sessionBytes &&
                    previous.Buffer == buffer && types.SequenceEqual(previous.Types)) continue;
                previous = new CacheReport(types, files, used, sessionBytes, buffer);
                await Console.Out.WriteLineAsync(JsonSerializer.Serialize(previous));
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) { } // 主进程已关闭管道。
    }

    // 自动端口不会阻止两个实例同时启动，必须单独保护磁盘索引。
    private static async Task<FileStream> AcquireDirectoryAsync(string path)
    {
        for (int retry = 0; ; retry++)
        {
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (retry < 12) { await Task.Delay(100); }
        }
    }

    private static async Task ServeAsync(TcpClient client, byte[] secret, BufferedCache cache, CancellationToken shutdown)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown))
        try
        {
            timeout.CancelAfter(3000);
            client.NoDelay = true;
            var stream = client.GetStream();
            var token = timeout.Token;
            await CacheProtocol.AuthenticateAsync(stream, secret, true, token);
            var header = new byte[CacheProtocol.HeaderLength];
            var result = new byte[4];
            while (true)
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                await stream.ReadExactlyAsync(header, token);
                timeout.CancelAfter(5000);
                var key = Convert.ToHexString(header.AsSpan(0, 32));
                int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(32));
                bool sessionOnly = (header[36] & CacheProtocol.SessionOnly) != 0;
                int kind = header[36] & ~CacheProtocol.SessionOnly;
                if (kind >= Counts.Length || length > CacheProtocol.MaxRecord ||
                    (length < 0 && (kind != (int)CacheKind.Script || length < -CacheProtocol.MaxJsMinutes))) return;
                await Transfers.WaitAsync(token);
                try
                {
                    if (length <= 0)
                    {
                        var data = sessionOnly ? Sessions.Read(key) : await cache.ReadAsync(key, token);
                        // 两个键在同一次请求中查询，只记录一次命中或未命中。
                        if (data.Length == 0 && length < 0)
                        {
                            var fallback = Convert.ToHexString(CacheProtocol.JsFallbackKey(header.AsSpan(0, 32), -length));
                            data = sessionOnly ? Sessions.Read(fallback) : await cache.ReadAsync(fallback, token);
                        }
                        BinaryPrimitives.WriteInt32LittleEndian(result, data.Length);
                        await stream.WriteAsync(result, token);
                        if (data.Length != 0) await stream.WriteAsync(data, token);
                        lock (Counts)
                        {
                            var c = Counts[kind];
                            Counts[kind] = data.Length == 0
                                ? c with { Misses = c.Misses + 1 }
                                : c with { Hits = c.Hits + 1, Bytes = c.Bytes + data.Length - 12 -
                                    BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)) };
                        }
                    }
                    else
                    {
                        var data = new byte[length];
                        await stream.ReadExactlyAsync(data, token);
                        if (sessionOnly) Sessions.Store(key, data);
                        else cache.Store(key, data);
                        BinaryPrimitives.WriteInt32LittleEndian(result, 0);
                        await stream.WriteAsync(result, token);
                    }
                }
                finally { Transfers.Release(); }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or
            UnauthorizedAccessException or InvalidDataException or ObjectDisposedException) { }
        finally { Clients.Release(); }
    }
}
