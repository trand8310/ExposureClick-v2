using CefClient.Common;
using CefSharp;
using CefSharp.Handler;
using CefSharp.ResponseFilter;
using SharedCommunication;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CefClient.Handler;

// 一个实例只对应一个请求。未命中时保留 Chromium 的网络、代理、证书和重定向处理。
internal sealed class StaticResourceCache(SharedCacheClient cache, string topOrigin, string initiator,
    string url, CacheKind kind, CacheTypes required) : ResourceRequestHandler
{
    private sealed record Metadata(string Mime, string Charset, Dictionary<string, string[]> Headers, long? BrowserExpires);
    private byte[] key;
    private bool withCookie;
    private int jsMinutes;
    private volatile ResourceHandler hit;
    private Capture capture;
    private static readonly HashSet<string> ExcludedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Length", "Content-Encoding", "Transfer-Encoding", "Connection", "Keep-Alive",
        "Proxy-Authenticate", "Proxy-Authorization", "Trailer", "Upgrade", "Age", "Date", "Cache-Control",
        "Alt-Svc", "Strict-Transport-Security", "Report-To", "NEL"
    };

    internal static StaticResourceCache Create(IBrowser browser, IFrame frame, IRequest request, string initiator)
    {
        var cache = SharedCacheClient.Current;
        if (cache == null || !cache.Available || request == null || browser == null || frame == null ||
            request.ResourceType is not (ResourceType.Image or ResourceType.Stylesheet or ResourceType.FontResource or
                ResourceType.Script or ResourceType.Media or ResourceType.Favicon) ||
            request.Method != "GET" || (request.Flags & (UrlRequestFlags.SkipCache | UrlRequestFlags.DisableCache)) != 0)
            return null;

        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0) return null;
        var (kind, required) = request.ResourceType switch
        {
            ResourceType.Script => (CacheKind.Script, CacheTypes.Script),
            ResourceType.Stylesheet => (CacheKind.Style, CacheTypes.Style),
            ResourceType.FontResource => (CacheKind.Font, CacheTypes.Font),
            ResourceType.Media => (CacheKind.Media, CacheTypes.Video),
            _ => (CacheKind.Image, CacheTypes.Images | ImageFormat(uri))
        };
        if (!cache.Allows(required)) return null;
        using var main = browser.MainFrame;
        if (!Uri.TryCreate(main?.Url, UriKind.Absolute, out var top) || top.Scheme is not ("https" or "http"))
            return null;
        return new StaticResourceCache(cache, top.GetLeftPart(UriPartial.Authority), initiator, request.Url, kind, required);
    }

    private static CacheTypes ImageFormat(Uri uri) => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
    {
        ".gif" => CacheTypes.Gif,
        ".jpg" => CacheTypes.Jpg,
        ".jpeg" => CacheTypes.Jpeg,
        ".png" => CacheTypes.Png,
        ".bmp" => CacheTypes.Bmp,
        ".webp" => CacheTypes.Webp,
        _ => CacheTypes.OtherImage
    };

    protected override CefReturnValue OnBeforeResourceLoad(IWebBrowser control, IBrowser browser, IFrame frame,
        IRequest request, IRequestCallback callback)
    {
        // Create 时 CEF 尚未加载 Cookie。等 OnBeforeResourceLoad 再决定能否读写共享缓存。
        key = null;
        try
        {
            var headers = request.Headers;
            var cookies = headers.GetValues("Cookie");
            withCookie = cookies != null;
            if (withCookie && (cookies.Length != 1 || string.IsNullOrWhiteSpace(cookies[0]) || !cache.Allows(required, true)))
                return CefReturnValue.Continue;
            if (request.Url != url || headers["Authorization"] != null ||
                headers["Range"] != null || headers["Cache-Control"] != null || headers["Pragma"] != null ||
                headers.AllKeys.Any(h => h.StartsWith("If-", StringComparison.OrdinalIgnoreCase)))
                return CefReturnValue.Continue;

            // v1 可能含带 Cookie 的响应。更换命名空间，保留完整查询串，不记录凭据。
            var material = string.Join("\n", "v2", topOrigin, initiator, request.ResourceType,
                url, headers["Origin"], headers["Accept"], headers["Accept-Language"]);
            // 同一请求的读取和写入使用同一份设置，查询串继续参与完整 URL 的哈希。
            if (kind == CacheKind.Script &&
                Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant() is ".js" or ".mjs" or ".cjs")
                jsMinutes = cache.DefaultJsCacheMinutes;
            var resourceKey = SHA256.HashData(Encoding.UTF8.GetBytes(material));
            key = withCookie ? cache.PartitionByCookie(resourceKey, cookies[0]) : resourceKey;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("共享缓存请求检查失败: " + ex.Message);
            return CefReturnValue.Continue;
        }
        _ = Task.Run(async () =>
        {
            using (callback)
            {
                try
                {
                    var record = await cache.ExchangeAsync(key, kind, withCookie, jsMinutes: jsMinutes);
                    if (record != null) hit = Restore(record);
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("共享缓存读取失败: " + ex.Message); }
                finally
                {
                    try { if (!callback.IsDisposed) callback.Continue(true); }
                    catch (ObjectDisposedException) { }
                }
            }
        });
        return CefReturnValue.ContinueAsync;
    }

    protected override IResourceHandler GetResourceHandler(IWebBrowser control, IBrowser browser, IFrame frame,
        IRequest request) => key != null && request.Url == url && cache.Allows(required, withCookie) ? hit : null;

    private static ResourceHandler Restore(byte[] record)
    {
        if (record.Length < 13) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var remaining = BinaryPrimitives.ReadInt64LittleEndian(record) - now;
        int size = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8));
        if (remaining <= 0 || size is < 1 or > 32756 || 12 + size >= record.Length) return null;
        var meta = JsonSerializer.Deserialize<Metadata>(record.AsSpan(12, size));
        int offset = 12 + size;
        var body = new MemoryStream(record, offset, record.Length - offset, false);
        var resource = new ResourceHandler(meta.Mime, body, true, meta.Charset);
        resource.Headers.Clear();
        foreach (var header in meta.Headers)
            foreach (string value in header.Value) resource.Headers.Add(header.Key, value);
        // 给浏览器保留自己的有效期，尤其不能把 max-age=0 提升为共享缓存的时长。
        resource.Headers["Cache-Control"] = meta.BrowserExpires is long browserExpires
            ? $"s-maxage={remaining}, max-age={Math.Clamp(browserExpires - now, 0, remaining)}"
            : $"max-age={remaining}";
        return resource;
    }

    private long Expiry(NameValueCollection headers, string mime, out long? browserExpires)
    {
        browserExpires = null;
        if (headers["Set-Cookie"] != null || headers["Content-Range"] != null ||
            headers["Clear-Site-Data"] != null || headers["WWW-Authenticate"] != null ||
            headers["Pragma"]?.Contains("no-cache", StringComparison.OrdinalIgnoreCase) == true)
            return 0;
        if (headers["Vary"] is string vary && vary.Split(',').Any(h =>
            h.Trim().ToLowerInvariant() switch
            {
                "accept-encoding" or "accept-language" or "accept" or "origin" => false,
                "cookie" => !withCookie,
                _ => true
            })) return 0;

        CacheControlHeaderValue policy = null;
        if (headers["Cache-Control"] is string control &&
            (!CacheControlHeaderValue.TryParse(control, out policy) || policy.Private || policy.NoCache || policy.NoStore))
            return 0;

        var now = DateTimeOffset.UtcNow;
        var date = now;
        if (headers["Date"] is string timestamp && !DateTimeOffset.TryParse(timestamp, out date)) return 0;
        long age = 0;
        if (headers["Age"] is string raw && (!long.TryParse(raw, out age) || age < 0)) return 0;
        age = Math.Max(age, (long)(now - date).TotalSeconds);

        // RFC 9111 §3、§4.2.1。无凭据的静态资源可以只有 max-age，不要求同时写 public。
        long lifetime;
        long limit = 7 * 86400;
        // RFC 9111 §5.2.2.10。共享缓存优先使用 s-maxage，即使浏览器的 max-age 为 0。
        if (policy?.SharedMaxAge is TimeSpan shared)
        {
            lifetime = (long)shared.TotalSeconds;
            long browserLifetime = (long)(policy.MaxAge?.TotalSeconds ?? 0);
            browserExpires = now.ToUnixTimeSeconds() + Math.Max(0, browserLifetime - age);
        }
        else if (policy?.MaxAge is TimeSpan duration)
            lifetime = (long)duration.TotalSeconds;
        else if (headers["Expires"] is string absolute)
        {
            if (!DateTimeOffset.TryParse(absolute, out var expires)) return 0;
            lifetime = (long)(expires - date).TotalSeconds;
        }
        else if (kind == CacheKind.Script)
        {
            if (jsMinutes == 0 || mime.ToLowerInvariant() is not ("text/javascript" or "application/javascript" or
                "application/x-javascript" or "text/ecmascript" or "application/ecmascript")) return 0;
            lifetime = jsMinutes * 60L;
            browserExpires = 0; // 仅在共享缓存内复用，不给浏览器额外的有效期。
            key = CacheProtocol.JsFallbackKey(key, jsMinutes);
        }
        else
        {
            // 未声明有效期时只对带校验信息的公开静态图片估算，避免复用接口或带参数的图片。
            if (withCookie || kind != CacheKind.Image || !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                url.Contains('?') || headers["Access-Control-Allow-Origin"] != "*" ||
                !EntityTagHeaderValue.TryParse(headers["ETag"], out var tag) || tag.IsWeak || tag.Tag == "*" ||
                !DateTimeOffset.TryParse(headers["Last-Modified"], out var modified) || modified >= date)
                return 0;
            // CDN 的 TTL 仅作为图片的估算依据，不覆盖标准有效期，扣除 Age 后最多再留 10 分钟。
            if (headers["X-CCDN-CacheTTL"] is string ttl)
            {
                if (!int.TryParse(ttl, out int seconds) || seconds <= 0) return 0;
                lifetime = seconds;
            }
            else lifetime = (long)((date - modified).TotalSeconds * 0.1);
            limit = 600;
        }
        return lifetime > age ? now.ToUnixTimeSeconds() + Math.Min(limit, lifetime - age) : 0;
    }

    protected override IResponseFilter GetResourceResponseFilter(IWebBrowser control, IBrowser browser, IFrame frame,
        IRequest request, IResponse response)
    {
        if (key == null || hit != null || capture != null || request.Url != url || response.StatusCode != 200 || !cache.Allows(required, withCookie) ||
            (kind == CacheKind.Media && response.MimeType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) != true) ||
            string.IsNullOrWhiteSpace(response.MimeType) || response.MimeType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            return null;
        var headers = response.Headers;
        long expires = Expiry(headers, response.MimeType, out var browserExpires);
        if (expires == 0 || (long.TryParse(headers["Content-Length"], out var size) && size > CacheProtocol.MaxBody))
            return null;
        var kept = headers.AllKeys.Where(h => !string.IsNullOrEmpty(h) && !ExcludedHeaders.Contains(h))
            .ToDictionary(h => h, h => headers.GetValues(h));
        var metadata = JsonSerializer.SerializeToUtf8Bytes(new Metadata(response.MimeType, response.Charset, kept, browserExpires));
        if (metadata.Length > 32756) return null;
        capture = new Capture(expires, metadata);
        return new StreamResponseFilter(capture);
    }

    protected override void OnResourceLoadComplete(IWebBrowser control, IBrowser browser, IFrame frame,
        IRequest request, IResponse response, UrlRequestStatus status, long receivedContentLength)
    {
        var buffer = capture;
        capture = null;
        if (buffer == null) return;
        if (status != UrlRequestStatus.Success || request.Url != url || !buffer.HasBody || !cache.Allows(required, withCookie))
        {
            buffer.Dispose();
            return;
        }
        _ = Task.Run(async () =>
        {
            using (buffer)
                await cache.ExchangeAsync(key, kind, withCookie, buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
        });
    }

    // 只截取已解压的完整响应。超额时丢弃副本，原响应仍由 StreamResponseFilter 传给浏览器。
    private sealed class Capture : MemoryStream
    {
        private static long allocated;
        private const int Budget = 32 * 1024 * 1024;
        private readonly int start;
        private int reserved;
        private bool dropped;
        internal bool HasBody => !dropped && Length > start;

        internal Capture(long expiry, byte[] metadata)
        {
            Span<byte> header = stackalloc byte[12];
            BinaryPrimitives.WriteInt64LittleEndian(header, expiry);
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], metadata.Length);
            Write(header);
            Write(metadata);
            start = (int)Length;
        }

        public override void Write(byte[] data, int offset, int count) => Write(data.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> data)
        {
            if (dropped) return;
            var total = Interlocked.Add(ref allocated, data.Length);
            if (Length + data.Length > start + CacheProtocol.MaxBody || total > Budget)
            {
                Interlocked.Add(ref allocated, -data.Length);
                dropped = true;
                SetLength(0);
                Capacity = 0;
                Interlocked.Add(ref allocated, -Interlocked.Exchange(ref reserved, 0));
                return;
            }
            reserved += data.Length;
            var offset = (int)Length;
            SetLength(offset + data.Length);
            data.CopyTo(GetBuffer().AsSpan(offset));
            Position = Length;
        }

        protected override void Dispose(bool disposing)
        {
            Interlocked.Add(ref allocated, -Interlocked.Exchange(ref reserved, 0));
            base.Dispose(disposing);
        }
    }
}
