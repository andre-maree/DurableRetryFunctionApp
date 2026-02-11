using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using DurableRetryDemoFunctionApp.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Logging;

namespace DurableRetryDemoFunctionApp;

public class HttpFunctions
{
    private readonly AppSettings _settings;

    public HttpFunctions(AppSettings settings)
    {
        _settings = settings;
    }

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

        // Deserialize JSON directly from the stream (case-insensitive for convenience)
        //EmailRequest? payload;
        //try
        //{
        //    payload = await JsonSerializer.DeserializeAsync<EmailRequest>(
        //        blob,
        //        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        //}
        //catch (JsonException ex)
        //{
        //    logger.LogError(ex, "Blob '{name}' content is not valid JSON.", name);

        //    return;
        //}

        //if (payload is null ||
        //    string.IsNullOrWhiteSpace(payload.To) ||
        //    string.IsNullOrWhiteSpace(payload.Subject) ||
        //    string.IsNullOrWhiteSpace(payload.Body))
        //{
        //    logger.LogWarning("Blob '{name}' JSON missing required fields: to/subject/body.", name);

        //    return;
        //}

        //logger.LogInformation("BlobStart: parsed JSON for '{name}'. to='{to}', subject='{subject}'", name, payload.To, payload.Subject);

        RetryPolicyConfig cfg = new()
        {
            MaxNumberOfAttempts = _settings.Retry_MaxNumberOfAttempts,
            FirstRetrySeconds = _settings.Retry_FirstRetrySeconds,
            BackoffCoefficient = _settings.Retry_BackoffCoefficient,
            MaxRetrySeconds = _settings.Retry_MaxRetrySeconds,
            TotalTimeOutEndDate = DateTime.UtcNow.AddHours(_settings.Retry_TotalTimeoutHours)
        };

        OrchestrationInput input = new() { Config = cfg, RetryCount = 0 };

        await client.ScheduleNewOrchestrationInstanceAsync(
            "RetryOrchestrator",
            input: input,
            options: new StartOrchestrationOptions { InstanceId = name });

        logger.LogInformation("BlobStart: started orchestration for blob '{instanceId}'.", name);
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

        // Deserialize request body into EmailRequest; use default if empty/invalid.
        EmailRequest? payload = null;
        try
        {
            payload = await JsonSerializer.DeserializeAsync<EmailRequest>(
                req.Body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException ex)
        {
            //logger.LogWarning(ex, "Invalid JSON in request; using default payload.");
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

        // Generate a unique blob name (also used as the orchestration instance ID).
        string blobName = $"{Guid.NewGuid():N}";

        // Persist the normalized payload to Blob Storage so the activity can read it later.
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
            }
            catch (RequestFailedException ex)
            {
                logger.LogError(ex, "Failed to create blob container.");

                throw;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save request body to blob storage.");
        }

        return req.CreateResponse(System.Net.HttpStatusCode.Accepted);
    }
}