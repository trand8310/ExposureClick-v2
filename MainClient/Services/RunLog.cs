using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace MainClient.Services
{
    internal sealed class RunLog
    {
        private readonly object gate = new();
        private readonly Queue<string> pending = new();
        private readonly int capacity = RuntimeOptions.Read("CefUiLogQueueCapacity", 8192, 1000000);
        private readonly long charLimit = (long)RuntimeOptions.Read("CefMessageQueueMemoryMB", 32, 1024) * 1024 * 1024 / sizeof(char);
        private long chars;
        private int dropped;

        public int Pending { get { lock (gate) return pending.Count; } }
        public int Dropped => Volatile.Read(ref dropped);
        public int MaxLength { get; } = RuntimeOptions.Read("UiLogTextMaxChars", 500000, 10000000);
        public int IntervalMs { get; } = RuntimeOptions.Read("UiRefreshIntervalMs", 100, 60000);

        public void Write(string message)
        {
            var line = $"{DateTime.Now:[HH:mm:ss]} {message}{Environment.NewLine}";
            lock (gate)
            {
                if (pending.Count >= capacity || chars + line.Length > charLimit)
                {
                    if ((++dropped & 1023) == 1) Serilog.Log.Warning("界面日志队列已满，累计丢弃 {Count} 条日志", dropped);
                    return;
                }
                pending.Enqueue(line);
                chars += line.Length;
            }
        }

        public string Drain()
        {
            lock (gate)
            {
                if (pending.Count == 0) return string.Empty;
                var batch = new StringBuilder();
                for (int i = 0; i < 256 && pending.TryDequeue(out string line); i++)
                {
                    chars -= line.Length;
                    batch.Append(line);
                }
                return batch.ToString();
            }
        }
    }
}
