using System;
using System.Threading;
using System.Threading.Tasks;

namespace MainClient.Common
{
    // 全局限制各 CefClient 同时初始化的浏览器数量，不限制已运行页面数量。
    public sealed class BrowserStartupGate
    {
        private readonly SemaphoreSlim slots;
        private int active, waiting;
        public int Limit { get; private set; }
        public int Active { get { return Volatile.Read(ref active); } }
        public int Waiting { get { return Volatile.Read(ref waiting); } }
        public BrowserStartupGate(int limit)
        {
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            Limit = limit;
            if (limit > 0) slots = new SemaphoreSlim(limit, limit);
        }
        public async Task<BrowserStartupLease> AcquireAsync(CancellationToken token)
        {
            // 不限并发时仍要跟踪 READY 和超时。
            token.ThrowIfCancellationRequested();
            if (slots != null)
            {
                Interlocked.Increment(ref waiting);
                try { await slots.WaitAsync(token).ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref waiting); }
            }
            Interlocked.Increment(ref active);
            return new BrowserStartupLease(this);
        }
        internal void Release() { Interlocked.Decrement(ref active); slots?.Release(); }
    }
    public sealed class BrowserStartupLease : IDisposable
    {
        private readonly BrowserStartupGate owner;
        private readonly TaskCompletionSource<bool> completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 0 = 正常等待，1 = 已判定超时，2 = 已释放。
        private int state;
        internal BrowserStartupLease(BrowserStartupGate owner) { this.owner = owner; }
        public Task<bool> Completion { get { return completed.Task; } }
        public bool TryExpire() { return Interlocked.CompareExchange(ref state, 1, 0) == 0; }
        public void Finish(bool ready)
        {
            if (Interlocked.Exchange(ref state, 2) == 2) return;
            owner.Release();
            completed.TrySetResult(ready);
        }
        public void Dispose() { Finish(false); }
    }
}
