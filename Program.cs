using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using DurableRetryDemoFunctionApp.Models;

FunctionsApplicationBuilder builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

// Bind configuration to AppSettings and register for DI
builder.Services.Configure<AppSettings>(builder.Configuration);
builder.Services.AddSingleton(sp =>
{
    var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AppSettings>>().Value;
    return opts;
});

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

// Register HttpClient with base address from AppSettings (fallback to default if null)
builder.Services.AddHttpClient("RetryDemoHttpClient", (sp, client) =>
{
    var settings = sp.GetRequiredService<AppSettings>();
    var baseAddress = string.IsNullOrWhiteSpace(settings.RetryDemo_BaseAddress)
        ? "http://localhost:7110/"
        : settings.RetryDemo_BaseAddress;
    client.BaseAddress = new Uri(baseAddress);
});

builder.Build().Run();
