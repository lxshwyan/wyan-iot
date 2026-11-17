using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Devices;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Fleet;

namespace IoTPlatform.WebApi;

internal static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/devices").WithTags("Devices");

        group.MapGet("/search", async (
            Guid tenantId, string? search, Guid? productProfileId, Guid? groupId,
            string? connectivity, string? lifecycleStatus, string? kind, int? page, int? pageSize,
            HttpContext context, DeviceService service, FleetService fleet, TenantAccessService access,
            RequestSecurityService security, CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", cancellationToken: cancellationToken);
            var denied = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", cancellationToken);
            var connections = (await service.ListConnectionStatesAsync(tenantId, cancellationToken)).ToDictionary(state => state.DeviceId);
            HashSet<Guid>? included = groupId is { } selectedGroup
                ? (await fleet.ResolveDeviceIdsAsync(tenantId, selectedGroup, true, cancellationToken)).ToHashSet()
                : null;
            HashSet<Guid>? excluded = denied.ToHashSet();
            if (!string.IsNullOrWhiteSpace(connectivity))
            {
                var state = ParseEnum<DeviceConnectivity>(connectivity, "device.connectivity_invalid");
                if (state == DeviceConnectivity.Unknown)
                    excluded.UnionWith(connections.Values.Where(item => item.Connectivity != DeviceConnectivity.Unknown).Select(item => item.DeviceId));
                else
                {
                    var matches = connections.Values.Where(item => item.Connectivity == state).Select(item => item.DeviceId).ToHashSet();
                    if (included is null) included = matches;
                    else included.IntersectWith(matches);
                }
            }
            var filter = new DeviceListFilter(search, productProfileId,
                string.IsNullOrWhiteSpace(kind) ? null : ParseEnum<DeviceKind>(kind, "device.kind_invalid"),
                string.IsNullOrWhiteSpace(lifecycleStatus) ? null : ParseEnum<DeviceLifecycleStatus>(lifecycleStatus, "device.lifecycle_invalid"), included, excluded);
            var result = await service.SearchAsync(tenantId, filter, page ?? 1, pageSize ?? 10, cancellationToken);
            return Results.Ok(new
            {
                items = result.Items.Select(device => ToResponse(device, connections.GetValueOrDefault(device.Id))),
                result.Total,
                result.Page,
                result.PageSize
            });
        }).WithName("SearchDevices");

        group.MapGet("/", async (
            Guid tenantId,
            int? limit,
            string? cursor,
            HttpContext context,
            DeviceService service,
            TenantAccessService access,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DevicesRead,
                "device",
                cancellationToken: cancellationToken);
            var page = await service.ListPageAsync(tenantId, cursor, limit ?? 100, cancellationToken);
            var denied = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", cancellationToken);
            var connectionStates = (await service.ListConnectionStatesAsync(tenantId, cancellationToken))
                .ToDictionary(state => state.DeviceId);
            return Results.Ok(new
            {
                items = page.Items.Where(device => !denied.Contains(device.Id)).Select(device => ToResponse(
                    device,
                    connectionStates.GetValueOrDefault(device.Id))),
                page.NextCursor,
                page.HasMore
            });
        }).WithName("ListDevices");

        group.MapGet("/{id:guid}", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DevicesRead,
                "device",
                id,
                cancellationToken);
            var device = await service.GetRequiredAsync(tenantId, id, cancellationToken);
            return Results.Ok(ToResponse(
                device,
                await service.GetConnectionStateAsync(tenantId, id, cancellationToken)));
        }).WithName("GetDevice");

        group.MapGet("/{id:guid}/children", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DevicesRead,
                "device",
                id,
                cancellationToken);
            await service.GetRequiredAsync(tenantId, id, cancellationToken);
            return Results.Ok((await service.ListChildrenAsync(tenantId, id, cancellationToken))
                .Select(device => ToResponse(device)));
        }).WithName("ListChildDevices");

        group.MapPost("/", async (
            CreateDeviceRequest request,
            DiscoveryCatalog discovery,
            HttpContext context,
            ProductProfileService productProfiles,
            DeviceService devices,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.DevicesWrite,
                "device",
                cancellationToken: cancellationToken);
            await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                request.ProductProfileId,
                cancellationToken);
            var profile = await productProfiles.GetRequiredAsync(
                request.TenantId,
                request.ProductProfileId,
                cancellationToken);
            EnsurePublished(profile);
            ValidateDeviceConfiguration(profile, request.TransportConfig, request.DeviceConfig);
            DeviceDiscovery? candidate = null;
            if (request.DiscoveryId is { } discoveryId)
            {
                candidate = await discovery.RequiredAsync(request.TenantId, discoveryId, cancellationToken);
                await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DiagnosticsRead, "device", candidate.SourceDeviceId, cancellationToken);
                await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesRead, "device", candidate.SourceDeviceId, cancellationToken);
                if (!string.Equals(candidate.ExternalId, request.ExternalId.Trim(), StringComparison.OrdinalIgnoreCase) || profile.DriverId != candidate.DriverId)
                    throw new DomainRuleException("discovery.identity_mismatch", "发现候选的设备标识或接入驱动不匹配。");
            }
            var device = await devices.CreateAsync(
                new CreateDeviceCommand(
                    request.TenantId,
                    request.ProductProfileId,
                    request.ParentDeviceId,
                    request.Name,
                    request.ExternalId,
                    ParseEnum<DeviceKind>(request.Kind, "device.kind_invalid"),
                    request.TransportConfig,
                    request.DeviceConfig,
                    ParseEnum<DeviceConnectionMode>(
                        request.ConnectionMode,
                        "device.connection_mode_invalid"), candidate?.Id),
                cancellationToken);
            if (candidate is not null) await discovery.RegisterAsync(candidate, device.Id, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                device.TenantId,
                PlatformActions.DevicesWrite,
                "device",
                device.Id,
                "device registered",
                cancellationToken);
            return Results.Created($"/api/v1/devices/{device.Id}", ToResponse(device));
        }).WithName("CreateDevice");

        group.MapPut("/{id:guid}/configuration", async (
            Guid id,
            Guid tenantId,
            ReplaceDeviceConfigurationRequest request,
            HttpContext context,
            DeviceService service,
            ProductProfileService products,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            var existing = await service.GetRequiredAsync(tenantId, id, cancellationToken);
            var profile = await products.GetRequiredAsync(
                tenantId,
                request.ProductProfileId ?? existing.ProductProfileId,
                cancellationToken);
            if (profile.Id != existing.ProductProfileId) EnsurePublished(profile);
            ValidateDeviceConfiguration(profile, request.TransportConfig, request.DeviceConfig);
            var device = await service.ReplaceConfigurationAsync(
                tenantId,
                id,
                request.ExpectedRevision,
                request.Name,
                request.TransportConfig,
                request.DeviceConfig,
                cancellationToken,
                profile.Id);
            await RecordChangeAsync(context, actor, device, security, "device configuration updated", cancellationToken);
            return Results.Ok(ToResponse(device));
        }).WithName("ReplaceDeviceConfiguration");

        group.MapPost("/{id:guid}/profile", async (
            Guid id,
            Guid tenantId,
            BindDeviceProfileRequest request,
            HttpContext context,
            ProductProfileService products,
            DeviceService devices,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            var profile = await products.GetRequiredAsync(tenantId, request.ProductProfileId, cancellationToken);
            EnsurePublished(profile);
            var existing = await devices.GetRequiredAsync(tenantId, id, cancellationToken);
            ValidateDeviceConfiguration(profile, existing.TransportConfig, existing.DeviceConfig);
            var device = await devices.BindProfileAsync(
                tenantId,
                id,
                request.ExpectedRevision,
                request.ProductProfileId,
                cancellationToken);
            await RecordChangeAsync(context, actor, device, security, "device profile changed", cancellationToken);
            return Results.Ok(ToResponse(device));
        }).WithName("BindDeviceProfile");

        group.MapGet("/{id:guid}/readiness", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            DeviceService devices,
            ProductProfileService profiles,
            IGatewayRuntimeStore gatewayRuntime,
            TimeProvider timeProvider,
            RequestSecurityService security,
            GatewayOwnershipService ownership,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DevicesRead,
                "device",
                id,
                cancellationToken);
            return Results.Ok(await BuildActivationReadinessAsync(
                await devices.GetRequiredAsync(tenantId, id, cancellationToken),
                devices,
                profiles,
                gatewayRuntime,
                timeProvider,
                cancellationToken, OwnershipEnabled(configuration) ? ownership : null));
        }).WithName("GetDeviceActivationReadiness");

        group.MapPost("/{id:guid}/activate", async (
            Guid id,
            Guid tenantId,
            DeviceRevisionRequest request,
            HttpContext context,
            DeviceService devices,
            ProductProfileService profiles,
            IGatewayRuntimeStore gatewayRuntime,
            TimeProvider timeProvider,
            RequestSecurityService security,
            GatewayOwnershipService ownership,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var actor = await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            var existing = await devices.GetRequiredAsync(tenantId, id, cancellationToken);
            if (existing.ConnectionMode == DeviceConnectionMode.DriverManaged)
            {
                await EnsureDriverReadyAsync(
                    existing,
                    devices,
                    profiles,
                    gatewayRuntime,
                    timeProvider,
                    cancellationToken, OwnershipEnabled(configuration) ? ownership : null);
            }

            var device = await devices.ActivateAsync(
                tenantId,
                id,
                request.ExpectedRevision,
                cancellationToken);
            await RecordChangeAsync(context, actor, device, security, "device activate", cancellationToken);
            return Results.Ok(ToResponse(device));
        }).WithName("ActivateDevice");
        MapLifecycleAction(group, "disable", "DisableDevice", static (service, tenantId, id, revision, token) =>
            service.DisableAsync(tenantId, id, revision, token));
        MapLifecycleAction(group, "decommission", "DecommissionDevice", static (service, tenantId, id, revision, token) =>
            service.DecommissionAsync(tenantId, id, revision, token));

        group.MapPost("/{id:guid}/credentials", async (
            Guid id,
            Guid tenantId,
            IssueDeviceCredentialRequest request,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            var issued = await service.IssueCredentialAsync(
                tenantId,
                id,
                ParseEnum<DeviceCredentialType>(request.Type, "device.credential_type_invalid"),
                request.KeyId,
                request.ExpiresAt,
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.DevicesWrite,
                "device-credential",
                issued.Credential.Id,
                "device credential issued",
                cancellationToken);
            return Results.Created(
                $"/api/v1/devices/{id}/credentials/{issued.Credential.Id}",
                new IssuedDeviceCredentialResponse(ToResponse(issued.Credential), issued.Secret));
        }).WithName("IssueDeviceCredential");

        group.MapGet("/{id:guid}/credentials", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            await service.GetRequiredAsync(tenantId, id, cancellationToken);
            return Results.Ok((await service.ListCredentialsAsync(tenantId, id, cancellationToken)).Select(ToResponse));
        }).WithName("ListDeviceCredentials");

        group.MapPost("/{id:guid}/credentials/{credentialId:guid}/revoke", async (
            Guid id,
            Guid credentialId,
            Guid tenantId,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            var credential = await service.RevokeCredentialAsync(
                tenantId,
                id,
                credentialId,
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.DevicesWrite,
                "device-credential",
                credential.Id,
                "device credential revoked",
                cancellationToken);
            return Results.Ok(ToResponse(credential));
        }).WithName("RevokeDeviceCredential");

        group.MapGet("/{id:guid}/connection", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DevicesRead,
                "device",
                id,
                cancellationToken);
            var state = await service.GetConnectionStateAsync(tenantId, id, cancellationToken);
            return Results.Ok(new DeviceConnectionStateResponse(
                state.TenantId,
                state.DeviceId,
                state.Connectivity.ToString(),
                state.SessionId,
                state.LastSeenAt,
                state.UpdatedAt,
                state.Version));
        }).WithName("GetDeviceConnectionState");

        return endpoints;
    }

    private static void MapLifecycleAction(
        RouteGroupBuilder group,
        string action,
        string endpointName,
        Func<DeviceService, Guid, Guid, long, CancellationToken, ValueTask<Device>> execute)
    {
        group.MapPost($"/{{id:guid}}/{action}", async (
            Guid id,
            Guid tenantId,
            DeviceRevisionRequest request,
            HttpContext context,
            DeviceService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await AuthorizeWriteAsync(context, tenantId, id, security, cancellationToken);
            var device = await execute(service, tenantId, id, request.ExpectedRevision, cancellationToken);
            await RecordChangeAsync(
                context,
                actor,
                device,
                security,
                $"device {action}",
                cancellationToken);
            return Results.Ok(ToResponse(device));
        }).WithName(endpointName);
    }

    private static ValueTask<ActorPrincipal> AuthorizeWriteAsync(
        HttpContext context,
        Guid tenantId,
        Guid deviceId,
        RequestSecurityService security,
        CancellationToken cancellationToken) =>
        security.AuthorizeAsync(
            context,
            tenantId,
            PlatformActions.DevicesWrite,
            "device",
            deviceId,
            cancellationToken);

    private static ValueTask RecordChangeAsync(
        HttpContext context,
        ActorPrincipal actor,
        Device device,
        RequestSecurityService security,
        string summary,
        CancellationToken cancellationToken) =>
        security.RecordSucceededAsync(
            context,
            actor,
            device.TenantId,
            PlatformActions.DevicesWrite,
            "device",
            device.Id,
            summary,
            cancellationToken);

    private static void EnsurePublished(ProductProfile profile)
    {
        if (profile.Status != ProfileStatus.Published)
        {
            throw new DomainRuleException(
                "device.profile_not_published",
                "设备只能新绑定当前已发布、未废弃的 ProfileVersion。");
        }
    }

    internal static bool OwnershipEnabled(IConfiguration configuration) => configuration.GetValue("Gateway:EnforceOwnership",
        string.Equals(configuration["Persistence:Provider"], "PostgreSql", StringComparison.OrdinalIgnoreCase));

    private static async ValueTask EnsureDriverReadyAsync(
        Device device,
        DeviceService devices,
        ProductProfileService profiles,
        IGatewayRuntimeStore gatewayRuntime,
        TimeProvider timeProvider,
        CancellationToken cancellationToken, GatewayOwnershipService? ownership = null)
    {
        var driverHost = device;
        var depth = 0;
        while (driverHost.ParentDeviceId is { } parentId)
        {
            driverHost = await devices.GetRequiredAsync(device.TenantId, parentId, cancellationToken);
            depth++;
            if (depth > DeviceService.MaximumTopologyDepth)
                throw new DomainRuleException("device.topology_depth_exceeded", "设备拓扑层级超过平台限制。");
        }

        if (driverHost.Id != device.Id && driverHost.LifecycleStatus != DeviceLifecycleStatus.Active)
        {
            throw new DomainRuleException(
                "device.parent_not_active",
                "启用子设备前必须先启用承载它的根网关设备。");
        }

        var profile = await profiles.GetRequiredAsync(
            device.TenantId,
            driverHost.ProductProfileId,
            cancellationToken);
        string? assignedGateway = null;
        if (ownership is not null)
        {
            var assignment = await ownership.AssignmentAsync(device.TenantId, driverHost.Id, cancellationToken);
            assignedGateway = assignment?.Read<DeviceGatewayAssignment>().GatewayId;
            if (assignedGateway is null || !await ownership.IsAuthorizedAsync(device.TenantId, assignedGateway, cancellationToken))
                throw new DomainRuleException("gateway.assignment_required", "请在设备概览选择采集网关后再激活。");
        }
        var reports = await gatewayRuntime.ListActiveAsync(
            timeProvider.GetUtcNow().AddSeconds(-15),
            cancellationToken);
        var available = reports.Where(report => assignedGateway is null || report.GatewayId == assignedGateway).SelectMany(report => report.Manifests).Any(manifest =>
            string.Equals(manifest.DriverId, profile.DriverId, StringComparison.OrdinalIgnoreCase)
            && DriverVersionRange.Matches(manifest.Version, profile.DriverVersionRange));
        if (!available)
        {
            throw new DomainRuleException(
                "device.driver_unavailable",
                $"没有活动的 DeviceGateway 提供 {profile.DriverId} {profile.DriverVersionRange} 驱动，设备不能启用。");
        }
    }

    internal static async ValueTask<DeviceActivationReadinessResponse> BuildActivationReadinessAsync(
        Device device,
        DeviceService devices,
        ProductProfileService profiles,
        IGatewayRuntimeStore gatewayRuntime,
        TimeProvider timeProvider,
        CancellationToken cancellationToken, GatewayOwnershipService? ownership = null)
    {
        var checks = new List<DeviceReadinessCheckResponse>();
        var now = timeProvider.GetUtcNow();
        var profile = await profiles.GetRequiredAsync(device.TenantId, device.ProductProfileId, cancellationToken);

        checks.Add(device.LifecycleStatus == DeviceLifecycleStatus.Decommissioned
            ? Failed("lifecycle", "设备生命周期", "device.decommissioned_immutable", "设备已经退役，不能再次激活。", "replace-device")
            : Passed("lifecycle", "设备生命周期", $"当前状态为 {device.LifecycleStatus}，允许执行激活检查。"));
        checks.Add(new DeviceReadinessCheckResponse(
            "profile",
            "产品 Profile",
            "Passed",
            $"已绑定 {profile.Name} V{profile.Version}（{profile.DriverId} {profile.DriverVersionRange}）。",
            null,
            null));

        try
        {
            ValidateDeviceConfiguration(profile, device.TransportConfig, device.DeviceConfig);
            checks.Add(Passed("configuration", "设备配置", "传输配置和设备配置符合已绑定 Profile Schema。"));
        }
        catch (DomainRuleException exception)
        {
            checks.Add(Failed("configuration", "设备配置", exception.ErrorCode, exception.Message, "edit-configuration"));
        }

        if (device.ConnectionMode == DeviceConnectionMode.PlatformAuthenticated && device.ParentDeviceId is null)
        {
            var credentials = await devices.ListCredentialsAsync(device.TenantId, device.Id, cancellationToken);
            var activeCredentials = credentials.Count(credential => credential.IsActive(now));
            checks.Add(activeCredentials > 0
                ? Passed("credential", "设备凭证", $"已有 {activeCredentials} 个有效凭证。")
                : Failed("credential", "设备凭证", "device.credential_required", "主动上报设备需要至少一个有效凭证。", "issue-credential"));
        }
        else
        {
            checks.Add(NotRequired(
                "credential",
                "设备凭证",
                device.ParentDeviceId is not null ? "子设备继承父网关认证边界。" : "网关采集设备不使用平台设备凭证。"));
        }

        if (device.ConnectionMode == DeviceConnectionMode.DriverManaged)
        {
            var driverHost = device;
            var depth = 0;
            while (driverHost.ParentDeviceId is { } parentId)
            {
                driverHost = await devices.GetRequiredAsync(device.TenantId, parentId, cancellationToken);
                depth++;
                if (depth > DeviceService.MaximumTopologyDepth)
                {
                    checks.Add(Failed("topology", "设备拓扑", "device.topology_depth_exceeded", "设备拓扑层级超过平台限制。", "edit-topology"));
                    return new DeviceActivationReadinessResponse(device.Id, false, now, checks);
                }
            }

            if (driverHost.Id != device.Id && driverHost.LifecycleStatus != DeviceLifecycleStatus.Active)
            {
                checks.Add(Failed("topology", "父网关", "device.parent_not_active", "承载该设备的根网关尚未激活。", "activate-parent"));
            }
            else
            {
                checks.Add(Passed("topology", "设备拓扑", driverHost.Id == device.Id ? "设备由自身驱动实例承载。" : $"根网关 {driverHost.Name} 已激活。"));
            }

            var driverProfile = await profiles.GetRequiredAsync(device.TenantId, driverHost.ProductProfileId, cancellationToken);
            string? assignedGateway = null;
            if (ownership is not null)
            {
                assignedGateway = (await ownership.AssignmentAsync(device.TenantId, driverHost.Id, cancellationToken))?.Read<DeviceGatewayAssignment>().GatewayId;
                checks.Add(assignedGateway is not null && await ownership.IsAuthorizedAsync(device.TenantId, assignedGateway, cancellationToken)
                    ? Passed("assignment", "采集归属", assignedGateway)
                    : Failed("assignment", "采集归属", "gateway.assignment_required", "请选择采集网关。", "assign-gateway"));
            }
            var reports = await gatewayRuntime.ListActiveAsync(now.AddSeconds(-15), cancellationToken);
            var matches = reports.Where(report => assignedGateway is null || report.GatewayId == assignedGateway)
                .SelectMany(report => report.Manifests.Select(manifest => (report.GatewayId, Manifest: manifest)))
                .Where(value => string.Equals(value.Manifest.DriverId, driverProfile.DriverId, StringComparison.OrdinalIgnoreCase)
                    && DriverVersionRange.Matches(value.Manifest.Version, driverProfile.DriverVersionRange))
                .ToArray();
            checks.Add(matches.Length > 0
                ? Passed(
                    "driver",
                    "网关与驱动",
                    $"{string.Join(", ", matches.Select(value => value.GatewayId).Distinct(StringComparer.Ordinal))} 提供 {driverProfile.DriverId} {string.Join(", ", matches.Select(value => value.Manifest.Version).Distinct(StringComparer.Ordinal))}。")
                : Failed(
                    "driver",
                    "网关与驱动",
                    "device.driver_unavailable",
                    $"没有活动的 DeviceGateway 提供 {driverProfile.DriverId} {driverProfile.DriverVersionRange}。",
                    "start-gateway"));
        }
        else
        {
            checks.Add(NotRequired("topology", "设备拓扑", "主动上报路径不需要平台驱动实例。"));
            checks.Add(NotRequired("driver", "网关与驱动", "主动上报由 MQTT/HTTP 接入服务处理。"));
        }

        return new DeviceActivationReadinessResponse(
            device.Id,
            checks.All(check => check.Status != "Failed"),
            now,
            checks);
    }

    private static DeviceReadinessCheckResponse Passed(string key, string label, string message) =>
        new(key, label, "Passed", message, null, null);

    private static DeviceReadinessCheckResponse NotRequired(string key, string label, string message) =>
        new(key, label, "NotRequired", message, null, null);

    private static DeviceReadinessCheckResponse Failed(
        string key,
        string label,
        string errorCode,
        string message,
        string action) =>
        new(key, label, "Failed", message, errorCode, action);

    private static void ValidateDeviceConfiguration(
        ProductProfile profile,
        string transportConfig,
        string deviceConfig)
    {
        ProfileSchemaValidator.EnsureValidInstance(
            profile.TransportConfigSchema,
            transportConfig,
            "device.transport_config_schema_violation");
        ProfileSchemaValidator.EnsureValidInstance(
            profile.DeviceConfigSchema,
            deviceConfig,
            "device.config_schema_violation");
        DriverMappingValidator.Validate(profile, deviceConfig);
    }

    private static T ParseEnum<T>(string value, string code)
        where T : struct, Enum
    {
        if (!Enum.TryParse<T>(value, true, out var result) || !Enum.IsDefined(result))
        {
            throw new DomainRuleException(code, $"{typeof(T).Name} 值无效。");
        }

        return result;
    }

    private static DeviceResponse ToResponse(Device device, DeviceConnectionState? connectionState = null) =>
        new(
            device.Id,
            device.TenantId,
            device.ProductProfileId,
            device.ParentDeviceId,
            device.Name,
            device.ExternalId,
            device.CreatedAt,
            device.Kind.ToString(),
            device.LifecycleStatus.ToString(),
            device.TransportConfig,
            device.DeviceConfig,
            device.Revision,
            device.ActivatedAt,
            device.DecommissionedAt,
            device.ConnectionMode.ToString(),
            connectionState?.Connectivity.ToString() ?? DeviceConnectivity.Unknown.ToString(),
            connectionState?.LastSeenAt);

    private static DeviceCredentialResponse ToResponse(DeviceCredential credential) =>
        new(
            credential.Id,
            credential.TenantId,
            credential.DeviceId,
            credential.Type.ToString(),
            credential.KeyId,
            credential.Fingerprint,
            credential.Status.ToString(),
            credential.ExpiresAt,
            credential.RevokedAt,
            credential.CreatedAt);

    internal sealed record DeviceActivationReadinessResponse(
        Guid DeviceId,
        bool Ready,
        DateTimeOffset CapturedAt,
        IReadOnlyList<DeviceReadinessCheckResponse> Checks);

    internal sealed record DeviceReadinessCheckResponse(
        string Key,
        string Label,
        string Status,
        string Message,
        string? ErrorCode,
        string? Action);
}
