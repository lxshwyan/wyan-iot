using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Assets;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Video;
using IoTPlatform.Modules.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public static class PostgreSqlServiceCollectionExtensions
{
    public static IServiceCollection AddPostgreSqlPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = new PostgreSqlOptions(
            configuration.GetConnectionString("PlatformDatabase") ?? string.Empty,
            configuration.GetValue("Persistence:CommandTimeoutSeconds", 30)).Validate();

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ISqlSugarClient>(_ => PostgreSqlClientFactory.Create(options));
        services.AddScoped<IPlatformDocumentStore, PostgreSqlPlatformDocumentStore>();
        services.AddScoped<IExecutionLeaseClock, PostgreSqlExecutionLeaseClock>();
        services.AddScoped<IProductProfileStore, PostgreSqlProductProfileStore>();
        services.AddScoped<IProductTemplateStore, PostgreSqlProductTemplateStore>();
        services.AddScoped<IDeviceStore, PostgreSqlDeviceStore>();
        services.AddScoped<IDeviceCredentialStore, PostgreSqlDeviceCredentialStore>();
        services.AddScoped<IDeviceConnectionStateStore, PostgreSqlDeviceConnectionStateStore>();
        services.AddScoped<ITenantAccessStore, PostgreSqlTenantAccessStore>();
        services.AddScoped<IIdentityDirectoryStore, PostgreSqlIdentityDirectoryStore>();
        services.AddScoped<ITenantDashboardStore, PostgreSqlTenantDashboardStore>();
        services.AddScoped<IVisualizationDashboardStore, PostgreSqlVisualizationDashboardStore>();
        services.AddScoped<IDeviceLocationStore, PostgreSqlDeviceLocationStore>();
        services.AddScoped<IAuditStore, PostgreSqlAuditStore>();
        services.AddScoped<ITelemetryWriteUnitOfWork, PostgreSqlTelemetryWriteUnitOfWork>();
        services.AddScoped<IMessageDeduplicationStore, PostgreSqlMessageDeduplicationStore>();
        services.AddScoped<ILatestDeviceStateStore, PostgreSqlLatestDeviceStateStore>();
        services.AddScoped<IDeviceShadowStore, PostgreSqlDeviceShadowStore>();
        services.AddScoped<ITelemetryTimeSeriesStore, PostgreSqlTelemetryTimeSeriesStore>();
        services.AddScoped<IDeviceEventStore, PostgreSqlDeviceEventStore>();
        services.AddScoped<ITelemetryObservationStore, PostgreSqlTelemetryObservationStore>();
        services.AddScoped<ICommandHistoryStore, PostgreSqlCommandHistoryStore>();
        services.AddScoped<ICommandStore, PostgreSqlCommandStore>();
        services.AddScoped<IBatchCommandStore, PostgreSqlBatchCommandStore>();
        services.AddScoped<ICommandObservationStore, PostgreSqlCommandObservationStore>();
        services.AddScoped<ICommandStateCommitter, PostgreSqlCommandStateCommitter>();
        services.AddScoped<IRuleStore, PostgreSqlRuleStore>();
        services.AddScoped<IRuleEvaluationStateStore, PostgreSqlRuleEvaluationStateStore>();
        services.AddScoped<IAlarmStore, PostgreSqlAlarmStore>();
        services.AddScoped<IApiClientStore, PostgreSqlApiClientStore>();
        services.AddScoped<IApiAccessTokenStore, PostgreSqlApiAccessTokenStore>();
        services.AddScoped<IWebhookSubscriptionStore, PostgreSqlWebhookSubscriptionStore>();
        services.AddScoped<IWebhookDeliveryStore, PostgreSqlWebhookDeliveryStore>();
        services.AddScoped<IDataSinkSubscriptionStore, PostgreSqlDataSinkSubscriptionStore>();
        services.AddScoped<IDataSinkDeliveryStore, PostgreSqlDataSinkDeliveryStore>();
        services.AddScoped<IFleetStore, PostgreSqlFleetStore>();
        services.AddScoped<IMaintenanceStore, PostgreSqlMaintenanceStore>();
        services.AddScoped<IGatewayRuntimeStore, PostgreSqlGatewayRuntimeStore>();
        services.AddScoped<ISolutionInstallationStore, PostgreSqlSolutionInstallationStore>();
        services.AddScoped<ISolutionPackageStore, PostgreSqlSolutionPackageStore>();
        services.AddScoped<IAssetStore, PostgreSqlAssetStore>();
        services.AddScoped<IDeviceDiagnosticStore, PostgreSqlDeviceDiagnosticStore>();
        services.AddScoped<IDeviceCommissioningStore, PostgreSqlDeviceCommissioningStore>();
        services.AddScoped<IVideoStore, PostgreSqlVideoStore>();
        services.AddScoped<IOperationsStore, PostgreSqlOperationsStore>();
        services.AddHealthChecks().AddCheck<PostgreSqlHealthCheck>(
            "postgresql",
            tags: ["ready"]);
        return services;
    }
}
