using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using DurableRetryDemoFunctionApp.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Entities;
using Microsoft.Extensions.Logging;

namespace DurableRetryDemoFunctionApp;

public class HttpFunctions
{
    private readonly AppSettings _settings;

    public HttpFunctions(AppSettings settings)
    {
        _settings = settings;
    }

    private const string RunnerInstanceId = "global-httpaction-runner";
    private static readonly EntityInstanceId QueueEntityId = new("RequestQueue", "global-httpaction-queue");

    /// <summary>
    /// Blob-triggered function that starts the orchestration when a new request blob is created.
    /// Starts using the blob name as the orchestration instance ID without reading blob content.
    /// </summary>
    [Function("RetryDemoFunction_BlobStart")]
    public async Task BlobStart(
        // Bind to the blob reference only (no content read)
        [BlobTrigger("retry-demo-data/{name}", Connection = "AzureWebJobsStorage")] BlobClient blobClient,
        string name,
        [DurableClient] DurableTaskClient client,
        FunctionContext executionContext)
    { 
        ILogger logger = executionContext.GetLogger("RetryDemoFunction_BlobStart");

        RetryPolicyConfig cfg = BuildRetryConfig();
        QueueWorkItem item = new() { RequestId = name, Config = cfg };

        await client.Entities.SignalEntityAsync(QueueEntityId, "Enqueue", item);
        await EnsureRunnerStartedAsync(client, logger);

        logger.LogCritical("BlobStart: started orchestration for blob '{instanceId}'.", name);
    }

    /// <summary>
    /// HTTP-triggered function that:
    /// 1) Reads the incoming request body (or uses a default payload),
    /// 2) Persists it to Blob Storage (blob name acts as orchestration instance ID),
    /// 3) Builds retry configuration from app settings,
    /// 4) Returns 202 Accepted.
    /// </summary>
    [Function("RetryDemoFunction_HttpStart")]
    public async Task<HttpResponseData> HttpStart(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", "post")] HttpRequestData req,
        [DurableClient] DurableTaskClient client,
        FunctionContext executionContext)
    {
        ILogger logger = executionContext.GetLogger("RetryDemoFunction_HttpStart");

        EmailRequest? payload = null;
        try
        {
            payload = await JsonSerializer.DeserializeAsync<EmailRequest>(
                req.Body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            // Ignore and use default payload.
        }

        if (payload is null ||
            string.IsNullOrWhiteSpace(payload.To) ||
            string.IsNullOrWhiteSpace(payload.Subject) ||
            string.IsNullOrWhiteSpace(payload.Body))
        {
            payload = new EmailRequest
            {
                To = "someone@gmail.com",
                Subject = "Test",
                Body = "Hello"
            };
        }

        string blobName = $"{Guid.NewGuid():N}";

        try
        {
            string storageConn = _settings.AzureWebJobsStorage;

            BlobServiceClient blobService = new(storageConn);
            BlobContainerClient container = blobService.GetBlobContainerClient("retry-demo-data");
            BlobClient blobClient = container.GetBlobClient(blobName);

            byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            using MemoryStream contentStream = new(jsonBytes);

            try
            {
                await blobClient.UploadAsync(contentStream, overwrite: true);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                await container.CreateIfNotExistsAsync();
                contentStream.Position = 0;
                await blobClient.UploadAsync(contentStream, overwrite: true); 
                
                await EnsureRunnerStartedAsync(client, logger);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save request body to blob storage.");

            HttpResponseData failure = req.CreateResponse(System.Net.HttpStatusCode.InternalServerError);
            await failure.WriteStringAsync("Failed to persist request.");
            return failure;
        }

        HttpResponseData accepted = req.CreateResponse(System.Net.HttpStatusCode.Accepted);
        await accepted.WriteStringAsync($"Queued requestId: {blobName}");
        return accepted;
    }

    private RetryPolicyConfig BuildRetryConfig()
    {
        return new RetryPolicyConfig
        {
            MaxNumberOfAttempts = _settings.Retry_MaxNumberOfAttempts,
            FirstRetrySeconds = _settings.Retry_FirstRetrySeconds,
            BackoffCoefficient = _settings.Retry_BackoffCoefficient,
            MaxRetrySeconds = _settings.Retry_MaxRetrySeconds,
            TotalTimeOutEndDate = DateTime.UtcNow.AddHours(_settings.Retry_TotalTimeoutHours)
        };
    }

    private static async Task EnsureRunnerStartedAsync(DurableTaskClient client, ILogger logger)
    {
        try
        {
            await client.ScheduleNewOrchestrationInstanceAsync(
                nameof(RetryOrchestration.RetryOrchestrator),
                input: new RunnerState(),
                options: new StartOrchestrationOptions { InstanceId = RunnerInstanceId });
        }
        catch (Exception ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogDebug("Runner '{RunnerInstanceId}' already running.", RunnerInstanceId);
        }
    }
}