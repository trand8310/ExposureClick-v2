namespace SharedCommunication
{
    // 所有时间戳均来自本机 Stopwatch；未提供或频率不匹配时不计算跨进程耗时。
    internal sealed class BrowserStartupTiming
    {
        public long ClockFrequency { get; set; }
        public long ParentSentTicks { get; set; }
        public long CefReceivedTicks { get; set; }
        public long CefUiStartTicks { get; set; }
        public long HostCreatedTicks { get; set; }
        public long BrowserCreatedTicks { get; set; }
        public long AttachStartedTicks { get; set; }
        public long AttachFinishedTicks { get; set; }
        public long ShowStartedTicks { get; set; }
        public long BrowserInitializedTicks { get; set; }
        public long HostShownTicks { get; set; }
        public long WorkerStartedTicks { get; set; }
        public long HandlersReadyTicks { get; set; }
        public long BrowserReadyTicks { get; set; }
    }
}
