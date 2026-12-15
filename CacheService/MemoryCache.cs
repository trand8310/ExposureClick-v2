using System.Buffers.Binary;
using SharedCommunication;

namespace CacheService;

// 每个实例有独立的索引和容量。带 Cookie 的响应专用一个实例，不参与磁盘读写。
internal sealed class MemoryCache(int budget)
{
    private const int MaxEntries = 4096;
    private readonly Lock gate = new();
    private readonly LinkedList<string> order = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, byte[] Data)> entries = new();
    private int used;
    internal int Used { get { lock (gate) return used; } }

    internal byte[] Read(string key)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(key, out var entry)) return [];
            if (BinaryPrimitives.ReadInt64LittleEndian(entry.Data) <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                Remove(key);
                return [];
            }
            order.Remove(entry.Node);
            order.AddLast(entry.Node);
            return entry.Data;
        }
    }

    internal static bool IsValid(byte[] data)
    {
        if (data.Length is < 13 or > CacheProtocol.MaxRecord) return false;
        int metadata = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        long expires = BinaryPrimitives.ReadInt64LittleEndian(data);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return metadata is >= 1 and <= 32756 && metadata + 12 < data.Length &&
            expires > now && expires <= now + 7 * 86400;
    }

    internal void Store(string key, byte[] data)
    {
        if (!IsValid(data)) return;
        lock (gate)
        {
            Remove(key);
            entries[key] = (order.AddLast(key), data);
            used += data.Length;
            while (used > budget || entries.Count > MaxEntries) Remove(order.First.Value);
        }
    }

    internal void Invalidate(string key)
    {
        lock (gate) Remove(key);
    }

    private void Remove(string key)
    {
        if (!entries.Remove(key, out var entry)) return;
        order.Remove(entry.Node);
        used -= entry.Data.Length;
    }
}
