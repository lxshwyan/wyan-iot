using System.Diagnostics;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Identity;
using IoTPlatform.Adapters.PostgreSql;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Assets;
using IoTPlatform.WebApi;
using Microsoft.AspNetCore.DataProtection;
using IoTPlatform.BuildingBlocks.Observability;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Video;
using IoTPlatform.Modules.Operations;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        context.ProblemDetails.Extensions.TryAdd("errorCode", "platform.unexpected_error");
    };
});
builder.Services.AddExceptionHandler<PlatformExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks();
builder.Services.AddPlatformObservability(builder.Configuration, builder.Logging);
builder.Services.AddPlatformIdentity(builder.Configuration, builder.Environment);
var signalR = builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 64 * 1024;
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
});
var redisBackplane = builder.Configuration.GetConnectionString("SignalRRedis");
if (!string.IsNullOrWhiteSpace(redisBackplane))
{
    signalR.AddStackExchangeRedis(redisBackplane, options =>
        options.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("IoTPlatform"));
}
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("IoTPlatform");
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
builder.Services.AddHttpClient("webhooks", client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = HttpWebhookTransport.ConnectSafeAsync
    });
builder.Services.AddHttpClient("notifications", client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() =>
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) };
        if (!builder.Configuration.GetValue("Notifications:AllowPrivateNetwork", false)) handler.ConnectCallback = HttpWebhookTransport.ConnectSafeAsync;
        return handler;
    }).RemoveAllLoggers();
