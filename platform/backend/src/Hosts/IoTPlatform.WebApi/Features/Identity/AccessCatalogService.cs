using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Assets;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class AccessCatalogService(
    ProductProfileService products,
    DeviceService devices,
    FleetService fleet,
    RuleService rules,
    AssetService assets, IPlatformDocumentStore documents, IVisualizationDashboardStore dashboards)
{
    private static readonly IReadOnlyDictionary<string, string> ResourceTypeNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["product-profile"] = "产品 Profile",
            ["product-template"] = "产品模板",
            ["solution-package"] = "应用模板",
            ["device"] = "设备",
            ["device-group"] = "设备分组",
            ["device-tag"] = "设备标签",
            ["asset-node"] = "IDC 资产节点",
            ["asset-placement"] = "设备物理位置",
            ["asset-import"] = "资产导入",
            ["fleet-export"] = "设备导出",
            ["fleet-import"] = "设备导入",
            ["platform-operations"] = "平台运行状态",
            ["driver"] = "驱动",
            ["firmware-package"] = "固件包",
            ["maintenance-task"] = "运维任务",
            ["device-diagnostic-session"] = "设备诊断会话",
            ["command"] = "控制命令",
            ["command-batch"] = "批量控制",
            ["rule"] = "自动化规则",
            ["alarm"] = "告警",
            ["alarm-incident"] = "告警升级事件",
            ["operations-notification"] = "运维通知",
            ["work-order"] = "告警工单",
            ["work-order-activity"] = "工单处理记录",
            ["responder-group"] = "响应组",
            ["escalation-policy"] = "升级策略",
            ["api-client"] = "API 客户端",
            ["webhook"] = "Webhook",
            ["webhook-delivery"] = "Webhook 投递",
            ["data-sink"] = "数据目标",
            ["data-sink-delivery"] = "数据目标投递",
            ["dashboard"] = "运营看板",
            ["automation-scene"] = "自动化场景",
            ["scene-execution"] = "场景执行",
            ["notification-channel"] = "通知渠道",
            ["notification-delivery"] = "通知投递",
            ["telemetry-query"] = "曲线查询",
            ["geofence"] = "电子围栏",
            ["audit-event"] = "审计事件",
            ["tenant-membership"] = "租户成员",
            ["resource-grant"] = "资源授权"
        };

    private static readonly IReadOnlySet<string> SelectableResourceTypes =
        new HashSet<string>(["product-profile", "device", "device-group", "rule", "asset-node", "dashboard", "automation-scene", "notification-channel", "telemetry-query", "geofence", "fleet-import"], StringComparer.Ordinal);

    public async ValueTask<AccessCatalogResponse> BuildAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var profileValues = await products.ListAsync(tenantId, cancellationToken);
        var deviceValues = await devices.ListAsync(tenantId, cancellationToken);
        var groupValues = await fleet.ListGroupsAsync(tenantId, cancellationToken);
        var ruleValues = await rules.ListAsync(tenantId, cancellationToken);
        var assetValues = await assets.LoadAsync(tenantId, cancellationToken);

        var documentResources = new List<AccessResourceResponse>();
        foreach (var (resourceType, kind) in new[] { ("automation-scene", SceneService.Scenes), ("notification-channel", NotificationService.Channels),
            ("telemetry-query", SavedTelemetryQueryService.Kind), ("geofence", PositionHistoryService.Fences), ("fleet-import", DeviceImportService.Kind) })
            for (var page = 1; ; page++)
            {
                var records = await documents.QueryAsync(tenantId, kind, new(page, 100, DataProjection: "None"), cancellationToken);
                documentResources.AddRange(records.Items.Select(row => new AccessResourceResponse(resourceType, row.Id, row.Name, row.State)));
                if (page * 100 >= records.Total) break;
            }
        documentResources.AddRange((await dashboards.ListAsync(tenantId, cancellationToken)).Select(board => new AccessResourceResponse("dashboard", board.Id, board.Name, board.Style)));
        var resources = profileValues.Select(item =>
                new AccessResourceResponse("product-profile", item.Id, item.Name, $"{item.Manufacturer} · {item.Model}"))
            .Concat(deviceValues.Select(item =>
                new AccessResourceResponse("device", item.Id, item.Name, item.ExternalId)))
            .Concat(groupValues.Select(item =>
                new AccessResourceResponse("device-group", item.Id, item.Name, item.Description)))
            .Concat(ruleValues.Select(item =>
                new AccessResourceResponse("rule", item.Id, item.Name, $"v{item.Version} · {item.Status}")))
            .Concat(assetValues.Nodes.Select(item =>
                new AccessResourceResponse("asset-node", item.Id, item.Name, BuildAssetPath(item, assetValues.Nodes))))
            .Concat(documentResources)
            .OrderBy(item => item.ResourceType, StringComparer.Ordinal)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var definitions = PlatformPermissionCatalog.List().Where(item => item.Action != "runtime.manage").ToArray();
        var resourceTypes = definitions
            .SelectMany(item => item.ResourceTypes)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => ResourceTypeNames.GetValueOrDefault(item, item), StringComparer.OrdinalIgnoreCase)
            .Select(item => new AccessResourceTypeResponse(
                item,
                ResourceTypeNames.GetValueOrDefault(item, item),
                SelectableResourceTypes.Contains(item)))
            .ToArray();
        return new AccessCatalogResponse(
            definitions.Select(item => new AccessActionResponse(
                item.Action,
                item.Name,
                item.Category,
                item.Description,
                item.ResourceTypes.Order(StringComparer.Ordinal).ToArray())).ToArray(),
            resourceTypes,
            resources);
    }

    public async ValueTask ValidateAsync(
        Guid tenantId,
        string action,
        string resourceType,
        Guid? resourceId,
        CancellationToken cancellationToken = default)
    {
        var definition = PlatformPermissionCatalog.GetRequired(action);
        if (action == "runtime.manage") throw new DomainRuleException("grant.platform_only", "网关代码执行权限由平台管理员身份控制，不能分配为租户授权。");
        if (string.Equals(resourceType, "*", StringComparison.Ordinal))
        {
            if (resourceId is not null)
            {
                throw new DomainRuleException("grant.resource_scope_invalid", "全部资源范围不能再指定资源 ID。");
            }

            return;
        }

        if (!definition.ResourceTypes.Contains(resourceType))
        {
            throw new DomainRuleException("grant.resource_type_invalid", "资源类型与所选操作不匹配。");
        }

        if (resourceId is null)
        {
            return;
        }

        if (!SelectableResourceTypes.Contains(resourceType))
        {
            throw new DomainRuleException("grant.resource_scope_invalid", "该资源类型只支持整体授权。");
        }

        switch (resourceType)
        {
            case "product-profile":
                await products.GetRequiredAsync(tenantId, resourceId.Value, cancellationToken);
                break;
            case "device":
                await devices.GetRequiredAsync(tenantId, resourceId.Value, cancellationToken);
                break;
            case "device-group":
                await fleet.GetRequiredGroupAsync(tenantId, resourceId.Value, cancellationToken);
                break;
            case "rule":
                if ((await rules.ListAsync(tenantId, cancellationToken))
                    .All(item => item.Id != resourceId.Value))
                {
                    throw new DomainRuleException(
                        "grant.resource_not_found",
                        "所选规则不存在或不属于当前租户。");
                }

                break;
            case "asset-node":
                if ((await assets.LoadAsync(tenantId, cancellationToken)).Nodes.All(item => item.Id != resourceId.Value))
                {
                    throw new DomainRuleException(
                        "grant.resource_not_found",
                        "所选 IDC 资产节点不存在或不属于当前租户。");
                }

                break;
            case "dashboard":
                if (await dashboards.FindAsync(tenantId, resourceId.Value, cancellationToken) is null)
                    throw new DomainRuleException("grant.resource_not_found", "看板不存在或不属于当前组织。");
                break;
            case "automation-scene":
            case "notification-channel":
            case "telemetry-query":
            case "geofence":
            case "fleet-import":
                if (await documents.FindAsync(tenantId, resourceType == "fleet-import" ? DeviceImportService.Kind : resourceType, resourceId.Value, cancellationToken) is null)
                    throw new DomainRuleException("grant.resource_not_found", "资源不存在或不属于当前组织。");
                break;
            default:
                throw new DomainRuleException(
                    "grant.resource_scope_invalid",
                    "该资源类型不支持单项授权。");
        }
    }

    private static string BuildAssetPath(AssetNode node, IReadOnlyList<AssetNode> nodes)
    {
        var byId = nodes.ToDictionary(item => item.Id);
        var values = new Stack<string>();
        AssetNode? current = node;
        while (current is not null)
        {
            values.Push(current.Name);
            current = current.ParentId is { } parentId && byId.TryGetValue(parentId, out var parent)
                ? parent
                : null;
        }

        return string.Join(" / ", values);
    }
}
