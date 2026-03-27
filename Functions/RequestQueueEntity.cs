using DurableRetryDemoFunctionApp.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Entities;

namespace DurableRetryDemoFunctionApp;

public sealed class RequestQueueEntity
{
    public Queue<QueueWorkItem> Items { get; set; } = new();
    public List<DeadLetterItem> DeadLetters { get; set; } = [];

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

    public void DeadLetter(DeadLetterItem item)
    {
        if (item is null || item.Item is null || string.IsNullOrWhiteSpace(item.Item.RequestId))
        {
            return;
        }

        DeadLetters.Add(item);
    }

    public int GetLength()
    {
        return Items.Count;
    }

    public int GetDeadLetterLength()
    {
        return DeadLetters.Count;
    }

    [Function(nameof(RequestQueue))]
    public static Task RequestQueue([EntityTrigger] TaskEntityDispatcher dispatcher)
        => dispatcher.DispatchAsync<RequestQueueEntity>();
}