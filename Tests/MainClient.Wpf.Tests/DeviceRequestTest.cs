using MainClient.Common;
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class DeviceRequestTest
{
    // 全部请求由内存中的处理器应答，避免读取真实设备和任务。
    private sealed class Stub : HttpMessageHandler, IHttpClientFactory
    {
        public Func<CancellationToken, Task<HttpResponseMessage>> Reply;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Reply(token);
    }

    public static async Task VerifyAsync()
    {
        using var stub = new Stub();
        var settings = new AppSetting { DevApiUrl = "https://example.invalid/dev" };
        var helper = new DevHelper(settings, stub);
        static Task<HttpResponseMessage> Response(string body, HttpStatusCode code = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });

        async Task ExpectError(string reason)
        {
            var (device, error) = await helper.FetchDeviceAsync(OSType.ANDROID, null, CancellationToken.None);
            if (device != null || error?.Contains(reason) != true)
                throw new Exception($"Expected device error {reason}, got {error}");
        }

        stub.Reply = _ => Response("", HttpStatusCode.BadGateway);
        await ExpectError("HTTP 502");
        foreach (var (body, reason) in new[] {
            ("", "空内容"), ("<html>", "JSON"), ("{}", "data"),
            ("""{"data":[]}""", "列表为空"), ("""{"data":[null]}""", "记录格式"),
            ("""{"data":[{"ua":" "}]}""", "有效UA") })
        {
            stub.Reply = _ => Response(body);
            await ExpectError(reason);
        }
        stub.Reply = _ => throw new HttpRequestException("test");
        await ExpectError("请求失败");
        stub.Reply = _ => throw new TaskCanceledException();
        await ExpectError("请求超时");

        using var stop = new CancellationTokenSource();
        stub.Reply = async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new Exception("request not canceled");
        };
        var pending = helper.FetchDeviceAsync(OSType.ANDROID, null, stop.Token);
        stop.Cancel();
        try
        {
            await pending.WaitAsync(TimeSpan.FromSeconds(2));
            throw new Exception("Stop was mistaken for a device error");
        }
        catch (OperationCanceledException) when (pending.IsCanceled) { }

        // 中断请求后，设备池和请求锁均应可以重新使用。
        stub.Reply = _ => Response("""{"data":[{"ua":"local-test"}]}""");
        foreach (var os in new[] { OSType.ANDROID, OSType.IOS, OSType.WINDOWS })
        {
            var (device, error) = await helper.FetchDeviceAsync(os, null, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2));
            if (error != null || (string)device?["ua"] != "local-test")
                throw new Exception($"Device response failed after cancellation for {os}");
        }
        Console.WriteLine("Device HTTP 502, invalid responses, timeouts, cancellation and recovery passed.");
    }
}
