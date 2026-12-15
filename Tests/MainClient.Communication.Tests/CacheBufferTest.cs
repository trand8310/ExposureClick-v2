using CacheService;
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

internal static class CacheBufferTest
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static string Key(int n) => n.ToString("X64");

    private static byte[] Record(int id, int size = 1024, int seconds = 300)
    {
        var bytes = new byte[size];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + seconds);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 2);
        "{}"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), id);
        return bytes;
    }

    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("cache-buffer-");
        try
        {
            var disk = new DiskCache(root.FullName);
            var newer = Record(2);
            await using (var cache = new BufferedCache(disk, budget: 1024, intervalMs: 60000))
            {
                cache.Store(Key(1), Record(1));
                cache.Store(Key(1), newer);
                cache.Store(Key(2), Record(3));
                cache.Store(Key(3), Record(4, seconds: -1));
                cache.Store(Key(4), new byte[25]);
                Check(ReferenceEquals(await cache.ReadAsync(Key(1), default), newer), "pending value not immediately available");
                Check((await cache.ReadAsync(Key(2), default)).Length == 1024, "overflow should remain in RAM");
                Check(cache.Stats() is { Pending: 1, Skipped: 1, Bytes: 2048, MemoryHits: 2 } &&
                    disk.Usage().Files == 0, "coalescing, validation, budget or deferred write");
            }
            Check(disk.Usage().Files == 1, "close must flush without waiting for the next tick");
            await using (var cache = new BufferedCache(new DiskCache(root.FullName)))
            {
                var first = await cache.ReadAsync(Key(1), default);
                var second = await cache.ReadAsync(Key(1), default);
                Check(first.SequenceEqual(newer) && ReferenceEquals(first, second) &&
                    cache.Stats() is { DiskHits: 1, MemoryHits: 1 }, "restart and promotion from disk");

                // 让一个目标路径不可写，验证单项失败不会停止后续后台写入。
                root.CreateSubdirectory(Key(10) + ".cache");
                cache.Store(Key(10), Record(10));
                cache.Store(Key(11), Record(11, seconds: 1));
                var watch = Stopwatch.StartNew();
                while (cache.Stats().Pending != 0 && watch.ElapsedMilliseconds < 5000) await Task.Delay(10);
                Check(cache.Stats() is { Failures: 1, Pending: 0 } && (await cache.ReadAsync(Key(10), default)).Length > 0,
                    "failed write should keep memory usable");
                await Task.Delay(1050);
                Check((await cache.ReadAsync(Key(11), default)).Length == 0, "expired memory entry survived");

                var records = Enumerable.Range(100, 256).Select(n => Record(n, 65536)).ToArray();
                watch.Restart();
                await Parallel.ForEachAsync(Enumerable.Range(0, records.Length), async (i, token) =>
                {
                    cache.Store(Key(i + 100), records[i]);
                    Check(ReferenceEquals(await cache.ReadAsync(Key(i + 100), token), records[i]), "concurrent read after store");
                });
                Console.WriteLine($"256 x 64 KiB stores and immediate reads: {watch.ElapsedMilliseconds} ms.");
                watch.Restart();
                while (cache.Stats().Pending != 0 && watch.ElapsedMilliseconds < 10000) await Task.Delay(20);
                Check(cache.Stats() is { Pending: 0, Failures: 1, Skipped: 0 } &&
                    root.GetFiles("*.cache").Length == 257, "background queue did not drain");
                Console.WriteLine($"Background drain: {watch.ElapsedMilliseconds} ms.");
            }
            await using (var cache = new BufferedCache(new DiskCache(root.FullName), intervalMs: 60000))
            {
                Check((await cache.ReadAsync(Key(1), default)).Length > 0, "missing original");
                cache.Store(Key(1), Record(12, seconds: 1));
                await Task.Delay(1050);
                Check((await cache.ReadAsync(Key(1), default)).Length == 0, "expired pending entry exposed older data");
            }
            Check(!File.Exists(Path.Combine(root.FullName, Key(1) + ".cache")), "stale file survived shutdown");
            // 跨键复用只读测试数组，按记录长度验证两个容量边界，无需实际分配 768 MiB。
            await using (var cache = new BufferedCache(disk, intervalMs: 60000))
            {
                const int mib = 1024 * 1024;
                var block = Record(42, 8 * mib);
                for (int i = 0; i < 32; i++) cache.Store(Key(1000 + i), block);
                Check(cache.Stats() is { Pending: 32, Skipped: 0, Bytes: 256 * mib }, "256 MiB pending limit");
                for (int i = 0; i < 65; i++) cache.Store(Key(2000 + i), block);
                Check(cache.Stats() is { Pending: 32, Skipped: 65, Bytes: 768 * mib } &&
                    (await cache.ReadAsync(Key(2000), default)).Length == 0 &&
                    ReferenceEquals(await cache.ReadAsync(Key(2001), default), block), "512 MiB hot LRU limit");
                // 刷盘前用小记录替换待写项。
                for (int i = 0; i < 32; i++) cache.Store(Key(1000 + i), Record(i));
            }
            Check(root.GetFiles("*.tmp").Length == 0, "temporary files leaked");
            Console.WriteLine("Memory-first writes, bounded queue, shutdown, restart, expiry, failure and concurrent reads passed.");
        }
        finally { root.Delete(recursive: true); }
    }
}
