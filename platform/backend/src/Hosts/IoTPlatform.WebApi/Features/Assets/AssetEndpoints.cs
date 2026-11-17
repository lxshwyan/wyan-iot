using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Assets;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class AssetEndpoints
{
    public static IEndpointRouteBuilder MapAssetEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/assets").WithTags("Assets");

        group.MapGet("/catalogue", GetCatalogueAsync).WithName("GetAssetCatalogue");
        group.MapPost("/nodes", CreateNodeAsync).WithName("CreateAssetNode");
        group.MapPut("/nodes/{nodeId:guid}", UpdateNodeAsync).WithName("UpdateAssetNode");
        group.MapDelete("/nodes/{nodeId:guid}", DeleteNodeAsync).WithName("DeleteAssetNode");
        group.MapPut("/devices/{deviceId:guid}/placement", PlaceDeviceAsync).WithName("PlaceAssetDevice");
        group.MapDelete("/devices/{deviceId:guid}/placement", RemovePlacementAsync).WithName("RemoveAssetDevicePlacement");
        group.MapGet("/imports", ListImportsAsync).WithName("ListAssetImports");
        group.MapPost("/imports/preview", PreviewImportAsync).WithName("PreviewAssetImport");
        group.MapPost("/imports/{planId:guid}/commit", CommitImportAsync).WithName("CommitAssetImport");
        return endpoints;
    }

    private static async Task<IResult> GetCatalogueAsync(
        Guid tenantId,
        HttpContext context,
        AssetService assets,
        DeviceService devices,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(
            context, tenantId, PlatformActions.AssetsRead, "asset-node", cancellationToken: cancellationToken);
        var snapshot = await assets.LoadAsync(tenantId, cancellationToken);
        var tenantDevices = await devices.ListAsync(tenantId, cancellationToken);
        return Results.Ok(ToCatalogueResponse(snapshot, tenantDevices));
    }

    private static async Task<IResult> CreateNodeAsync(
        CreateAssetNodeRequest request,
        HttpContext context,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.AssetsManage, "asset-node", cancellationToken: cancellationToken);
        var kind = ParseKind(request.Kind);
        var node = await assets.CreateNodeAsync(
            request.TenantId, request.ExpectedCatalogueRevision, request.ParentId, kind,
            request.Code, request.Name, request.Description, request.RackUnits, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.AssetsManage, "asset-node", node.Id,
            $"asset node created: {node.Kind}/{node.Code}", cancellationToken);
        return Results.Created($"/api/v1/assets/nodes/{node.Id}", ToNodeResponse(node));
    }

    private static async Task<IResult> UpdateNodeAsync(
        Guid nodeId,
        UpdateAssetNodeRequest request,
        HttpContext context,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.AssetsManage, "asset-node", nodeId, cancellationToken);
        var node = await assets.UpdateNodeAsync(
            request.TenantId, nodeId, request.ExpectedNodeRevision, request.ExpectedCatalogueRevision,
            request.ParentId, request.Code, request.Name, request.Description, request.RackUnits, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.AssetsManage, "asset-node", node.Id,
            $"asset node updated: {node.Kind}/{node.Code}", cancellationToken);
        return Results.Ok(ToNodeResponse(node));
    }

    private static async Task<IResult> DeleteNodeAsync(
        Guid nodeId,
        Guid tenantId,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        HttpContext context,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, tenantId, PlatformActions.AssetsManage, "asset-node", nodeId, cancellationToken);
        await assets.DeleteNodeAsync(
            tenantId, nodeId, expectedNodeRevision, expectedCatalogueRevision, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, tenantId, PlatformActions.AssetsManage, "asset-node", nodeId,
            "asset node deleted", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> PlaceDeviceAsync(
        Guid deviceId,
        PlaceAssetDeviceRequest request,
        HttpContext context,
        AssetService assets,
        DeviceService devices,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.AssetsManage, "asset-placement", cancellationToken: cancellationToken);
        var device = await devices.GetRequiredAsync(request.TenantId, deviceId, cancellationToken);
        var placement = await assets.PlaceDeviceAsync(
            request.TenantId, deviceId, request.ExpectedCatalogueRevision,
            request.NodeId, request.StartUnit, request.UnitHeight, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.AssetsManage, "asset-placement", deviceId,
            $"device placement saved: {device.ExternalId}", cancellationToken);
        return Results.Ok(ToPlacementResponse(placement, device));
    }

    private static async Task<IResult> RemovePlacementAsync(
        Guid deviceId,
        Guid tenantId,
        long expectedPlacementRevision,
        long expectedCatalogueRevision,
        HttpContext context,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, tenantId, PlatformActions.AssetsManage, "asset-placement", cancellationToken: cancellationToken);
        await assets.RemovePlacementAsync(
            tenantId, deviceId, expectedPlacementRevision, expectedCatalogueRevision, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, tenantId, PlatformActions.AssetsManage, "asset-placement", deviceId,
            "device placement removed", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListImportsAsync(
        Guid tenantId,
        HttpContext context,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(
            context, tenantId, PlatformActions.AssetsRead, "asset-import", cancellationToken: cancellationToken);
        return Results.Ok((await assets.ListImportPlansAsync(tenantId, cancellationToken)).Select(ToImportPlanResponse));
    }

    private static async Task<IResult> PreviewImportAsync(
        PreviewAssetImportRequest request,
        HttpContext context,
        AssetService assets,
        DeviceService devices,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.AssetsManage, "asset-import", cancellationToken: cancellationToken);
        var tenantDevices = await devices.ListAsync(request.TenantId, cancellationToken);
        var deviceIds = tenantDevices.ToDictionary(item => item.ExternalId, item => item.Id, StringComparer.OrdinalIgnoreCase);
        var plan = await assets.PreviewImportAsync(
            request.TenantId,
            new AssetImportPackage(request.SchemaVersion, request.Nodes, request.Placements),
            deviceIds,
            cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.AssetsManage, "asset-import", plan.Id,
            $"asset import prepared: {plan.Nodes.Count} nodes/{plan.Placements.Count} placements", cancellationToken);
        return Results.Ok(ToImportPlanResponse(plan));
    }

    private static async Task<IResult> CommitImportAsync(
        Guid planId,
        Guid tenantId,
        HttpContext context,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, tenantId, PlatformActions.AssetsManage, "asset-import", cancellationToken: cancellationToken);
        var plan = await assets.CommitImportAsync(tenantId, planId, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, tenantId, PlatformActions.AssetsManage, "asset-import", plan.Id,
            $"asset import committed: {plan.Nodes.Count} nodes/{plan.Placements.Count} placements", cancellationToken);
        return Results.Ok(ToImportPlanResponse(plan));
    }

    private static AssetNodeKind ParseKind(string value)
    {
        if (!Enum.TryParse<AssetNodeKind>(value, true, out var kind) || !Enum.IsDefined(kind))
            throw new DomainRuleException("assets.kind_invalid", "资产节点类型无效。");
        return kind;
    }

    private static object ToCatalogueResponse(AssetCatalogueSnapshot snapshot, IReadOnlyList<Device> devices)
    {
        var deviceById = devices.ToDictionary(item => item.Id);
        return new
        {
            snapshot.TenantId,
            snapshot.Revision,
            nodes = snapshot.Nodes.Select(ToNodeResponse),
            placements = snapshot.Placements.Select(placement =>
                ToPlacementResponse(placement, deviceById.GetValueOrDefault(placement.DeviceId))),
            summary = new
            {
                sites = snapshot.Nodes.Count(item => item.Kind == AssetNodeKind.Site),
                rooms = snapshot.Nodes.Count(item => item.Kind == AssetNodeKind.Room),
                racks = snapshot.Nodes.Count(item => item.Kind == AssetNodeKind.Rack),
                placedDevices = snapshot.Placements.Count,
                unplacedDevices = Math.Max(0, devices.Count - snapshot.Placements.Count),
            },
        };
    }

    private static object ToNodeResponse(AssetNode node) => new
    {
        node.Id,
        node.TenantId,
        node.ParentId,
        kind = node.Kind.ToString(),
        node.Code,
        node.Name,
        node.Description,
        node.RackUnits,
        node.CreatedAt,
        node.UpdatedAt,
        node.Revision,
    };

    private static object ToPlacementResponse(AssetPlacement placement, Device? device) => new
    {
        placement.TenantId,
        placement.DeviceId,
        deviceName = device?.Name,
        deviceExternalId = device?.ExternalId,
        placement.NodeId,
        placement.StartUnit,
        placement.UnitHeight,
        placement.CreatedAt,
        placement.UpdatedAt,
        placement.Revision,
    };

    private static object ToImportPlanResponse(AssetImportPlan plan) => new
    {
        plan.Id,
        plan.TenantId,
        status = plan.Status.ToString(),
        plan.ExpectedCatalogueRevision,
        nodes = plan.Nodes.Select(item => new
        {
            action = item.Action.ToString(),
            node = ToNodeResponse(item.Node),
        }),
        placements = plan.Placements.Select(item => new
        {
            action = item.Action.ToString(),
            item.DeviceExternalId,
            placement = new
            {
                item.Placement.DeviceId,
                item.Placement.NodeId,
                item.Placement.StartUnit,
                item.Placement.UnitHeight,
            },
        }),
        createNodeCount = plan.Nodes.Count(item => item.Action == AssetImportAction.Create),
        preserveNodeCount = plan.Nodes.Count(item => item.Action == AssetImportAction.Preserve),
        createPlacementCount = plan.Placements.Count(item => item.Action == AssetImportAction.Create),
        preservePlacementCount = plan.Placements.Count(item => item.Action == AssetImportAction.Preserve),
        plan.CreatedAt,
        plan.ExpiresAt,
        plan.CompletedAt,
    };
}

internal sealed record CreateAssetNodeRequest(
    Guid TenantId,
    long ExpectedCatalogueRevision,
    Guid? ParentId,
    string Kind,
    string Code,
    string Name,
    string? Description,
    int? RackUnits);

internal sealed record UpdateAssetNodeRequest(
    Guid TenantId,
    long ExpectedNodeRevision,
    long ExpectedCatalogueRevision,
    Guid? ParentId,
    string Code,
    string Name,
    string? Description,
    int? RackUnits);

internal sealed record PlaceAssetDeviceRequest(
    Guid TenantId,
    long ExpectedCatalogueRevision,
    Guid NodeId,
    int? StartUnit,
    int? UnitHeight);

internal sealed record PreviewAssetImportRequest(
    Guid TenantId,
    string SchemaVersion,
    IReadOnlyList<AssetImportNodeRequest> Nodes,
    IReadOnlyList<AssetImportPlacementRequest> Placements);
