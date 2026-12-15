using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MainClient.Common
{
    // A group outlives dispatch while its previously submitted UVs are still running.
    internal sealed class ProxyTaskGroup
    {
        private readonly object gate = new object();
        private readonly HashSet<string> active = new HashSet<string>();
        private readonly CancellationTokenSource cancelled = new CancellationTokenSource();
        private readonly Action notify;
        private readonly Action completed;
        private readonly TaskCompletionSource<bool> finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Completion { get { return finished.Task; } }
        private bool dispatchEnded;
        private bool closed;
        private Timer timer;
        public string Id { get; private set; }
        public CancellationToken Token { get { return cancelled.Token; } }
        public bool IsStopped { get { return cancelled.IsCancellationRequested; } }
        public ProxyTaskGroup(string id, TimeSpan? remaining, Action notify, Action completed)
        {
            Id = id; this.notify = notify; this.completed = completed;
            if (remaining.HasValue)
            {
                if (remaining.Value <= TimeSpan.Zero) Stop();
                else timer = new Timer(_ => Stop(), null, remaining.Value, Timeout.InfiniteTimeSpan);
            }
        }
        public bool Add(string id)
        {
            lock (gate) { if (closed || cancelled.IsCancellationRequested) return false; active.Add(id); return true; }
        }
        public void Remove(string id) { lock (gate) { active.Remove(id); CloseIfFinished(); } }
        public void EndDispatch() { lock (gate) { dispatchEnded = true; CloseIfFinished(); } }
        private void CloseIfFinished()
        {
            if (!dispatchEnded || active.Count != 0 || closed) return;
            closed = true;
            finished.TrySetResult(true);
            if (timer != null) timer.Dispose();
            if (completed != null) Task.Run(completed);
        }
        public void Stop()
        {
            lock (gate)
            {
                if (closed || cancelled.IsCancellationRequested) return;
                cancelled.Cancel();
            }
            if (notify != null) Task.Run(notify);
        }
    }
}
