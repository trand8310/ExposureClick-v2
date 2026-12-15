using MainClient.Common;
using MainClient.Services;
using System.Collections.Generic;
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
        public List<string> Queries { get; } = new();
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Queries.Add(request.RequestUri.Query);
            return Reply(token);
        }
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
        int calls = 0;
        stub.Reply = _ =>
        {
            calls++;
            return Response("""
                {"data":[
                    {"ua":"phone","name":"MatePad Pro","sw":1200,"sh":1920},
                    {"ua":"phone","name":"Galaxy Z fLiP"},
                    {"ua":"phone","name":"Pixel FOLD"},
                    {"ua":"phone","name":"Pocket 2"},
                    {"ua":"phone","name":"平板"},
                    {"ua":"phone","name":"phone","sw":"2400","sh":"1080"},
                    {"ua":"phone","model":"SM-F9460"},
                    {"ua":"phone","isFoldable":true},
                    {"ua":"Android","name":"Coolpad","sw":1080,"sh":2400},
                    {"ua":"Android Tablet"},
                    {"ua":"Android","name":"second","sw":"390","sh":"844"}
                ]}
                """);
        };
        var first = await helper.FetchDeviceAsync(OSType.ANDROID, null, default);
        var next = await helper.FetchDeviceAsync(OSType.ANDROID, null, default);
        if (calls != 1 || (string)first.Device?["name"] != "Coolpad" || (string)next.Device?["name"] != "second")
            throw new Exception("Excluded phone records were used, cached or caused an unnecessary network request");

        calls = 0;
        stub.Reply = _ => ++calls == 1
            ? Response("""{"data":[{"ua":"iPhone","name":"iPad mini"},{"ua":"iPad"},{"ua":"iPhone","sw":844,"sh":390}]}""")
            : Response("""{"data":[{"ua":"iPhone","name":"iPhone 15","sw":390,"sh":844}]}""");
        var ios = await helper.FetchDeviceAsync(OSType.IOS, null, default);
        if (calls != 2 || (string)ios.Device?["name"] != "iPhone 15") throw new Exception("iOS refill failed");

        calls = 0;
        stub.Reply = _ =>
        {
            calls++;
            return Response("""{"data":[{"ua":"test","name":"Fold","sw":1920,"sh":1080}]}""");
        };
        await ExpectError("连续 3 批");
        if (calls != 3) throw new Exception("Mobile device retries were not bounded");
        var windows = await helper.FetchDeviceAsync(OSType.WINDOWS, null, default);
        if (windows.Device == null) throw new Exception("Mobile filters applied to Windows");

        stub.Queries.Clear();
        stub.Reply = _ => stub.Queries.Count == 1
            ? Response("""{"data":[{"ua":"Android","name":"X Fold"}]}""")
            : Response("""{"data":[{"ua":"Android Mobile","name":"phone"}]}""");
        var brand = await helper.FetchDeviceAsync(OSType.ANDROID, "vivo:100", default);
        if (brand.Device == null || stub.Queries.Count != 2 || stub.Queries[0] != stub.Queries[1] ||
            !stub.Queries[0].Contains("brand=vivo"))
            throw new Exception("Android refill did not retain the current brand");

        var local = new Dictionary<int, List<string>>
        {
            [1] = ["Android Fold", "Android Mobile"],
            [3] = ["iPad"],
            [4] = ["iPhone"]
        };
        var phone = TaskRuntime.GetLocalDeviceForUv(helper, local, 1, false, default);
        var iphone = TaskRuntime.GetLocalDeviceForUv(helper, local, 3, true, default);
        if ((string)phone.Device?["ua"] != "Android Mobile" || (string)iphone.Device?["ua"] != "iPhone" ||
            iphone.Os != OSType.IOS || MobileDeviceFilter.RejectionReason(OSType.ANDROID,
                new Newtonsoft.Json.Linq.JObject { ["sw"] = 500, ["sh"] = 500 }) != null)
            throw new Exception("Local device replacement or strict width comparison failed");
        Console.WriteLine("Device API failures, cancellation, phone filters, batch refill, bounded retry, Windows and local devices passed.");
    }
}