builder.Services.AddHttpClient("media-nodes", client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("place-search", client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    client.MaxResponseContentBufferSize = 128 * 1024;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("WyanHub-IoT/0.1 (device-location-picker)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
}).ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4), PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
    if (!builder.Configuration.GetValue("MapSearch:AllowPrivateNetwork", false)) handler.ConnectCallback = HttpWebhookTransport.ConnectSafeAsync;
    return handler;
});
builder.Services.AddSingleton<PlaceSearchService>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IIdGenerator, SystemIdGenerator>();
var activePersistence = PersistenceProviderCatalog.ResolveConfigured(builder.Configuration["Persistence:Provider"]);
builder.Services.AddSingleton(activePersistence);
var persistenceProvider = activePersistence.Descriptor.Id;
if (string.Equals(persistenceProvider, "InMemory", StringComparison.Ordinal))
{
    builder.Services.AddSingleton<IPlatformDocumentStore, InMemoryPlatformDocumentStore>();
    builder.Services.AddSingleton<IProductProfileStore, InMemoryProductProfileStore>();
    builder.Services.AddSingleton<IProductTemplateStore, InMemoryProductTemplateStore>();
    builder.Services.AddSingleton<IDeviceStore, InMemoryDeviceStore>();
    builder.Services.AddSingleton<IDeviceCredentialStore, InMemoryDeviceCredentialStore>();
    builder.Services.AddSingleton<IDeviceConnectionStateStore, InMemoryDeviceConnectionStateStore>();
    builder.Services.AddSingleton<ITenantAccessStore, InMemoryTenantAccessStore>();
    builder.Services.AddSingleton<IIdentityDirectoryStore, InMemoryIdentityDirectoryStore>();
    builder.Services.AddSingleton<ITenantDashboardStore, InMemoryTenantDashboardStore>();
    builder.Services.AddSingleton<IVisualizationDashboardStore, InMemoryVisualizationDashboardStore>();
    builder.Services.AddSingleton<IDeviceLocationStore, InMemoryDeviceLocationStore>();
    builder.Services.AddSingleton<IAuditStore, InMemoryAuditStore>();
    builder.Services.AddSingleton<IMessageDeduplicationStore, InMemoryMessageDeduplicationStore>();
    builder.Services.AddSingleton<ILatestDeviceStateStore, InMemoryLatestDeviceStateStore>();
    builder.Services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>();
    builder.Services.AddSingleton<ITelemetryTimeSeriesStore, InMemoryTelemetryTimeSeriesStore>();
    builder.Services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
    builder.Services.AddSingleton<ICommandHistoryStore, InMemoryCommandHistoryStore>();
    builder.Services.AddSingleton<ICommandStore, InMemoryCommandStore>();
    builder.Services.AddSingleton<IBatchCommandStore, InMemoryBatchCommandStore>();
    builder.Services.AddSingleton<IRuleStore, InMemoryRuleStore>();
    builder.Services.AddSingleton<IRuleEvaluationStateStore, InMemoryRuleEvaluationStateStore>();
    builder.Services.AddSingleton<IAlarmStore, InMemoryAlarmStore>();
    builder.Services.AddSingleton<IApiClientStore, InMemoryApiClientStore>();
    builder.Services.AddSingleton<IApiAccessTokenStore, InMemoryApiAccessTokenStore>();
    builder.Services.AddSingleton<IWebhookSubscriptionStore, InMemoryWebhookSubscriptionStore>();
    builder.Services.AddSingleton<IWebhookDeliveryStore, InMemoryWebhookDeliveryStore>();
    builder.Services.AddSingleton<IDataSinkSubscriptionStore, InMemoryDataSinkSubscriptionStore>();
    builder.Services.AddSingleton<IDataSinkDeliveryStore, InMemoryDataSinkDeliveryStore>();
    builder.Services.AddSingleton<IFleetStore, InMemoryFleetStore>();
    builder.Services.AddSingleton<IMaintenanceStore, InMemoryMaintenanceStore>();
    builder.Services.AddSingleton<IGatewayRuntimeStore, InMemoryGatewayRuntimeStore>();
    builder.Services.AddSingleton<ISolutionInstallationStore, InMemorySolutionInstallationStore>();
    builder.Services.AddSingleton<ISolutionPackageStore, InMemorySolutionPackageStore>();
    builder.Services.AddSingleton<IAssetStore, InMemoryAssetStore>();
    builder.Services.AddSingleton<IDeviceDiagnosticStore, InMemoryDeviceDiagnosticStore>();
    builder.Services.AddSingleton<IDeviceCommissioningStore, InMemoryDeviceCommissioningStore>();
    builder.Services.AddSingleton<IVideoStore, InMemoryVideoStore>();
    builder.Services.AddSingleton<IOperationsStore, InMemoryOperationsStore>();
}
else if (string.Equals(persistenceProvider, "PostgreSql", StringComparison.Ordinal))
{
    builder.Services.AddPostgreSqlPersistence(builder.Configuration);
}
else
    throw new UnreachableException($"Persistence provider catalog returned unsupported selectable provider {persistenceProvider}.");
builder.Services.AddScoped<ProductProfileService>();
builder.Services.AddScoped<ProductTemplateService>();
builder.Services.AddScoped<DeviceService>();
builder.Services.AddScoped<TenantService>();
builder.Services.AddScoped<TenantAccessService>();
builder.Services.AddScoped<IdentityDirectoryService>();
builder.Services.AddScoped<TenantDashboardService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<RequestSecurityService>();
builder.Services.AddScoped<AccessCatalogService>();
builder.Services.AddScoped<TelemetryIngestionService>();
builder.Services.AddScoped<DeviceShadowService>();
builder.Services.AddScoped<CommandService>();
builder.Services.AddScoped<CommandDispatcher>();
var workersEnabled = builder.Configuration.GetValue("Workers:Enabled", true);
var commandWorkerEnabled = workersEnabled
    && builder.Configuration.GetValue("Workers:CommandsEnabled", true);
var commandTransport = builder.Configuration["Commands:Transport"]
    ?? "Disabled";
