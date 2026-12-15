using SharedCommunication;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MainClient.Common
{
    internal enum CefAcknowledgementOutcome { Accepted, PageFailed, Rejected, Unknown }
    internal static class CefTaskAcknowledgement
    {
        public static int BackoffMilliseconds(int failures, int maxMilliseconds)
        {
            if (failures <= 0 || maxMilliseconds <= 0) throw new ArgumentOutOfRangeException();
            return Math.Min(maxMilliseconds, 1000 * (1 << Math.Min(9, failures - 1)));
        }
        // 传输失败可能已经送达，继续等待状态；只有接收方明确拒绝才可判定未接收。
        public static async Task<CefAcknowledgementOutcome> WaitAsync(CopyDataSendResult sent, Task<bool> acknowledgement,
            int timeoutMs, int recoveryMs, CancellationToken token, Action onTimeout)
        {
            if (sent.Status == CopyDataSendStatus.Rejected) return CefAcknowledgementOutcome.Rejected;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                try
                {
                    var completed = await Task.WhenAny(acknowledgement, Task.Delay(timeoutMs, timeout.Token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (completed != acknowledgement)
                    {
                        onTimeout?.Invoke();
                        completed = await Task.WhenAny(acknowledgement, Task.Delay(recoveryMs, timeout.Token)).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                    }
                    if (completed != acknowledgement) return CefAcknowledgementOutcome.Unknown;
                    return await acknowledgement.ConfigureAwait(false) ? CefAcknowledgementOutcome.Accepted : CefAcknowledgementOutcome.PageFailed;
                }
                finally { timeout.Cancel(); }
            }
        }
    }
}
