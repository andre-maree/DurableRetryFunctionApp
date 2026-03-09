using Microsoft.Azure.Functions.Worker;

namespace DurableRetryDemoFunctionApp;
public class CounterEntity
{
    // Current occupied slots count
    public int Value { get; set; }

    // Track owners so Release can validate the caller
    public Dictionary<string, DateTime>? Owners { get; set; }

    // Maximum concurrent owners/slots
    private const int MaxOwners = 1;

    // Backwards-compatible increment (keeps original behavior)
    public void Increment()
    {
        Value++;
    }

    // Backwards-compatible decrement (keeps original behavior)
    public void Decrement()
    {
        if (Value > 0) Value--;
    }

    // Atomic attempt to acquire a slot.
    // Returns true if this owner acquired a slot, false otherwise.
    // ownerId should be the orchestration instance id (or any unique identifier).
    public bool TryAcquire(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return false;
        }

        Owners ??= new Dictionary<string, DateTime>();

        // If this owner already holds a slot, treat it as success (idempotent)
        if (Owners.ContainsKey(instanceId))
        {
            Value = Owners.Count;
            return true;
        }

        // Allow up to MaxOwners concurrent owners
        if (Owners.Count < MaxOwners)
        {
            Owners[instanceId] = DateTime.UtcNow;
            Value = Owners.Count;

            return true;
        }

        return false;
    }

    // Release the slot only if the caller is the recorded owner.
    public void Release(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId) || Owners == null)
        {
            return;
        }

        if (Owners.Remove(instanceId))
        {
            Value = Owners.Count;
        }
    }

    public int Get() => Value;

    [Function(nameof(Counter))]
    public static Task Counter([EntityTrigger] TaskEntityDispatcher dispatcher)
        => dispatcher.DispatchAsync<CounterEntity>();
}