if (string.Equals(commandTransport, "Simulator", StringComparison.OrdinalIgnoreCase))
{
    if (builder.Environment.IsProduction())
        throw new InvalidOperationException("Production WebApi cannot use Simulator command transport.");
    builder.Services.AddSingleton<ICommandTransport, SimulatorCommandTransport>();
}
else if (string.Equals(commandTransport, "Disabled", StringComparison.OrdinalIgnoreCase))
{
    if (commandWorkerEnabled)
        throw new InvalidOperationException(
            "Workers:CommandsEnabled=true requires a real command transport. "
            + "Disable the API command worker and run DeviceGateway.");
    builder.Services.AddSingleton<ICommandTransport, UnavailableCommandTransport>();
}
else
{
    throw new InvalidOperationException(
        $"Unsupported Commands:Transport={commandTransport}. Allowed values: Simulator, Disabled.");
}
builder.Services.AddScoped<ICommandResultNotificationHandler, PlatformCommandResultNotificationHandler>();
if (string.Equals(persistenceProvider, "PostgreSql", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddScoped<ICommandResultObserver, CommandOutboxObserver>();
else
{
    builder.Services.AddScoped<ICommandResultObserver, DirectCommandResultObserver>();
    builder.Services.AddScoped<ICommandStateCommitter, ObservingCommandStateCommitter>();
}
builder.Services.AddSingleton<IPlatformRealtimePublisher, SignalRPlatformRealtimePublisher>();
builder.Services.AddScoped<BackgroundActorResolver>();
builder.Services.AddScoped<ShadowApplicationService>();
builder.Services.AddScoped<GatewayOwnershipService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<SceneService>();
builder.Services.AddScoped<DeviceImportService>();
builder.Services.AddScoped<SavedTelemetryQueryService>();
builder.Services.AddScoped<PositionHistoryService>();
builder.Services.AddSingleton<INotificationTransport, NotificationTransport>();
builder.Services.AddScoped<RuleService>();
builder.Services.AddScoped<RuleEngine>();
builder.Services.AddScoped<AlarmService>();
builder.Services.AddScoped<IRuleCommandSink, RuleCommandSink>();
builder.Services.AddScoped<ApiClientService>();
builder.Services.AddScoped<WebhookService>();
builder.Services.AddScoped<DataSinkService>();
builder.Services.AddScoped<FleetService>();
builder.Services.AddScoped<MaintenanceService>();
builder.Services.AddScoped<MaintenanceRolloutService>();
builder.Services.AddScoped<SolutionInstallationService>();
builder.Services.AddScoped<SolutionPackageRegistrationService>();
builder.Services.AddScoped<AssetService>();
builder.Services.AddScoped<DeviceDiagnosticService>();
builder.Services.AddSingleton(new DataPipelineOptions());
builder.Services.AddSingleton<DataPipelineSampling>();
builder.Services.AddScoped<DataPipelineDiagnostics>();
builder.Services.AddScoped<DiscoveryCatalog>();
builder.Services.AddScoped<CalculationService>();
builder.Services.AddScoped<DeviceCommissioningService>();
builder.Services.AddScoped<VideoService>();
builder.Services.AddScoped<OperationsService>();
builder.Services.AddScoped<IAlarmLifecycleObserver, AlarmOperationsObserver>();
builder.Services.AddScoped<SolutionPackageInstaller>();
builder.Services.AddScoped<SolutionPackageRegistry>();
builder.Services.AddSingleton<IIntegrationSecretProtector, DataProtectionIntegrationSecretProtector>();
builder.Services.AddSingleton<IVideoSecretProtector, DataProtectionVideoSecretProtector>();
builder.Services.AddSingleton<IMediaNodeCatalog, ConfiguredMediaNodeCatalog>();
builder.Services.AddSingleton<IMediaNodeClient, HttpMediaNodeClient>();
builder.Services.AddSingleton<IWebhookTransport, HttpWebhookTransport>();
builder.Services.AddSingleton<IDataSinkConfigurationValidator, DataSinkConfigurationValidator>();
builder.Services.AddSingleton<IDataSinkTransport, ReliableDataSinkTransport>();
builder.Services.AddScoped<PlatformTelemetryObserver>();
if (string.Equals(persistenceProvider, "PostgreSql", StringComparison.Ordinal))
    builder.Services.AddScoped<ITelemetryMessageObserver, TelemetryOutboxObserver>();
else builder.Services.AddScoped<ITelemetryMessageObserver>(services => services.GetRequiredService<PlatformTelemetryObserver>());
if (workersEnabled)
{
    if (commandWorkerEnabled)
        builder.Services.AddHostedService<CommandDispatcherWorker>();
    builder.Services.AddHostedService<CommandDeadlineWorker>();
    builder.Services.AddHostedService<DriverDeploymentDeadlineWorker>();
    builder.Services.AddHostedService<MaintenanceRolloutWorker>();
    builder.Services.AddHostedService<DeviceImportWorker>();
    builder.Services.AddHostedService<SceneTriggerWorker>();
    builder.Services.AddHostedService<CalculationWorker>();
    builder.Services.AddHostedService<ShadowApplicationWorker>();
    builder.Services.AddHostedService<RealtimeSubscriptionRetentionWorker>();
    builder.Services.AddHostedService<SceneExecutionWorker>();
    builder.Services.AddHostedService<NotificationDeliveryWorker>();
    builder.Services.AddHostedService<WebhookDispatcherWorker>();
    builder.Services.AddHostedService<DataSinkDispatcherWorker>();
    builder.Services.AddHostedService<TelemetryRetentionWorker>();
    builder.Services.AddHostedService<DeviceDiagnosticRetentionWorker>();
    builder.Services.AddHostedService<VideoGrantRetentionWorker>();
    builder.Services.AddHostedService<AlarmEscalationWorker>();
    if (string.Equals(persistenceProvider, "PostgreSql", StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddScoped(services => new TelemetryObservationDispatcher(
            services.GetRequiredService<ITelemetryObservationStore>(), services.GetRequiredService<PlatformTelemetryObserver>(),
            services.GetRequiredService<TimeProvider>()));
        builder.Services.AddScoped<CommandObservationDispatcher>();
        builder.Services.AddHostedService<TelemetryObservationDispatcherWorker>();
        builder.Services.AddHostedService<CommandObservationDispatcherWorker>();
    }
}

var app = builder.Build();

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var security = context.RequestServices.GetRequiredService<RequestSecurityService>();
        var directory = context.RequestServices.GetRequiredService<IdentityDirectoryService>();
        await directory.ObserveAsync(security.GetActor(), context.RequestAborted);
    }

    await next(context);
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapPlatformHealth();
app.MapTenantEndpoints();
app.MapDashboardEndpoints();
app.MapVisualizationEndpoints();
app.MapLocationEndpoints();
app.MapGeofenceEndpoints();
app.MapDriverPackageEndpoints();
app.MapProductEndpoints();
app.MapDeviceEndpoints();
app.MapTelemetryEndpoints();
app.MapCalculationEndpoints();
app.MapSavedTelemetryQueryEndpoints();
app.MapCommandEndpoints();
app.MapRuleEndpoints();
app.MapSceneEndpoints();
app.MapIntegrationEndpoints();
app.MapNotificationEndpoints();
app.MapFleetEndpoints();
app.MapDeviceImportEndpoints();
app.MapMaintenanceEndpoints();
app.MapMaintenanceRolloutEndpoints();
app.MapOperationsEndpoints();
app.MapSolutionEndpoints();
app.MapAssetEndpoints();
app.MapDeviceDiagnosticEndpoints();
app.MapDataPipelineEndpoints();
app.MapShadowApplicationEndpoints();
app.MapGatewayOwnershipEndpoints();
app.MapDiscoveryEndpoints();
app.MapDeviceCommissioningEndpoints();
app.MapVideoEndpoints();
app.MapIncidentOperationsEndpoints();
app.MapHub<PlatformHub>("/hubs/platform", options =>
{
    options.CloseOnAuthenticationExpiration = true;
});

app.Run();

public partial class Program
{
}
