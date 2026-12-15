using SharedCommunication;

namespace CacheService;

// 目录只由持有目录锁的缓存进程写入。按最近访问顺序淘汰，文件名只有请求摘要。
internal sealed class DiskCache
{
    private const long Budget = 1024L * 1024 * 1024;
    private const int MaxEntries = 50000;
    private readonly string directory;
    private readonly Lock gate = new();
    private readonly LinkedList<string> order = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, long Size)> index = new();
    private long used;

    internal DiskCache(string directory)
    {
        this.directory = Directory.CreateDirectory(directory).FullName;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles().OrderBy(f => f.LastWriteTimeUtc))
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var key = Path.GetFileNameWithoutExtension(file.Name);
            if (key.Length != 64 || !key.All(char.IsAsciiHexDigit)) continue;
            if (file.Extension == ".tmp") { file.Delete(); continue; }
            if (file.Extension != ".cache") continue;
            if (file.Length is < 13 or > CacheProtocol.MaxRecord || file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7))
            { file.Delete(); continue; }
            Add(key, file.Length);
        }
    }

    internal (int Files, long Used) Usage()
    {
        lock (gate) return (index.Count, used);
    }

    private string PathFor(string key) => Path.Combine(directory, key + ".cache");

    private void Forget(string key)
    {
        if (!index.Remove(key, out var entry)) return;
        used -= entry.Size;
        order.Remove(entry.Node);
    }

    private void Add(string key, long size)
    {
        Forget(key);
        index[key] = (order.AddLast(key), size);
        used += size;
        while (used > Budget || index.Count > MaxEntries)
        {
            var oldest = order.First.Value;
            File.Delete(PathFor(oldest));
            Forget(oldest);
        }
    }

    internal async Task<byte[]> ReadAsync(string key, CancellationToken token)
    {
        LinkedListNode<string> node;
        lock (gate)
        {
            if (!index.TryGetValue(key, out var entry)) return [];
            node = entry.Node;
            order.Remove(node);
            order.AddLast(node);
        }
        var path = PathFor(key);
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            long length = file.Length;
            if (length is >= 13 and <= CacheProtocol.MaxRecord)
            {
                var data = new byte[(int)length];
                await file.ReadExactlyAsync(data, token);
                if (MemoryCache.IsValid(data)) return data;
            }
        }
        catch (FileNotFoundException) { } // 并发淘汰或文件已清理。
        lock (gate)
        {
            if (node.List == order) { Forget(key); File.Delete(path); }
        }
        return [];
    }

    internal async Task StoreAsync(string key, byte[] data, CancellationToken token)
    {
        if (!MemoryCache.IsValid(data))
        {
            // 同键的新版本在等待落盘时到期，旧版本也不能再复用。
            lock (gate)
            {
                if (index.ContainsKey(key)) { Forget(key); File.Delete(PathFor(key)); }
            }
            return;
        }
        var temp = Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, data, token);
            lock (gate)
            {
                File.Move(temp, PathFor(key), true);
                Add(key, data.Length);
            }
        }
        finally { File.Delete(temp); }
    }
}
