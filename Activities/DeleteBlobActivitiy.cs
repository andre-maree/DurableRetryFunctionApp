using Azure.Storage.Blobs;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace DurableRetryDemoFunctionApp;

public class DeleteBlobActivitiy
{
    [Function(nameof(DeleteRequestBlobAsync))]
    public async Task DeleteRequestBlobAsync([ActivityTrigger] string requestId, FunctionContext executionContext)
    {
        ILogger logger = executionContext.GetLogger("blobdelete");

        string storageConn = Environment.GetEnvironmentVariable("AzureWebJobsStorage")!;
        BlobServiceClient blobService = new(storageConn);
        BlobContainerClient container = blobService.GetBlobContainerClient("retry-demo-data");
        BlobClient blobClient = container.GetBlobClient(requestId);

        var result = await blobClient.DeleteIfExistsAsync();
        logger.LogCritical("Delete blob {blobName} - Success: {deleted}", blobClient.Name, result.Value);
    }
}