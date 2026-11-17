using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IoTPlatform.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<PlatformWorker>();

await builder.Build().RunAsync();

namespace IoTPlatform.Worker
{
    internal sealed class PlatformWorker(ILogger<PlatformWorker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            logger.LogInformation("Platform worker started without scheduled jobs.");
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
    }
}
