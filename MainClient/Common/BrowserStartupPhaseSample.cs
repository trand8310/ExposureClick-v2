using System;
using System.Diagnostics;
using MainClient.Models;
using SharedCommunication;

namespace MainClient.Common
{
    internal sealed class BrowserStartupPhaseSample
    {
        // 页槽等待、启动槽等待、主进程派发、消息送达、Cef UI 排队、宿主创建、浏览器控件创建、挂载显示、初始加载、READY 回传。
        public const int PhaseCount = 18;
        public readonly double?[] Milliseconds = new double?[PhaseCount];
        public static BrowserStartupPhaseSample Create(StartupMeasurement main, BrowserStartupTiming timing, long parentReceivedTicks)
        {
            var sample = new BrowserStartupPhaseSample();
            sample.Milliseconds[0] = Valid(main.PageSlotWaitMilliseconds);
            sample.Milliseconds[1] = Valid(main.StartupGateWaitMilliseconds);
            if (timing == null || timing.ClockFrequency != Stopwatch.Frequency) return sample;
            sample.Milliseconds[2] = Delta(main.StartedTicks, timing.ParentSentTicks, timing.ClockFrequency);
            sample.Milliseconds[3] = Delta(timing.ParentSentTicks, timing.CefReceivedTicks, timing.ClockFrequency);
            sample.Milliseconds[4] = Delta(timing.CefReceivedTicks, timing.CefUiStartTicks, timing.ClockFrequency);
            sample.Milliseconds[5] = Delta(timing.CefUiStartTicks, timing.HostCreatedTicks, timing.ClockFrequency);
            sample.Milliseconds[6] = Delta(timing.HostCreatedTicks, timing.BrowserCreatedTicks, timing.ClockFrequency);
            sample.Milliseconds[7] = Delta(timing.BrowserCreatedTicks, timing.HostShownTicks, timing.ClockFrequency);
            sample.Milliseconds[8] = Delta(timing.HostShownTicks, timing.BrowserReadyTicks, timing.ClockFrequency);
            sample.Milliseconds[9] = Delta(timing.BrowserReadyTicks, parentReceivedTicks, timing.ClockFrequency);
            sample.Milliseconds[10] = Delta(timing.HostShownTicks, timing.WorkerStartedTicks, timing.ClockFrequency);
            sample.Milliseconds[11] = Delta(timing.WorkerStartedTicks, timing.HandlersReadyTicks, timing.ClockFrequency);
            sample.Milliseconds[12] = Delta(timing.HandlersReadyTicks, timing.BrowserReadyTicks, timing.ClockFrequency);
            sample.Milliseconds[13] = Delta(timing.AttachStartedTicks, timing.AttachFinishedTicks, timing.ClockFrequency);
            sample.Milliseconds[14] = Delta(timing.ShowStartedTicks, timing.HostShownTicks, timing.ClockFrequency);
            // CEF 初始化事件可能早于 Show 返回；该阶段从控件创建完成开始，允许与挂载、显示阶段重叠。
            sample.Milliseconds[15] = Delta(timing.BrowserCreatedTicks, timing.BrowserInitializedTicks, timing.ClockFrequency);
            sample.Milliseconds[16] = Delta(timing.BrowserInitializedTicks, timing.BrowserReadyTicks, timing.ClockFrequency);
            sample.Milliseconds[17] = Delta(timing.BrowserCreatedTicks, timing.AttachStartedTicks, timing.ClockFrequency);
            return sample;
        }
        private static double? Delta(long start, long end, long frequency)
        {
            if (start <= 0 || end < start || frequency <= 0) return null;
            return Valid((end - start) * 1000d / frequency);
        }
        private static double? Valid(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 86400000 ? (double?)null : value;
        }
    }
}
