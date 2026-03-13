using DurableRetryDemoFunctionApp.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;

namespace DurableRetryDemoFunctionApp;

public class RetryOrchestration
{
    [Function(nameof(RetryOrchestrator))]
    public static async Task RetryOrchestrator([OrchestrationTrigger] TaskOrchestrationContext context)
    {
        OrchestrationInput input = context.GetInput<OrchestrationInput>();

        EntityInstanceId entityInstanceId = new("Counter", "global-retry-counter");

        // Use orchestration instance id as owner id
        string instanceId = context.InstanceId;

        try
        {
            if (!input.HasLock)
            {
                // Try to acquire atomically on the entity
                bool acquired = await context.Entities.CallEntityAsync<bool>(entityInstanceId, "TryAcquire", instanceId);

                if (acquired)
                {
                    input.HasLock = true; // acquire the slot
                }
                else
                {
                    await context.CreateTimer(context.CurrentUtcDateTime.AddSeconds(7), CancellationToken.None);

                    // Eternal orchestration: call itself but HasLock stays false
                    context.ContinueAsNew(input);

                    return;
                }
            }

            // We own the slot here
            // Refresh entity lease immediately after acquiring (one-shot)
            // Use SignalEntityAsync (fire-and-forget) — heartbeat during short windows and before long waits
            await context.Entities.SignalEntityAsync(entityInstanceId, "Heartbeat", instanceId);

            RetryPolicyConfig cfg = input.Config;

            // Combine calculation and creation into a single method
            TaskOptions opts = CreateTaskOptions(context.CurrentUtcDateTime, input.RetryCount, cfg);

            // Call the activity function to send the email
            RetryResult result = await context.CallActivityAsync<RetryResult>("HttpAction", input: input.RetryCount, options: opts);

            // Determine whether to retry or complete
            if (!result.MustRetry)
            {
                if (input.HasLock)
                {
                    await context.Entities.CallEntityAsync(entityInstanceId, "Release", instanceId);
                }

                // Circuit breaker conditions
                if (result.DelayMilliseconds < 0)
                {
                    throw new Exception("Failed with status code: " + -result.DelayMilliseconds);
                }

                // Delete the request blob after successful email sending
                await context.CallActivityAsync("DeleteRequestBlobAsync", input, options: opts);

                return;
            }
            else // Schedule a retry after recieving 429
            {
                // Circuit breaker condition
                if (input.RetryCount >= cfg.MaxNumberOfAttempts)
                {
                    if (input.HasLock)
                    {
                        await context.Entities.CallEntityAsync(entityInstanceId, "Release", instanceId);
                    }

                    throw new Exception("Failed with status code: 429. Max number of retry attempts reached.");
                }

                DateTime nextRetryDate = context.CurrentUtcDateTime.AddMilliseconds(result.DelayMilliseconds);

                // Circuit breaker condition
                if (nextRetryDate > cfg.TotalTimeOutEndDate)
                {
                    if (input.HasLock)
                    {
                        await context.Entities.CallEntityAsync(entityInstanceId, "Release", instanceId);
                    }

                    throw new Exception("Failed with status code: 429. Total retry timeout reached.");
                }

                // Wait with periodic heartbeat so the entity does not reclaim the slot while we sleep.
                // Heartbeat interval chosen conservatively (60s) — tune via configuration if needed.
                await WaitWithHeartbeat(context, entityInstanceId, instanceId, nextRetryDate, TimeSpan.FromSeconds(60));

                input.RetryCount++;

                // Eternal orchestration: Continue with updated state
                context.ContinueAsNew(input);

                return;
            }
        }
        catch
        {
            if (input.HasLock)
            {
                await context.Entities.CallEntityAsync(entityInstanceId, "Release", instanceId);
            }

            throw;
        }

        // Creates TaskOptions by computing firstRetryInterval, retry timeout and remaining attempts deterministically.
        static TaskOptions CreateTaskOptions(DateTime currentUtcDateTime, int retryCount, RetryPolicyConfig cfg)
        {
            // Compute first retry interval
            TimeSpan firstRetryInterval = TimeSpan.FromSeconds(cfg.FirstRetrySeconds);

            // Compute remaining total timeout based on orchestrator's logical clock
            TimeSpan retryTotalTimeout = cfg.TotalTimeOutEndDate - currentUtcDateTime;

            // Ensure timeout is at least the first interval
            if (retryTotalTimeout < firstRetryInterval)
            {
                retryTotalTimeout = firstRetryInterval;
            }

            // Remaining attempts after accounting for already performed ones
            int maxNumberOfAttempts = cfg.MaxNumberOfAttempts - retryCount;

            if (maxNumberOfAttempts < 1)
            {
                maxNumberOfAttempts = 1;
            }

            return new()
            {
                Retry = TaskRetryOptions.FromRetryPolicy(
                    new RetryPolicy(
                        maxNumberOfAttempts: maxNumberOfAttempts,
                        firstRetryInterval: firstRetryInterval,
                        backoffCoefficient: cfg.BackoffCoefficient,
                        maxRetryInterval: TimeSpan.FromSeconds(cfg.MaxRetrySeconds),
                        retryTimeout: retryTotalTimeout
                    )
                )
            };
        }

        // Helper: wait until targetUtc, signaling entity heartbeat periodically so owner's lease is refreshed.
        static async Task WaitWithHeartbeat(TaskOrchestrationContext ctx, EntityInstanceId entityId, string ownerId, DateTime targetUtc, TimeSpan heartbeatInterval)
        {
            // Use orchestration logical clock (ctx.CurrentUtcDateTime) for deterministic timers.
            while (ctx.CurrentUtcDateTime < targetUtc)
            {
                TimeSpan remaining = targetUtc - ctx.CurrentUtcDateTime;
                TimeSpan slice = remaining < heartbeatInterval ? remaining : heartbeatInterval;

                // Signal heartbeat (fire-and-forget)
                await ctx.Entities.SignalEntityAsync(entityId, "Heartbeat", ownerId);

                // Create a timer for the slice using orchestration clock
                DateTime fireAt = ctx.CurrentUtcDateTime.Add(slice);
                await ctx.CreateTimer(fireAt, CancellationToken.None);
            }
        }
    }
}