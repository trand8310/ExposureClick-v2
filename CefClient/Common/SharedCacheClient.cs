using SharedCommunication;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CefClient.Common;

// 与浏览器代理完全独立，主程序通过子进程环境传递回环地址和一次性密钥。
internal sealed class SharedCacheClient(int port, byte[] secret, MemoryMappedViewAccessor filters)
{
    private readonly ConcurrentStack<(TcpClient Client, long Returned)> pool = new();
    private readonly SemaphoreSlim slots = new(12);
    private readonly byte[] cookieKey = HMACSHA256.HashData(secret, "EC/cache/cookie/v1"u8);
    private long retryAt;
    internal static SharedCacheClient Current { get; private set; }

    internal static void Initialize()
    {
        var portText = Environment.GetEnvironmentVariable(CacheProtocol.PortVariable);
        var key = Environment.GetEnvironmentVariable(CacheProtocol.SecretVariable);
        Environment.SetEnvironmentVariable(CacheProtocol.PortVariable, null);
        Environment.SetEnvironmentVariable(CacheProtocol.SecretVariable, null);
        if (int.TryParse(portText, out var value) && value is > 0 and <= 65535 && key?.Length == 64)
        {
            try
            {
                using var map = MemoryMappedFile.OpenExisting(CacheProtocol.FilterName(key), MemoryMappedFileRights.Read);
                Current = new SharedCacheClient(value, Convert.FromHexString(key),
                    map.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read));
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException) { }
        }
    }

    internal int DefaultJsCacheMinutes => filters.ReadInt32(0) >>> CacheProtocol.JsMinutesShift;

    internal bool Allows(CacheTypes types, bool withCookie = false)
    {
        int required = (int)types | (withCookie ? CacheProtocol.SameCookieOption : 0);
        return (filters.ReadInt32(0) & required) == required;
    }

    // 同一服务的工作者共享密钥。对完整 Cookie 请求头按原样分区，不排序、不截断。
    internal byte[] PartitionByCookie(byte[] resourceKey, string cookie)
    {
        var bytes = Encoding.UTF8.GetBytes(cookie);
        try
        {
            using var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, cookieKey);
            hash.AppendData(resourceKey);
            hash.AppendData(bytes);
            return hash.GetHashAndReset();
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal bool Available => Environment.TickCount64 >= Volatile.Read(ref retryAt);

    internal async Task<byte[]> ExchangeAsync(byte[] key, CacheKind kind, bool withCookie, ReadOnlyMemory<byte> data = default,
        int jsMinutes = 0)
    {
        if (!Available) return null;
        using var timeout = new CancellationTokenSource(data.IsEmpty ? 750 : 3000);
        var token = timeout.Token;
        if (!await slots.WaitAsync(150)) return null;
        TcpClient client = null;
        try
        {
            while (pool.TryPop(out var idle))
            {
                if (Environment.TickCount64 - idle.Returned < 90000) { client = idle.Client; break; }
                idle.Client.Dispose();
            }
            bool fresh = client == null;
            if (fresh)
            {
                client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                await client.ConnectAsync(IPAddress.Loopback, port, token);
            }
            var stream = client.GetStream();
            if (fresh) await CacheProtocol.AuthenticateAsync(stream, secret, false, token);

            var header = new byte[CacheProtocol.HeaderLength];
            header[36] = (byte)kind;
            if (withCookie) header[36] |= CacheProtocol.SessionOnly;
            key.CopyTo(header, 0);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), data.IsEmpty ? -jsMinutes : data.Length);
            await stream.WriteAsync(header, token);
            if (!data.IsEmpty) await stream.WriteAsync(data, token);
            await stream.ReadExactlyAsync(header.AsMemory(0, 4), token);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is < 0 or > CacheProtocol.MaxRecord) throw new InvalidDataException();
            var bytes = length == 0 ? null : new byte[length];
            if (bytes != null) await stream.ReadExactlyAsync(bytes, token);
            pool.Push((client, Environment.TickCount64));
            client = null;
            return bytes;
        }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException or
            OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // 服务停止或异常时短暂旁路，不让每个资源都等待连接超时。
            Volatile.Write(ref retryAt, Environment.TickCount64 + 3000);
            return null;
        }
        finally
        {
            client?.Dispose();
            slots.Release();
        }
    }
}
