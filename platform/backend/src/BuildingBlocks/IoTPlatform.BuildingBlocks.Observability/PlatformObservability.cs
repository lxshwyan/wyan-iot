using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace IoTPlatform.BuildingBlocks.Observability;

public static class PlatformObservability
{
    public static readonly ActivitySource Activities = new(ObservabilityNames.ActivitySource);
    private static readonly Meter Meter = new(ObservabilityNames.Meter);
    private static readonly Counter<long> TelemetryMessages = Meter.CreateCounter<long>("iot.telemetry.messages");
    private static readonly Counter<long> CommandsDispatched = Meter.CreateCounter<long>("iot.commands.dispatched");
    private static readonly Counter<long> WebhooksProcessed = Meter.CreateCounter<long>("iot.webhooks.processed");
    private static readonly Counter<long> WorkerFailures = Meter.CreateCounter<long>("iot.worker.failures");

    public static void RecordTelemetry(bool duplicate, bool late) => TelemetryMessages.Add(1,
        new KeyValuePair<string, object?>("iot.duplicate", duplicate),
        new KeyValuePair<string, object?>("iot.late", late));
    public static void RecordCommands(int count) => CommandsDispatched.Add(count);
    public static void RecordWebhooks(int count) => WebhooksProcessed.Add(count);
    public static void RecordWorkerFailure(string worker) => WorkerFailures.Add(1, new KeyValuePair<string, object?>("iot.worker", worker));
}

public static class ObservabilityServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformObservability(this IServiceCollection services, IConfiguration configuration, ILoggingBuilder logging)
    {
        var resource = ResourceBuilder.CreateDefault().AddService(
            ObservabilityNames.ServiceName,
            serviceVersion: typeof(PlatformObservability).Assembly.GetName().Version?.ToString());
        var endpoint = configuration["Observability:OtlpEndpoint"];

        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(builder => builder.AddService(ObservabilityNames.ServiceName))
            .WithTracing(builder =>
            {
                builder.AddSource(ObservabilityNames.ActivitySource)
                    .AddAspNetCoreInstrumentation(options => options.RecordException = true)
                    .AddHttpClientInstrumentation(options => options.RecordException = true);
                if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) builder.AddOtlpExporter(options => options.Endpoint = uri);
            })
            .WithMetrics(builder =>
            {
                builder.AddMeter(ObservabilityNames.Meter)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();
                if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) builder.AddOtlpExporter(options => options.Endpoint = uri);
            });

        _ = telemetry;
        logging.AddOpenTelemetry(options =>
        {
            options.SetResourceBuilder(resource);
            options.IncludeFormattedMessage = true;
            options.IncludeScopes = true;
            if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) options.AddOtlpExporter(exporter => exporter.Endpoint = uri);
        });
        return services;
    }
}
