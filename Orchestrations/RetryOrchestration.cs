using DurableRetryDemoFunctionApp.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;

namespace DurableRetryDemoFunctionApp;

public class RetryOrchestration
{
    private const string QueueEntityName = "RequestQueue";
    private const string QueueEntityKey = "global-httpaction-queue";
    private const int ContinueAsNewEveryItems = 50;

    [Function(nameof(RetryOrchestrator))]
    public static async Task RetryOrchestrator([OrchestrationTrigger] TaskOrchestrationContext context)
    {
        RunnerState state = context.GetInput<RunnerState>() ?? new RunnerState();
        EntityInstanceId queueId = new(QueueEntityName, QueueEntityKey);

        while (true)
        {
            QueueWorkItem? item = await context.Entities.CallEntityAsync<QueueWorkItem?>(queueId, "TryDequeue");

            if (item is null)
            {
                return;
            }

            try
            {
                await ProcessOneItem(context, item);
            }
            catch (Exception ex)
            {
                DeadLetterItem deadLetter = new()
                {
                    Item = item,
                    Error = TrimError(ex.Message),
                    FailedUtc = context.CurrentUtcDateTime
                };

                await context.Entities.CallEntityAsync(queueId, "DeadLetter", deadLetter);
            }

            state.ProcessedSinceContinueAsNew++;

            if (state.ProcessedSinceContinueAsNew >= ContinueAsNewEveryItems)
            {
                state.ProcessedSinceContinueAsNew = 0;
                context.ContinueAsNew(state);
                return;
            }
        }
    }

    private static async Task ProcessOneItem(TaskOrchestrationContext context, QueueWorkItem item)
    {
        int retryCount = 0;
        RetryPolicyConfig cfg = item.Config;

        while (true)
        {
            TaskOptions opts = CreateTaskOptions(context.CurrentUtcDateTime, retryCount, cfg);

            RetryResult result = await context.CallActivityAsync<RetryResult>(
                nameof(RetryActivity.HttpAction),
                new HttpActionInput { RequestId = item.RequestId, RetryCount = retryCount },
                options: opts);

            if (!result.MustRetry)
            {
                if (result.DelayMilliseconds < 0)
                {
                    throw new Exception("Failed with status code: " + -result.DelayMilliseconds);
                }

                //await context.CallActivityAsync(nameof(DeleteBlobActivitiy.DeleteRequestBlobAsync), item.RequestId, options: opts);
                return;
            }

            if (retryCount >= cfg.MaxNumberOfAttempts)
            {
                throw new Exception("Failed with status code: 429. Max number of retry attempts reached.");
            }

            DateTime nextRetryDate = context.CurrentUtcDateTime.AddMilliseconds(result.DelayMilliseconds);

            if (nextRetryDate > cfg.TotalTimeOutEndDate)
            {
                throw new Exception("Failed with status code: 429. Total retry timeout reached.");
            }

            await context.CreateTimer(nextRetryDate, CancellationToken.None);
            retryCount++;
        }
    }

    private static TaskOptions CreateTaskOptions(DateTime currentUtcDateTime, int retryCount, RetryPolicyConfig cfg)
    {
        TimeSpan firstRetryInterval = TimeSpan.FromSeconds(cfg.FirstRetrySeconds);
        TimeSpan retryTotalTimeout = cfg.TotalTimeOutEndDate - currentUtcDateTime;

        if (retryTotalTimeout < firstRetryInterval)
        {
            retryTotalTimeout = firstRetryInterval;
        }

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
                    retryTimeout: retryTotalTimeout))
        };
    }

    private static string TrimError(string message)
    {
        const int maxLength = 2048;

        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        return message.Length <= maxLength ? message : message[..maxLength];
    }
}