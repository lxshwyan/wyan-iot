using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.BuildingBlocks.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace IoTPlatform.WebApi;

internal static class OperationsEndpoints
{
    public static IEndpointRouteBuilder MapOperationsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/operations").WithTags("Operations");
        group.MapGet("/summary", GetSummaryAsync).WithName("GetOperationsSummary");
        group.MapGet("/drivers", GetDriversAsync).WithName("GetDriverInventory");
        return endpoints;
    }

    private static async Task<IResult> GetSummaryAsync(
        Guid tenantId, HttpContext context, ProductProfileService products, DeviceService devices,
        RuleService rules, AlarmService alarms, CommandService commands, ApiClientService clients,
        WebhookService webhooks, DataSinkService dataSinks, FleetService fleet, MaintenanceService maintenance,
        HealthCheckService healthChecks, IGatewayRuntimeStore gatewayRuntimeStore,
        TimeProvider timeProvider, ActivePersistenceProvider activePersistence,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "platform-operations", cancellationToken: cancellationToken);
        var productValues = await products.ListAsync(tenantId, cancellationToken);
        var deviceValues = await devices.ListAsync(tenantId, cancellationToken);
        var connectionValues = await devices.ListConnectionStatesAsync(tenantId, cancellationToken);
        var ruleValues = await rules.ListAsync(tenantId, cancellationToken);
        var activeAlarmCount = await alarms.CountActiveAsync(tenantId, cancellationToken);
        var commandValues = await commands.ListAsync(tenantId, null, null, 1000, cancellationToken);
        var batchValues = await commands.ListBatchesAsync(tenantId, 500, cancellationToken);
        var clientValues = await clients.ListAsync(tenantId, cancellationToken);
        var webhookValues = await webhooks.ListAsync(tenantId, cancellationToken);
        var deliveryValues = await webhooks.ListDeliveriesAsync(tenantId, null, 1000, cancellationToken);
        var dataSinkValues = await dataSinks.ListAsync(tenantId, cancellationToken);
        var dataSinkDeliveryValues = await dataSinks.ListDeliveriesAsync(tenantId, null, 1000, cancellationToken);
        var groupValues = await fleet.ListGroupsAsync(tenantId, cancellationToken);
        var taskValues = await maintenance.ListTasksAsync(tenantId, cancellationToken);
        var health = await healthChecks.CheckHealthAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        var gatewayReports = await gatewayRuntimeStore.ListActiveAsync(now.AddSeconds(-15), cancellationToken);
        var activeDeviceCount = deviceValues.Count(value => value.LifecycleStatus == DeviceLifecycleStatus.Active);
        var gatewayStatus = gatewayReports.Count > 0
            ? "Connected"
            : activeDeviceCount > 0 ? "RequiredMissing" : "NotRequired";
        var dependencies = health.Entries.Select(entry => (object)new
        {
            name = entry.Key,
            status = entry.Value.Status.ToString(),
            durationMs = Math.Round(entry.Value.Duration.TotalMilliseconds, 2),
            entry.Value.Description,
            error = entry.Value.Exception?.Message,
            tags = entry.Value.Tags.Order(),
        }).ToList();
        dependencies.Add(new
        {
            name = "device-gateway",
            status = gatewayStatus == "RequiredMissing" ? "Unhealthy" : gatewayStatus == "Connected" ? "Healthy" : "NotRequired",
            durationMs = 0d,
            description = gatewayReports.Count > 0
                ? $"{gatewayReports.Count} active gateway report(s)."
                : "No active DeviceGateway heartbeat.",
            error = gatewayStatus == "RequiredMissing" ? "Active devices require a running DeviceGateway." : null,
            tags = new[] { "ready", "device-path" },
        });
        return Results.Ok(new
        {
            capturedAt = now,
            resources = new
            {
                products = productValues.Count,
                publishedProducts = productValues.Count(value => value.Status == ProfileStatus.Published),
                devices = deviceValues.Count,
                activeDevices = activeDeviceCount,
                onlineDevices = connectionValues.Count(value => value.Connectivity == DeviceConnectivity.Online),
                offlineDevices = connectionValues.Count(value => value.Connectivity == DeviceConnectivity.Offline),
                groups = groupValues.Count,
                rules = ruleValues.Count,
                activeAlarms = activeAlarmCount,
                apiClients = clientValues.Count(value => value.Status == ApiClientStatus.Active),
                webhooks = webhookValues.Count(value => value.Status == WebhookStatus.Active),
                dataSinks = dataSinkValues.Count(value => value.Status == DataSinkStatus.Active),
                maintenanceTasks = taskValues.Count,
            },
            queues = new
            {
                acceptedCommands = commandValues.Count(value => value.Status == DeviceCommandStatus.Accepted),
                runningCommands = commandValues.Count(value => !value.IsTerminal && value.Status != DeviceCommandStatus.Accepted),
                failedCommands = commandValues.Count(value => value.IsTerminal && value.Status is not DeviceCommandStatus.Succeeded and not DeviceCommandStatus.Cancelled),
                commandBatches = batchValues.Count,
                pendingWebhooks = deliveryValues.Count(value => value.Status == WebhookDeliveryStatus.Pending),
                deadLetterWebhooks = deliveryValues.Count(value => value.Status == WebhookDeliveryStatus.DeadLetter),
                pendingDataSinks = dataSinkDeliveryValues.Count(value => value.Status == DataSinkDeliveryStatus.Pending),
                deadLetterDataSinks = dataSinkDeliveryValues.Count(value => value.Status == DataSinkDeliveryStatus.DeadLetter),
            },
            dependencies,
            gateways = gatewayReports.Select(report => new
            {
                report.GatewayId,
                report.StartedAt,
                report.HeartbeatAt,
                report.DriverUpdatesEnabled,
                report.DriverUpdateTenantIds,
                manifestCount = report.Manifests.Count,
                instanceCount = report.Instances.Count,
                faultedInstances = report.Instances.Count(instance => instance.State == "Faulted"),
                report.Host,
            }),
            persistence = new
            {
                active = ToPersistenceDescriptor(activePersistence.Descriptor),
                providers = PersistenceProviderCatalog.All.Select(ToPersistenceDescriptor),
                policy = "只有 selectable=true 且通过对应契约测试的适配器可以在启动配置中选择。",
            },
            gatewayStatus,
            readiness = health.Status == HealthStatus.Healthy && gatewayStatus != "RequiredMissing"
                ? "Healthy"
                : "Degraded",
            boundedWindows = new { commands = 1000, batches = 500, alarms = 1000, webhookDeliveries = 1000, dataSinkDeliveries = 1000 },
        });
    }

    private static object ToPersistenceDescriptor(PersistenceProviderDescriptor provider) => new
    {
        provider.Id,
        provider.DisplayName,
        provider.EngineFamily,
        certification = provider.Certification.ToString(),
        provider.Selectable,
        provider.TestedVersion,
        provider.CompatibilityContract,
        provider.RequiredEvidence,
    };

    private static async Task<IResult> GetDriversAsync(
        Guid tenantId, HttpContext context, ProductProfileService products, DeviceService devices,
        IGatewayRuntimeStore gatewayRuntimeStore, TimeProvider timeProvider,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "driver", cancellationToken: cancellationToken);
        var profiles = await products.ListAsync(tenantId, cancellationToken);
        var allDevices = await devices.ListAsync(tenantId, cancellationToken);
        var reports = await gatewayRuntimeStore.ListActiveAsync(timeProvider.GetUtcNow().AddSeconds(-15), cancellationToken);
        var manifests = reports.SelectMany(report => report.Manifests).ToArray();
        var reportedInstances = reports
            .SelectMany(report => report.Instances.Select(instance => (report.GatewayId, Instance: instance)))
            .ToArray();
        var instances = reportedInstances.Select(value => value.Instance).ToArray();
        var catalog = manifests
            .GroupBy(manifest => $"{manifest.DriverId.ToLowerInvariant()}@{manifest.Version}", StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(manifest => manifest.DriverId, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(manifest => manifest.Version, StringComparer.Ordinal)
            .Select(manifest => new
            {
                manifest.DriverId,
                manifest.Version,
                manifest.PlatformContractRange,
                manifest.Protocol,
                manifest.Vendor,
                models = manifest.Models ?? [],
                manifest.Capabilities,
                manifest.TransportTypes,
                manifest.TransportConfigSchema,
                manifest.DeviceConfigSchema,
                manifest.IsolationMode,
                manifest.ResourceLimits,
                manifest.License,
                manifest.Support,
                manifest.Certification,
                gatewayIds = reports
                    .Where(report => report.Manifests.Any(value =>
                        string.Equals(value.DriverId, manifest.DriverId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(value.Version, manifest.Version, StringComparison.Ordinal)))
                    .Select(report => report.GatewayId)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray(),
            })
            .ToArray();
        var profileById = profiles.ToDictionary(profile => profile.Id);
        var deviceById = allDevices.ToDictionary(device => device.Id);
        var declaredDriverIds = profiles.Select(profile => profile.DriverId);
        var installedDriverIds = manifests.Select(manifest => manifest.DriverId);
        var driverIds = declaredDriverIds.Concat(installedDriverIds).Distinct(StringComparer.OrdinalIgnoreCase);
        var values = driverIds.Select(driverId =>
        {
            var matchingProfiles = profiles.Where(profile => string.Equals(profile.DriverId, driverId, StringComparison.OrdinalIgnoreCase)).ToArray();
            var matchingManifests = manifests.Where(manifest => string.Equals(manifest.DriverId, driverId, StringComparison.OrdinalIgnoreCase)).ToArray();
            var matchingInstances = instances.Where(instance => string.Equals(instance.DriverId, driverId, StringComparison.OrdinalIgnoreCase)).ToArray();
            var matchingReportedInstances = reportedInstances
                .Where(value => string.Equals(value.Instance.DriverId, driverId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var matchingDevices = allDevices.Where(device => profileById.TryGetValue(device.ProductProfileId, out var profile)
                && string.Equals(profile.DriverId, driverId, StringComparison.OrdinalIgnoreCase)).ToArray();
            var runtimeRequiredDeviceCount = matchingDevices.Count(device =>
                device.ParentDeviceId is null
                && device.ConnectionMode == DeviceConnectionMode.DriverManaged);
            var ingressManagedDeviceCount = matchingDevices.Count(device =>
                device.ConnectionMode == DeviceConnectionMode.PlatformAuthenticated);
            var runtimeStatus = runtimeRequiredDeviceCount == 0 && ingressManagedDeviceCount > 0
                ? "IngressManaged"
                : matchingManifests.Length == 0
                    ? "Missing"
                    : matchingInstances.Any(instance => instance.State == "Faulted")
                        ? "Faulted"
                        : matchingInstances.Any(instance => instance.State == "Running")
                            ? "Running"
                            : "Available";
            return new
            {
                driverId,
                installedVersions = matchingManifests.Select(manifest => manifest.Version).Distinct(StringComparer.Ordinal).Order().ToArray(),
                protocols = matchingManifests.Select(manifest => manifest.Protocol).Distinct(StringComparer.Ordinal).Order().ToArray(),
                versionRanges = matchingProfiles.Select(profile => profile.DriverVersionRange).Distinct(StringComparer.Ordinal).Order().ToArray(),
                platformContractRanges = matchingProfiles.Select(profile => profile.PlatformContractRange).Distinct(StringComparer.Ordinal).Order().ToArray(),
                profileCount = matchingProfiles.Length,
                publishedProfileCount = matchingProfiles.Count(profile => profile.Status == ProfileStatus.Published),
                instanceCount = matchingInstances.Length,
                runningInstances = matchingInstances.Count(instance => instance.State == "Running"),
                failures = matchingInstances.Sum(instance => instance.Failures),
                timeouts = matchingInstances.Sum(instance => instance.Timeouts),
                lastError = matchingInstances.Select(instance => instance.LastError).FirstOrDefault(error => !string.IsNullOrWhiteSpace(error)),
                deviceCount = matchingDevices.Length,
                runtimeRequiredDeviceCount,
                ingressManagedDeviceCount,
                runtimeStatus,
                runtimeSource = runtimeStatus == "IngressManaged"
                    ? "MQTT/HTTP 认证接入"
                    : reports.Count > 0
                        ? string.Join(", ", reports.Select(report => report.GatewayId))
                        : "DeviceGateway 未上报",
                instances = matchingReportedInstances.Select(value =>
                {
                    deviceById.TryGetValue(value.Instance.DeviceId, out var device);
                    return new
                    {
                        value.Instance.InstanceId,
                        value.Instance.DeviceId,
                        deviceName = device?.Name,
                        externalId = device?.ExternalId,
                        value.GatewayId,
                        value.Instance.DriverVersion,
                        value.Instance.State,
                        value.Instance.Operations,
                        value.Instance.Failures,
                        value.Instance.Timeouts,
                        value.Instance.DroppedPushMessages,
                        value.Instance.ActiveOperations,
                        value.Instance.StartedAt,
                        value.Instance.LastError,
                    };
                }).OrderBy(value => value.deviceName ?? value.externalId ?? value.DeviceId.ToString()).ToArray(),
            };
        }).OrderBy(value => value.driverId).ToArray();
        return Results.Ok(new
        {
            drivers = values,
            catalog,
            gatewayReporting = reports.Count > 0,
            gateways = reports.Select(report => new
            {
                report.GatewayId,
                report.StartedAt,
                report.HeartbeatAt,
                report.DriverUpdatesEnabled,
                report.DriverUpdateTenantIds,
                manifestCount = report.Manifests.Count,
                instanceCount = report.Instances.Count,
            }),
            note = reports.Count > 0
                ? "轮询/控制驱动状态来自 DeviceGateway 持久心跳；主动上报设备由 MQTT/HTTP 接入状态管理。超过 15 秒未上报的网关视为离线。"
                : "没有活动的 DeviceGateway 心跳。主动上报设备仍由 MQTT/HTTP 接入管理；Profile 声明不代表轮询驱动已经安装。",
        });
    }
}
