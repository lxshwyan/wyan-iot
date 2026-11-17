using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class FleetEndpoints
{
    public static IEndpointRouteBuilder MapFleetEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/fleet").WithTags("Fleet");

        group.MapGet("/groups", ListGroupsAsync).WithName("ListDeviceGroups");
        group.MapPost("/groups", CreateGroupAsync).WithName("CreateDeviceGroup");
        group.MapPut("/groups/{groupId:guid}", UpdateGroupAsync).WithName("UpdateDeviceGroup");
        group.MapPut("/groups/{groupId:guid}/members", ReplaceMembersAsync).WithName("ReplaceDeviceGroupMembers");
        group.MapGet("/groups/{groupId:guid}/devices", ResolveGroupDevicesAsync).WithName("ResolveDeviceGroupDevices");
        group.MapDelete("/groups/{groupId:guid}", DeleteGroupAsync).WithName("DeleteDeviceGroup");
        group.MapGet("/tags", ListTagsAsync).WithName("ListDeviceTags");
        group.MapPut("/devices/{deviceId:guid}/tags/{key}", UpsertTagAsync).WithName("UpsertDeviceTag");
        group.MapDelete("/devices/{deviceId:guid}/tags/{key}", RemoveTagAsync).WithName("RemoveDeviceTag");
        group.MapGet("/export", ExportAsync).WithName("ExportFleet");
        group.MapPost("/import", ImportAsync).WithName("ImportDevices");
        return endpoints;
    }

    private static async Task<IResult> ListGroupsAsync(
        Guid tenantId, HttpContext context, FleetService fleet, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device-group", cancellationToken: cancellationToken);
        return Results.Ok((await fleet.ListGroupsAsync(tenantId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> CreateGroupAsync(
        CreateGroupRequest request, HttpContext context, FleetService fleet, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "device-group", cancellationToken: cancellationToken);
        var created = await fleet.CreateGroupAsync(
            request.TenantId,
            request.ParentGroupId,
            request.Name,
            request.Description,
            cancellationToken: cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DevicesWrite, "device-group", created.Id, "device group created", cancellationToken);
        return Results.Created($"/api/v1/fleet/groups/{created.Id}", ToResponse(created));
    }

    private static async Task<IResult> UpdateGroupAsync(
        Guid groupId, Guid tenantId, UpdateGroupRequest request, HttpContext context, FleetService fleet,
        DeviceService devices, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device-group", groupId, cancellationToken);
        var available = request.DeviceIds is null ? null : (await devices.ListAsync(tenantId, cancellationToken)).Select(device => device.Id).ToHashSet();
        var updated = await fleet.UpdateConfigurationAsync(tenantId, groupId, request.ExpectedRevision, request.ParentGroupId, request.Name, request.Description, request.DeviceIds, available, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device-group", groupId, "device group updated", cancellationToken);
        return Results.Ok(ToResponse(updated));
    }

    private static async Task<IResult> ReplaceMembersAsync(
        Guid groupId, Guid tenantId, ReplaceGroupMembersRequest request, HttpContext context,
        FleetService fleet, DeviceService devices, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device-group", groupId, cancellationToken);
        var available = (await devices.ListAsync(tenantId, cancellationToken)).Select(device => device.Id).ToHashSet();
        var updated = await fleet.ReplaceMembersAsync(tenantId, groupId, request.ExpectedRevision, request.DeviceIds, available, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device-group", groupId, $"device group members replaced: {updated.DeviceIds.Count}", cancellationToken);
        return Results.Ok(ToResponse(updated));
    }

    private static async Task<IResult> DeleteGroupAsync(
        Guid groupId, Guid tenantId, HttpContext context, FleetService fleet, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device-group", groupId, cancellationToken);
        if (!await fleet.DeleteGroupAsync(tenantId, groupId, cancellationToken))
            throw new IoTPlatform.BuildingBlocks.Application.ResourceNotFoundException("fleet.group_not_found", "设备分组不存在。");
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device-group", groupId, "device group deleted", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ResolveGroupDevicesAsync(
        Guid groupId, Guid tenantId, bool? includeDescendants, HttpContext context, FleetService fleet,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device-group", groupId, cancellationToken);
        var deviceIds = await fleet.ResolveDeviceIdsAsync(tenantId, groupId, includeDescendants ?? true, cancellationToken);
        return Results.Ok(new { groupId, includeDescendants = includeDescendants ?? true, deviceIds = deviceIds.Order(), count = deviceIds.Count });
    }

    private static async Task<IResult> ListTagsAsync(
        Guid tenantId, Guid? deviceId, HttpContext context, FleetService fleet, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device-tag", deviceId, cancellationToken);
        return Results.Ok((await fleet.ListTagsAsync(tenantId, deviceId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> UpsertTagAsync(
        Guid deviceId, string key, Guid tenantId, UpsertTagRequest request, HttpContext context,
        FleetService fleet, DeviceService devices, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var tag = await fleet.UpsertTagAsync(tenantId, deviceId, key, request.Value, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device-tag", deviceId, $"tag upserted: {tag.Key}", cancellationToken);
        return Results.Ok(ToResponse(tag));
    }

    private static async Task<IResult> RemoveTagAsync(
        Guid deviceId, string key, Guid tenantId, HttpContext context, FleetService fleet,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", deviceId, cancellationToken);
        if (!await fleet.RemoveTagAsync(tenantId, deviceId, key, cancellationToken))
            throw new IoTPlatform.BuildingBlocks.Application.ResourceNotFoundException("fleet.tag_not_found", "设备标签不存在。");
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device-tag", deviceId, $"tag removed: {key}", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ExportAsync(
        Guid tenantId, HttpContext context, DeviceService devices, FleetService fleet,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "fleet-export", cancellationToken: cancellationToken);
        var allDevices = await devices.ListAsync(tenantId, cancellationToken);
        var groups = await fleet.ListGroupsAsync(tenantId, cancellationToken);
        var tags = await fleet.ListTagsAsync(tenantId, null, cancellationToken);
        return Results.Ok(new
        {
            schemaVersion = "1.0",
            tenantId,
            exportedAt = DateTimeOffset.UtcNow,
            devices = allDevices.Select(ToDeviceResponse),
            groups = groups.Select(ToResponse),
            tags = tags.Select(ToResponse),
        });
    }

    private static async Task<IResult> ImportAsync(
        BulkImportRequest request, HttpContext context, DeviceService devices, ProductProfileService profiles,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        if (request.Devices.Count is < 1 or > 1000)
            throw new DomainRuleException("fleet.import_size_invalid", "单次批量导入必须包含 1 到 1,000 台设备。");
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "fleet-import", cancellationToken: cancellationToken);
        var results = new List<object>(request.Devices.Count);
        var succeeded = 0;
        foreach (var item in request.Devices)
        {
            try
            {
                var profile = await profiles.GetRequiredAsync(request.TenantId, item.ProductProfileId, cancellationToken);
                if (profile.Status != ProfileStatus.Published)
                    throw new DomainRuleException("device.profile_not_published", "设备只能绑定已发布且未废弃的产品模型。");
                ProfileSchemaValidator.EnsureValidInstance(profile.TransportConfigSchema, item.TransportConfig, "device.transport_config_schema_violation");
                ProfileSchemaValidator.EnsureValidInstance(profile.DeviceConfigSchema, item.DeviceConfig, "device.config_schema_violation");
                DriverMappingValidator.Validate(profile, item.DeviceConfig);
                if (!Enum.TryParse<DeviceKind>(item.Kind, true, out var kind) || !Enum.IsDefined(kind))
                    throw new DomainRuleException("device.kind_invalid", "设备类型无效。");
                if (!Enum.TryParse<DeviceConnectionMode>(item.ConnectionMode, true, out var connectionMode) || !Enum.IsDefined(connectionMode))
                    throw new DomainRuleException("device.connection_mode_invalid", "设备连接模式无效。");
                var device = await devices.CreateAsync(new CreateDeviceCommand(
                    request.TenantId, item.ProductProfileId, item.ParentDeviceId, item.Name, item.ExternalId,
                    kind, item.TransportConfig, item.DeviceConfig, connectionMode), cancellationToken);
                succeeded++;
                results.Add(new { item.ExternalId, succeeded = true, deviceId = (Guid?)device.Id, errorCode = (string?)null, message = (string?)null });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var code = exception is DomainRuleException domain ? domain.ErrorCode : "fleet.import_item_failed";
                results.Add(new { item.ExternalId, succeeded = false, deviceId = (Guid?)null, errorCode = code, message = exception.Message });
            }
        }
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DevicesWrite, "fleet-import", null, $"device import completed: {succeeded}/{request.Devices.Count}", cancellationToken);
        return Results.Ok(new { total = request.Devices.Count, succeeded, failed = request.Devices.Count - succeeded, results });
    }

    private static object ToResponse(DeviceGroup group) => new
    {
        group.Id,
        group.TenantId,
        group.ParentGroupId,
        group.Name,
        group.Description,
        deviceIds = group.DeviceIds.Order(),
        memberCount = group.DeviceIds.Count,
        group.CreatedAt,
        group.UpdatedAt,
        group.Revision,
    };

    private static object ToResponse(DeviceTag tag) => new { tag.TenantId, tag.DeviceId, key = tag.Key, value = tag.Value, tag.UpdatedAt };

    private static object ToDeviceResponse(Device device) => new
    {
        device.Id,
        device.TenantId,
        device.ProductProfileId,
        device.ParentDeviceId,
        device.Name,
        device.ExternalId,
        kind = device.Kind.ToString(),
        lifecycleStatus = device.LifecycleStatus.ToString(),
        device.TransportConfig,
        device.DeviceConfig,
        device.Revision,
        device.ActivatedAt,
        device.DecommissionedAt,
        device.CreatedAt,
        connectionMode = device.ConnectionMode.ToString(),
    };
}

internal sealed record CreateGroupRequest(Guid TenantId, Guid? ParentGroupId, string Name, string? Description);
internal sealed record UpdateGroupRequest(long ExpectedRevision, Guid? ParentGroupId, string Name, string? Description, IReadOnlyCollection<Guid>? DeviceIds = null);
internal sealed record ReplaceGroupMembersRequest(long ExpectedRevision, IReadOnlyList<Guid> DeviceIds);
internal sealed record UpsertTagRequest(string Value);
internal sealed record BulkImportRequest(Guid TenantId, IReadOnlyList<BulkImportDeviceRequest> Devices);
internal sealed record BulkImportDeviceRequest(
    Guid ProductProfileId, Guid? ParentDeviceId, string Name, string ExternalId,
    string Kind = "Device", string TransportConfig = "{}", string DeviceConfig = "{}",
    string ConnectionMode = "PlatformAuthenticated");
