# 任务管理组件

`TaskManager<T>` 管理一条有界队列、一个生产者和固定数量的消费者；它不依赖 WinForms、CefSharp 或具体任务类型。组件每次运行使用新实例。

```csharp
var options = new TaskManagerOptions { QueueCapacity = 20, ConsumerCount = 4 };
using (var manager = new TaskManager<string>(options,
    async (queue, token) =>
    {
        var items = await GetItemsAsync(token);
        foreach (var item in items) queue.Add(item, token);
        queue.CompleteAdding(); // 有限生产结束后通知消费者退出
    },
    async (int worker, string item, CancellationToken token) =>
    {
        await ProcessItemAsync(item, token);
    },
    (name, error) => LogError(name, error)))
{
    manager.Start();
    await manager.Completion;
}
```

生产者可以持续运行；需要停止时调用 `Cancel()`，等待 `Completion` 完成，并处理 `OperationCanceledException` 后再 `Dispose()`。生产者和消费者应主动响应取消，外部资源和进程由业务方法自己清理。队列满时 `Add` 会阻塞到有空位或取消；不要在界面线程调用它。后台异常会进入 `Completion`，同时通知错误回调。

如果每个消费者需要保存自己的浏览器或连接，可以使用另一重载：消费者接收 `(workerIndex, queue, token)` 并自行循环读取队列。MainClient 当前使用这种方式，以便每个消费者复用自己的 CefClient 进程。UI、任务获取、浏览器业务和自动重启仍由 MainClient 负责。
