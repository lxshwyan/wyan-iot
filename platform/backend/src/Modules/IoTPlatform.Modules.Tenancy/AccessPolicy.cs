using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Tenancy;

public enum GrantEffect
{
    Allow = 1,
    Deny = 2,
}

public sealed record ResourceGrant(
    Guid Id,
    Guid TenantId,
    string SubjectId,
    string ResourceType,
    Guid? ResourceId,
    string Action,
    GrantEffect Effect,
    DateTimeOffset CreatedAt)
{
    public static ResourceGrant Create(
        Guid id,
        Guid tenantId,
        string subjectId,
        string resourceType,
        Guid? resourceId,
        string action,
        GrantEffect effect,
        DateTimeOffset createdAt)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new DomainRuleException("grant.identifier_required", "授权和租户标识不能为空。");
        }

        if (!Enum.IsDefined(effect))
        {
            throw new DomainRuleException("grant.effect_invalid", "授权效果无效。");
        }

        return new ResourceGrant(
            id,
            tenantId,
            Normalize(subjectId, "grant.subject_invalid"),
            Normalize(resourceType, "grant.resource_type_invalid"),
            resourceId,
            Normalize(action, "grant.action_invalid"),
            effect,
            createdAt);
    }

    private static string Normalize(string value, string code)
    {
        var normalized = value.Trim();
        if (normalized.Length is 0 or > 200)
        {
            throw new DomainRuleException(code, "授权文本字段长度必须在 1 到 200 之间。");
        }

        return normalized;
    }
}

public static class PlatformActions
{
    public const string AccessManage = "access.manage";
    public const string ProductsRead = "products.read";
    public const string ProductsWrite = "products.write";
    public const string DevicesRead = "devices.read";
    public const string DevicesWrite = "devices.write";
    public const string AssetsRead = "assets.read";
    public const string AssetsManage = "assets.manage";
    public const string CommandsExecute = "commands.execute";
    public const string TelemetryRead = "telemetry.read";
    public const string ShadowWrite = "shadow.write";
    public const string RulesManage = "rules.manage";
    public const string AlarmsRead = "alarms.read";
    public const string AlarmsManage = "alarms.manage";
    public const string OperationsRead = "operations.read";
    public const string OperationsHandle = "operations.handle";
    public const string OperationsConfigure = "operations.configure";
    public const string AuditRead = "audit.read";
    public const string IntegrationsManage = "integrations.manage";
    public const string DashboardRead = "dashboard.read";
    public const string DashboardWrite = "dashboard.write";
    public const string DiagnosticsRead = "diagnostics.read";
    public const string DiagnosticsCapture = "diagnostics.capture";
    public const string VideoRead = "video.read";
    public const string VideoManage = "video.manage";
    public const string VideoPlay = "video.play";
}

public sealed record PlatformPermissionDefinition(
    string Action,
    string Name,
    string Category,
    string Description,
    IReadOnlySet<string> ResourceTypes);

