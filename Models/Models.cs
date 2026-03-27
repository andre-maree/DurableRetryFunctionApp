namespace DurableRetryDemoFunctionApp.Models
{
    public sealed class RetryPolicyConfig
    {
        public int MaxNumberOfAttempts { get; set; }
        public int FirstRetrySeconds { get; set; }
        public double BackoffCoefficient { get; set; }
        public int MaxRetrySeconds { get; set; }
        public DateTime TotalTimeOutEndDate { get; set; }
    }

    public sealed class QueueWorkItem
    {
        public string RequestId { get; set; } = string.Empty;
        public RetryPolicyConfig Config { get; set; } = new();
    }

    public sealed class DeadLetterItem
    {
        public QueueWorkItem Item { get; set; } = new();
        public string Error { get; set; } = string.Empty;
        public DateTime FailedUtc { get; set; }
    }

    public sealed class RunnerState
    {
        public int ProcessedSinceContinueAsNew { get; set; }
    }

    public sealed class HttpActionInput
    {
        public string RequestId { get; set; } = string.Empty;
        public int RetryCount { get; set; }
    }

    public sealed class RetryResult
    {
        public bool MustRetry { get; set; }
        public int DelayMilliseconds { get; set; }
    }

    public sealed class EmailRequest
    {
        public string? To { get; set; }
        public string? Subject { get; set; }
        public string? Body { get; set; }
    }
    
    // Strongly-typed app configuration bound from host.json/local.settings.json
    public sealed class AppSettings
    {
        // Storage connection used by triggers/bindings
        public string? AzureWebJobsStorage { get; set; }

        // Retry config defaults
        public int Retry_MaxNumberOfAttempts { get; set; } = 2000;
        public int Retry_FirstRetrySeconds { get; set; } = 5;
        public double Retry_BackoffCoefficient { get; set; } = 1.1125;
        public int Retry_MaxRetrySeconds { get; set; } = 100;
        public int Retry_TotalTimeoutHours { get; set; } = 100;

        // Emulator base address for named HttpClient
        public string? RetryDemo_BaseAddress { get; set; } = "http://localhost:7110/";
    }
}
