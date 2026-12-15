using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SharedCommunication;

// 仅用于本机进程间通信。连接建立时双方使用本次主程序生成的密钥验证对方。
// 每次请求为 32 字节摘要、4 字节小端长度和 1 字节资源类型，0 表示普通查询，正数表示随后写入的字节数。
// JS 查询可用负数指定允许的默认缓存分钟数，服务先查正常键，未命中再查对应时长的备用键。
internal static class CacheProtocol
{
    internal static string FilterName(string secret) => @"Local\EC-Cache-" + secret[..24];
    internal const int HeaderLength = 37;
    // 共享设置位独立于 CacheTypes.All，旧配置的“全选”不能开启 Cookie 复用。
    internal const int SameCookieOption = 1 << 16;
    // 位 17–30 同步无明确有效期的 JS 缓存分钟数。0 为关闭。
    internal const int JsMinutesShift = 17;
    internal const int DefaultJsMinutes = 5;
    internal const int MaxJsMinutes = 7 * 24 * 60;

    internal static byte[] JsFallbackKey(ReadOnlySpan<byte> key, int minutes)
    {
        Span<byte> input = stackalloc byte[36];
        key.CopyTo(input);
        BinaryPrimitives.WriteInt32LittleEndian(input[32..], minutes);
        return SHA256.HashData(input);
    }

    // 请求类型字节的最高位指定仅使用服务内存，其他位为 CacheKind。
    internal const byte SessionOnly = 0x80;
    internal const string PortVariable = "EC_CACHE_PORT";
    internal const string SecretVariable = "EC_CACHE_SECRET";
    internal const int MaxBody = 8 * 1024 * 1024;
    internal const int MaxRecord = MaxBody + 32768;
    internal const string ReadyPrefix = "READY ";

    internal static async Task AuthenticateAsync(Stream stream, byte[] secret, bool server, CancellationToken token)
    {
        var mine = RandomNumberGenerator.GetBytes(32);
        var peer = new byte[32];
        await stream.WriteAsync(mine, token);
        await stream.ReadExactlyAsync(peer, token);
        // 区分两端的证明，禁止反射或复用其他连接的握手数据。
        byte[] Proof(bool fromServer) => HMACSHA256.HashData(secret, (ReadOnlySpan<byte>)[
            (byte)(fromServer ? 1 : 0), .. (server ? mine : peer), .. (server ? peer : mine)]);
        await stream.WriteAsync(Proof(server), token);
        var proof = new byte[32];
        await stream.ReadExactlyAsync(proof, token);
        if (!CryptographicOperations.FixedTimeEquals(proof, Proof(!server)))
            throw new InvalidDataException("缓存连接身份验证失败");
    }
}

internal enum CacheKind : byte { Image, Script, Style, Font, Media }
internal sealed record CacheCounts(long Hits, long Misses, long Bytes);
internal sealed record CacheBufferStats(long Bytes, int Pending, long MemoryHits, long DiskHits, long Skipped, long Failures);
internal sealed record CacheReport(CacheCounts[] Types, int Files, long Used, long SessionBytes = 0,
    CacheBufferStats Buffer = null);

// 总开关与图片子项分开保存，重新打开图片时保留之前的格式选择。
[Flags]
public enum CacheTypes
{
    Images = 1, Script = 2, Style = 4, Font = 8, Video = 16,
    Gif = 32, Jpg = 64, Jpeg = 128, Png = 256, Bmp = 512, Webp = 1024, OtherImage = 2048,
    All = Images | Script | Style | Font | Video | Gif | Jpg | Jpeg | Png | Bmp | Webp | OtherImage
}