public static class PlatformPermissionCatalog
{
    private static readonly IReadOnlyList<PlatformPermissionDefinition> Definitions =
    [
        Define(PlatformActions.ProductsRead, "查看产品", "产品与设备", "查看产品 Profile、版本和应用模板。", "product-profile", "product-template", "solution-package"),
        Define(PlatformActions.ProductsWrite, "管理产品", "产品与设备", "创建、编辑、发布产品 Profile 和安装应用模板。", "product-profile", "product-template", "solution-package"),
        Define("runtime.manage", "管理网关代码", "运维管理", "签名驱动制品与网关部署，仅平台管理员。", "driver-package", "driver-deployment"),
        Define(PlatformActions.DevicesRead, "查看设备", "产品与设备", "查看设备、分组、驱动和运维信息。", "device", "device-group", "device-tag", "fleet-export", "geofence", "platform-operations", "driver", "firmware-package", "maintenance-task", "command", "command-batch"),
        Define(PlatformActions.DevicesWrite, "管理设备", "产品与设备", "注册、配置、分组和维护设备。", "device", "device-group", "device-tag", "fleet-import", "geofence", "firmware-package"),
        Define(PlatformActions.AssetsRead, "查看 IDC 资产", "资产管理", "查看园区、机房、机柜、U 位和设备物理位置。", "asset-node", "asset-placement", "asset-import"),
        Define(PlatformActions.AssetsManage, "管理 IDC 资产", "资产管理", "维护物理资产树、设备位置和批量导入计划。", "asset-node", "asset-placement", "asset-import"),
        Define(PlatformActions.TelemetryRead, "查看数据", "数据与控制", "查看设备状态、遥测、历史和事件。", "device"),
        Define(PlatformActions.ShadowWrite, "修改期望状态", "数据与控制", "更新设备影子的期望状态。", "device"),
        Define(PlatformActions.CommandsExecute, "执行控制", "数据与控制", "执行设备命令、批量控制和运维任务。", "device", "command", "command-batch", "maintenance-task"),
        Define(PlatformActions.RulesManage, "管理规则", "自动化", "创建、发布和回滚自动化规则。", "rule", "automation-scene", "scene-execution"),
        Define(PlatformActions.AlarmsRead, "查看告警", "自动化", "查看告警及其处理状态。", "alarm"),
        Define(PlatformActions.AlarmsManage, "处理告警", "自动化", "确认、恢复和关闭告警。", "alarm"),
        Define(PlatformActions.OperationsRead, "查看运维闭环", "运营管理", "查看告警升级、站内通知、工单和处理时间线。", "alarm-incident", "operations-notification", "work-order", "work-order-activity", "responder-group", "escalation-policy"),
        Define(PlatformActions.OperationsHandle, "处置告警工单", "运营管理", "确认通知、受理和处理工单、提交验证、关闭或重开。", "operations-notification", "work-order", "work-order-activity"),
        Define(PlatformActions.OperationsConfigure, "配置值班升级", "运营管理", "配置响应组、告警升级层级、响应时限和自动建单。", "responder-group", "escalation-policy"),
        Define(PlatformActions.IntegrationsManage, "管理开放集成", "开放能力", "管理 API 客户端、Webhook 和数据目标。", "api-client", "webhook", "webhook-delivery", "data-sink", "data-sink-delivery", "notification-channel", "notification-delivery"),
        Define(PlatformActions.DashboardRead, "查看看板", "运营管理", "查看租户运营看板。", "dashboard", "telemetry-query"),
        Define(PlatformActions.DashboardWrite, "配置看板", "运营管理", "修改租户运营看板布局。", "dashboard", "telemetry-query"),
        Define(PlatformActions.DiagnosticsRead, "查看设备诊断", "运营管理", "查看限时设备 Trace、现场调试阶段、脱敏报文、转换结果和错误证据。", "device", "device-diagnostic-session", "device-commissioning-run"),
        Define(PlatformActions.DiagnosticsCapture, "执行设备诊断", "运营管理", "创建或停止诊断会话与现场调试任务，并导出诊断证据。", "device", "device-diagnostic-session", "device-commissioning-run"),
        Define(PlatformActions.VideoRead, "查看视频资源", "视频管理", "查看摄像头资源、通道状态、媒体节点和录像索引。", "video-resource", "video-channel", "media-node", "video-recording"),
        Define(PlatformActions.VideoManage, "管理视频资源", "视频管理", "维护摄像头资源、配置 RTSP 通道、同步媒体节点和录像索引。", "video-resource", "video-channel", "video-recording"),
        Define(PlatformActions.VideoPlay, "播放视频", "视频管理", "签发或撤销有时限的实时视频和录像播放授权。", "video-channel", "video-recording", "video-playback-grant"),
        Define(PlatformActions.AuditRead, "查看审计", "系统管理", "查看租户操作审计。", "audit-event"),
        Define(PlatformActions.AccessManage, "管理权限", "系统管理", "管理租户成员与资源授权。", "tenant-membership", "resource-grant")
    ];

    public static IReadOnlyList<PlatformPermissionDefinition> List() => Definitions;

    public static PlatformPermissionDefinition GetRequired(string action) =>
        Definitions.FirstOrDefault(item => string.Equals(item.Action, action, StringComparison.Ordinal))
        ?? throw new DomainRuleException("grant.action_invalid", "授权操作不在平台权限目录中。");

    private static PlatformPermissionDefinition Define(
        string action,
        string name,
        string category,
        string description,
        params string[] resourceTypes) =>
        new(action, name, category, description, new HashSet<string>(resourceTypes, StringComparer.Ordinal));
}
