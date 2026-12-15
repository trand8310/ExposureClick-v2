using SharedCommunication;

namespace CacheService;

// 公开资源由待写队列和已落盘的热缓存共同提供。数组发布后只读，队列只存键，不复制正文。
internal sealed class BufferedCache : IAsyncDisposable
{
    private const int MaxPending = 4096;
    private const int BatchBytes = 4 * 1024 * 1024;
    private readonly Lock gate = new();
    private readonly MemoryCache hot = new(512 * 1024 * 1024);
    private readonly Dictionary<string, byte[]> pending = new();
    private readonly Queue<string> queue = new();
    private readonly DiskCache disk;
    private readonly int budget;
    private readonly PeriodicTimer timer;
    private readonly Task writer;
    private bool closing;
    private int pendingBytes;
    private long memoryHits, diskHits, skipped, failures;

    internal BufferedCache(DiskCache disk, int budget = 256 * 1024 * 1024, int intervalMs = 100)
    {
        this.disk = disk;
        this.budget = budget;
        timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
        writer = WriteLoopAsync();
    }

    internal CacheBufferStats Stats()
    {
        lock (gate) return new(hot.Used + pendingBytes, pending.Count, memoryHits, diskHits, skipped, failures);
    }

    internal void Store(string key, byte[] data)
    {
        if (!MemoryCache.IsValid(data)) return;
        lock (gate)
        {
            if (closing) return;
            pending.TryGetValue(key, out var old);
            int nextBytes = pendingBytes + data.Length - (old?.Length ?? 0);
            if (nextBytes > budget || (old == null && pending.Count >= MaxPending))
            {
                // 磁盘跟不上时不阻塞浏览器，也不能无界积压。新键仍可在内存中复用。
                if (old == null) hot.Store(key, data);
                skipped++;
                return;
            }
            if (old == null)
            {
                hot.Invalidate(key);
                queue.Enqueue(key);
            }
            pending[key] = data;
            pendingBytes = nextBytes;
        }
    }

    private bool TryReadMemory(string key, out byte[] data)
    {
        if (pending.TryGetValue(key, out data))
        {
            // 已过期的新版本也要遮住旧文件，等待写入线程清理。
            if (!MemoryCache.IsValid(data)) { data = []; return true; }
        }
        else
        {
            data = hot.Read(key);
            if (data.Length == 0) return false;
        }
        memoryHits++;
        return true;
    }

    internal async ValueTask<byte[]> ReadAsync(string key, CancellationToken token)
    {
        lock (gate)
        {
            if (TryReadMemory(key, out var cached)) return cached;
        }
        var data = await disk.ReadAsync(key, token);
        lock (gate)
        {
            // 在磁盘读取期间可能收到更新的同键响应，不能让旧文件覆盖新值。
            if (TryReadMemory(key, out var cached)) return cached;
            if (data.Length != 0)
            {
                hot.Store(key, data);
                diskHits++;
            }
            return data;
        }
    }

    private async Task WriteLoopAsync()
    {
        while (await timer.WaitForNextTickAsync())
        {
            int bytes = 0;
            for (int i = 0; i < 32 && bytes < BatchBytes; i++)
            {
                var size = await WriteNextAsync();
                if (size == 0) break;
                bytes += size;
            }
        }
        // 正常退出时不再等待批次间隔，持有目录锁直到队列清空。
        while (await WriteNextAsync() != 0) { }
    }

    private async ValueTask<int> WriteNextAsync()
    {
        string key;
        byte[] data;
        lock (gate)
        {
            if (!queue.TryPeek(out key)) return 0;
            data = pending[key];
        }
        try
        {
            await disk.StoreAsync(key, data, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 单个文件写入失败时仍提供内存命中，后续文件继续处理。
            lock (gate) failures++;
        }
        lock (gate)
        {
            queue.Dequeue();
            if (ReferenceEquals(pending[key], data))
            {
                pending.Remove(key);
                pendingBytes -= data.Length;
                hot.Store(key, data);
            }
            else queue.Enqueue(key); // 本次 I/O 期间到达了新版本。
        }
        return data.Length;
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate) closing = true;
        timer.Dispose();
        await writer;
    }
}
