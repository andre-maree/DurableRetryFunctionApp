using DurableRetryDemoFunctionApp.Models;
using Microsoft.Azure.Functions.Worker;

namespace DurableRetryDemoFunctionApp;

public sealed class RequestQueueEntity
{
    public Queue<QueueWorkItem> Items { get; set; } = new();

    public void Enqueue(QueueWorkItem item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.RequestId))
        {
            return;
        }

        Items.Enqueue(item);
    }

    public QueueWorkItem? TryDequeue()
    {
        if (Items.Count == 0)
        {
            return null;
        }

        return Items.Dequeue();
    }

    public int GetLength()
    {
        return Items.Count;
    }

    [Function(nameof(RequestQueue))]
    public static Task RequestQueue([EntityTrigger] TaskEntityDispatcher dispatcher)
        => dispatcher.DispatchAsync<RequestQueueEntity>();
}