using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MainClient.TaskManagement
{
    public sealed class TaskManagerOptions
    {
        public int QueueCapacity { get; set; } = 3;
        public int ConsumerCount { get; set; } = 1;
    }

    /// <summary>Owns one bounded queue and a single producer plus fixed consumer workers.</summary>
    public sealed class TaskManager<T> : IDisposable
    {
        private readonly Func<BlockingCollection<T>, CancellationToken, Task> producer;
        private readonly Func<int, BlockingCollection<T>, CancellationToken, Task> consumer;
        private readonly Action<string, Exception> onError;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly int consumerCount;
        private bool started;
        private bool disposed;
        private readonly List<Task> tasks = new List<Task>();

        public TaskManager(TaskManagerOptions options, Func<BlockingCollection<T>, CancellationToken, Task> producer,
            Func<int, BlockingCollection<T>, CancellationToken, Task> consumer, Action<string, Exception> onError = null)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.QueueCapacity < 1 || options.ConsumerCount < 1) throw new ArgumentOutOfRangeException(nameof(options));
            this.producer = producer ?? throw new ArgumentNullException(nameof(producer));
            this.consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
            this.onError = onError;
            consumerCount = options.ConsumerCount;
            Queue = new BlockingCollection<T>(options.QueueCapacity);
        }

        /// <summary>Convenience overload: the manager reads the queue and calls the consumer for each item.</summary>
        public TaskManager(TaskManagerOptions options, Func<BlockingCollection<T>, CancellationToken, Task> producer,
            Func<int, T, CancellationToken, Task> consumeItem, Action<string, Exception> onError = null)
            : this(options, producer, CreateConsumer(consumeItem), onError) { }

        private static Func<int, BlockingCollection<T>, CancellationToken, Task> CreateConsumer(Func<int, T, CancellationToken, Task> consumeItem)
        {
            if (consumeItem == null) throw new ArgumentNullException(nameof(consumeItem));
            return async (index, queue, token) =>
            {
                foreach (var item in queue.GetConsumingEnumerable(token))
                    await consumeItem(index, item, token).ConfigureAwait(false);
            };
        }

        public BlockingCollection<T> Queue { get; private set; }
        public CancellationToken Token { get { return cancellation.Token; } }
        public Task Completion { get; private set; }

        public void Start()
        {
            if (disposed) throw new ObjectDisposedException(nameof(TaskManager<T>));
            if (started) throw new InvalidOperationException("Task manager has already been started.");
            started = true;
            tasks.Add(StartWorker("生产者", () => producer(Queue, cancellation.Token)));
            for (int i = 1; i <= consumerCount; i++)
            {
                int index = i;
                tasks.Add(StartWorker("消费者 " + index, () => consumer(index, Queue, cancellation.Token)));
            }
            Completion = Task.WhenAll(tasks);
        }

        private Task StartWorker(string name, Func<Task> work)
        {
            return Task.Factory.StartNew(async () =>
            {
                try { await work().ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    // 致命故障必须唤醒阻塞在满队列上的生产者和其余消费者。
                    cancellation.Cancel();
                    try { onError?.Invoke(name, error); } catch { }
                    if (error is OperationCanceledException)
                        throw new InvalidOperationException(name + " 意外取消", error);
                    throw;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        }

        public void Cancel() { if (!disposed) cancellation.Cancel(); }

        public void Dispose()
        {
            if (disposed) return;
            if (started && !Completion.IsCompleted) throw new InvalidOperationException("Cancel and await Completion before disposing.");
            disposed = true;
            Queue.Dispose();
            cancellation.Dispose();
        }
    }
}
