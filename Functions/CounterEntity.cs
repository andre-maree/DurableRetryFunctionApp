using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Entities;

namespace DurableRetryDemoFunctionApp;
public class CounterEntity
{
    // Track owners: ownerId -> lastSeenUtc (UTC)
    public Dictionary<string, DateTime>? Owners { get; set; }

    // Backwards-compatible Value property (kept for callers that read it).
    // It is kept in sync from Owners; prefer calling Get() instead.
    public int Value { get; private set; }

    // Maximum concurrent owners/slots (tune for your scenario)
    private const int MaxOwners = 1;

    // Lease timeout in seconds. Owners that haven't heartbeated within this window
    // are considered abandoned and will be cleaned up by the entity.
    private const int OwnerLeaseSeconds = 300; // 5 minutes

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

    // Atomic attempt to acquire a slot for ownerId.
    // Returns true if this owner acquired a slot (idempotent).
    public bool TryAcquire(string ownerId)
    {
        if (string.IsNullOrEmpty(ownerId))
        {
            return false;
        }

        Owners ??= new Dictionary<string, DateTime>();

        // Reclaim any expired owners before deciding
        CleanupExpiredOwnersInternal();

        // If this owner already holds a slot, refresh timestamp and succeed (idempotent)
        if (Owners.ContainsKey(ownerId))
        {
            Owners[ownerId] = DateTime.UtcNow;
            Value = Owners.Count;
            return true;
        }

        // Allow up to MaxOwners concurrent owners
        if (Owners.Count < MaxOwners)
        {
            Owners[ownerId] = DateTime.UtcNow;
            Value = Owners.Count;
            return true;
        }

        return false;
    }

    // Heartbeat: refresh owner's lease timestamp; no-op if owner not present.
    // Use SignalEntityAsync from orchestration to call this periodically while waiting.
    public void Heartbeat(string ownerId)
    {
        if (string.IsNullOrEmpty(ownerId) || Owners == null)
        {
            return;
        }

        if (Owners.ContainsKey(ownerId))
        {
            Owners[ownerId] = DateTime.UtcNow;
            Value = Owners.Count;
        }
    }

    // Release the slot only if the caller is the recorded owner.
    public void Release(string ownerId)
    {
        if (string.IsNullOrEmpty(ownerId) || Owners == null)
        {
            return;
        }

        if (Owners.Remove(ownerId))
        {
            Value = Owners.Count;
        }
    }

    // Returns current occupied slots after cleaning expired owners.
    public int Get()
    {
        Owners ??= new Dictionary<string, DateTime>();
        CleanupExpiredOwnersInternal();
        Value = Owners.Count;
        return Value;
    }

    // Removes owners whose lastSeenUtc is older than OwnerLeaseSeconds.
    // Internal helper called by entity operations to reclaim abandoned slots.
    private void CleanupExpiredOwnersInternal()
    {
        if (Owners == null || Owners.Count == 0)
        {
            return;
        }

        DateTime expirationThreshold = DateTime.UtcNow.AddSeconds(-OwnerLeaseSeconds);

        var expired = Owners
            .Where(kvp => kvp.Value < expirationThreshold)
            .Select(kvp => kvp.Key)
            .ToList();

        if (expired.Count == 0)
        {
            return;
        }

        foreach (var key in expired)
        {
            Owners.Remove(key);
        }

        Value = Owners.Count;
    }

    [Function(nameof(Counter))]
    public static Task Counter([EntityTrigger] TaskEntityDispatcher dispatcher)
        => dispatcher.DispatchAsync<CounterEntity>();
}