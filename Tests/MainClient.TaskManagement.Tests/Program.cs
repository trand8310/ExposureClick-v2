using MainClient.TaskManagement;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

internal static class Program
{
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

    private static int Main()
    {
        TestProcessing().GetAwaiter().GetResult();
        TestWorkerMethod().GetAwaiter().GetResult();
        TestCancel().GetAwaiter().GetResult();
        TestFault().GetAwaiter().GetResult();
        Console.WriteLine("Task manager producer, bounded consumers, cancellation and failure tests passed.");
        return 0;
    }

    private static async Task TestWorkerMethod()
    {
        int processed = 0, workers = 0;
        Func<int, BlockingCollection<int>, CancellationToken, Task> worker = (index, queue, token) =>
        {
            Interlocked.Increment(ref workers);
            foreach (var item in queue.GetConsumingEnumerable(token)) Interlocked.Increment(ref processed);
            return Task.CompletedTask;
        };
        using (var manager = new TaskManager<int>(new TaskManagerOptions { QueueCapacity = 3, ConsumerCount = 2 },
            (queue, token) => { for (var i = 0; i < 12; i++) queue.Add(i, token); queue.CompleteAdding(); return Task.CompletedTask; }, worker))
        {
            manager.Start();
            await manager.Completion;
            Assert(workers == 2 && processed == 12, "stateful worker methods run and drain the queue");
        }
    }

    private static async Task TestProcessing()
    {
        int active = 0, maximum = 0, processed = 0;
        var options = new TaskManagerOptions { QueueCapacity = 2, ConsumerCount = 4 };
        using (var manager = new TaskManager<int>(options,
            (queue, token) => { for (int i = 0; i < 40; i++) queue.Add(i, token); queue.CompleteAdding(); return Task.CompletedTask; },
            async (int index, int item, CancellationToken token) =>
            {
                var n = Interlocked.Increment(ref active);
                int observed;
                do { observed = maximum; if (observed >= n) break; } while (Interlocked.CompareExchange(ref maximum, n, observed) != observed);
                await Task.Delay(10, token);
                Interlocked.Decrement(ref active);
                Interlocked.Increment(ref processed);
            }))
        {
            manager.Start();
            await manager.Completion;
            Assert(processed == 40 && maximum <= 4 && maximum > 1, "all items processed within concurrency limit");
        }
    }

    private static async Task TestCancel()
    {
        var options = new TaskManagerOptions { QueueCapacity = 1, ConsumerCount = 2 };
        using (var manager = new TaskManager<int>(options,
            (queue, token) => { while (true) queue.Add(1, token); },
            async (int index, int item, CancellationToken token) => await Task.Delay(10000, token)))
        {
            manager.Start();
            await Task.Delay(50);
            manager.Cancel();
            var completed = await Task.WhenAny(manager.Completion, Task.Delay(3000));
            Assert(completed == manager.Completion, "cancel stops blocked producer and consumers");
            try { await manager.Completion; } catch (OperationCanceledException) { }
        }
    }

    private static async Task TestFault()
    {
        var errors = new TaskCompletionSource<bool>();
        using (var manager = new TaskManager<int>(new TaskManagerOptions(),
            (queue, token) => { queue.Add(1, token); queue.CompleteAdding(); return Task.CompletedTask; },
            (int index, int item, CancellationToken token) => { throw new InvalidOperationException("fixture"); },
            (name, error) => errors.TrySetResult(error != null)))
        {
            manager.Start();
            try { await manager.Completion; throw new Exception("failure was not surfaced"); }
            catch (InvalidOperationException) { }
            Assert(await Task.WhenAny(errors.Task, Task.Delay(3000)) == errors.Task && errors.Task.Result, "error callback invoked");
        }
    }
}
