using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using DurableRetryDemoFunctionApp.Models;

namespace DurableRetryDemoFunctionApp;

public class RetryOrchestration
{
    [Function(nameof(RetryOrchestrator))]
    public static async Task RetryOrchestrator([OrchestrationTrigger] TaskOrchestrationContext context)
    {
        OrchestrationInput input = context.GetInput<OrchestrationInput>();

        RetryPolicyConfig cfg = input.Config;

        // Combine calculation and creation into a single method
        TaskOptions opts = CreateTaskOptions(context.CurrentUtcDateTime, input.RetryCount, cfg);

        // Call the activity function to send the email
        RetryResult result = await context.CallActivityAsync<RetryResult>("HttpAction", input: input.RetryCount, options: opts);

        // Determine whether to retry or complete
        if (!result.MustRetry)
        {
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
                throw new Exception("Failed with status code: 429. Max number of retry attempts reached.");
            }

            DateTime nextRetryDate = context.CurrentUtcDateTime.AddMilliseconds(result.DelayMilliseconds);

            // Circuit breaker condition
            if (nextRetryDate > cfg.TotalTimeOutEndDate)
            {
                throw new Exception("Failed with status code: 429. Total retry timeout reached.");
            }

            await context.CreateTimer(nextRetryDate, CancellationToken.None);

            input.RetryCount++;

            // Eternal orchestration: Continue with updated state
            context.ContinueAsNew(input);

            return;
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
    }
}