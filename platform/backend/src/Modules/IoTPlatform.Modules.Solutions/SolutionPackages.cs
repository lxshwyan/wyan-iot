using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Solutions;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SolutionProductBlueprint(
    string StepId,
    string TemplateId,
    string Name,
    string Manufacturer,
    string Model);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SolutionGroupBlueprint(
    string StepId,
    string Name,
    string Description);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SolutionDashboardWidgetBlueprint(
    string WidgetId,
    string Type,
    string Title,
    int X,
    int Y,
    int Width,
    int Height,
    JsonElement Configuration);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SolutionTaskBlueprint(
    string TaskId,
    string Title,
    string Description,
    string Route);

public sealed record SolutionPackageDefinition(
    string PackageId,
    string Version,
    string Name,
    string Category,
    string Description,
    IReadOnlyList<string> RequiredDriverIds,
    IReadOnlyList<SolutionProductBlueprint> Products,
    IReadOnlyList<SolutionGroupBlueprint> Groups,
    string DashboardName,
    IReadOnlyList<SolutionDashboardWidgetBlueprint> DashboardWidgets,
    IReadOnlyList<SolutionTaskBlueprint> NextTasks);

public static class SolutionPackageCatalog
{
    private static readonly SolutionPackageDefinition IdcEssentialsV100 = new(
            "idc-essentials",
            "1.0.0",
            "IDC 机房基础监控",
            "IDC 与数据中心",
            "预置环境、动力、暖通、门禁与消防产品草稿，建立设备分区和运营看板。",
            ["core.modbus-tcp", "core.modbus-rtu", "core.bacnet-ip"],
            [
                new("product.environment", "mqtt-environment-sensor", "机房环境传感器", "待配置", "ENV-SENSOR"),
                new("product.alarm-panel", "mqtt-alarm-panel", "机房消防报警主机", "待配置", "ALARM-PANEL"),
                new("product.ups", "modbus-rtu-ups-controller", "机房 UPS 与配电控制器", "待配置", "UPS-CONTROLLER"),
                new("product.hvac", "bacnet-hvac-controller", "机房暖通控制器", "待配置", "HVAC-CONTROLLER"),
                new("product.access", "modbus-tcp-access-controller", "机房门禁控制器", "待配置", "ACCESS-CONTROLLER")
            ],
            [
                new("group.environment", "环境与消防", "温湿度、烟雾与消防报警设备"),
                new("group.power", "动力与配电", "UPS、配电与电力监测设备"),
                new("group.hvac", "暖通与制冷", "空调、风机与制冷设备"),
                new("group.security", "门禁与安防", "门禁控制器及安防联动设备")
            ],
            "IDC 运行概览",
            [
                Widget("devices", "device-metric", "设备总览", 0, 0, 3, 2),
                Widget("alarms", "alarm-metric", "待处理告警", 3, 0, 3, 2),
                Widget("realtime", "realtime-status", "实时连接", 6, 0, 3, 2),
                Widget("products", "product-metric", "产品模型", 9, 0, 3, 2),
                Widget("alarm-list", "alarm-list", "最新告警", 0, 2, 6, 5),
                Widget("device-list", "device-list", "设备状态", 6, 2, 6, 5),
                Widget("feed", "realtime-feed", "平台动态", 0, 7, 12, 4)
            ],
            [
                new("publish-profiles", "核对并发布产品", "选择现场厂商与型号，核对点位、地址和连接默认值后发布 Profile。", "products"),
                new("register-devices", "接入真实设备", "按已发布 Profile 注册设备，填写现场地址或认证信息并完成连通检查。", "devices"),
                new("configure-rules", "配置告警联动", "设备在线后选择真实点位和联动命令，完成阈值、连续样本与冷却配置。", "rules"),
                new("connect-video", "连接视频域", "在独立媒体服务中配置摄像机/NVR，再把通道与 IDC 资产及告警关联。", "integrations")
            ]);

    private static readonly SolutionPackageDefinition IdcEssentialsV110 = IdcEssentialsV100 with
    {
        Version = "1.1.0",
        Description = "在 1.0 基础上增加标准 SNMP UPS、Redfish 服务器 BMC 和服务器分区，已有现场资源只继承不覆盖。",
        RequiredDriverIds = [.. IdcEssentialsV100.RequiredDriverIds, "core.snmp", "core.redfish"],
        Products =
        [
            .. IdcEssentialsV100.Products,
            new("product.ups-snmp", "snmp-rfc1628-ups", "标准 SNMP UPS", "待配置", "RFC1628-UPS"),
            new("product.server-bmc", "redfish-server-bmc", "服务器 BMC", "待配置", "REDFISH-BMC")
        ],
        Groups =
        [
            .. IdcEssentialsV100.Groups,
            new("group.compute", "服务器与计算", "服务器、BMC 与计算节点")
        ],
    };

    private static readonly IReadOnlyList<SolutionPackageDefinition> Packages =
        [IdcEssentialsV100, IdcEssentialsV110,
            Industry("agriculture-monitoring", "农业环境监测", "农业监测", "mqtt-agriculture-sensor", "农业环境传感器", ["温室与大棚", "农田与果园"]),
            Industry("community-facilities", "社区公共设施", "社区设施", "mqtt-community-meter", "社区能耗监测设备", ["楼栋与公共区域", "水电与环境"])
        ];

    private static SolutionPackageDefinition Industry(string id, string name, string category, string templateId, string productName, IReadOnlyList<string> groupNames) =>
        new(id, "1.0.0", name, category, "安装产品草稿、设备分组与运营看板；采购设备后按其协议完成配置。",
            ["mqtt.normalized"], [new("product.sensor", templateId, productName, "待配置", id + "-sensor")],
            groupNames.Select((group, index) => new SolutionGroupBlueprint($"group.{index}", group, group + "设备")).ToArray(),
            name,
            [Widget("devices", "device-metric", "设备总数", 0, 0, 3, 2), Widget("online", "online-metric", "在线设备", 3, 0, 3, 2),
             Widget("offline", "offline-metric", "离线设备", 6, 0, 3, 2), Widget("alarms", "alarm-metric", "活动告警", 9, 0, 3, 2),
             Widget("device-list", "device-list", "设备状态", 0, 2, 6, 5), Widget("alarm-list", "alarm-list", "近期告警", 6, 2, 6, 5)],
            [new("configure-model", "配置产品物模型", "按实际设备核对点位与协议，发布产品后注册设备。", "products"),
             new("configure-map", "设置设备位置", "配置 WGS84 固定坐标或设备经纬度点位。", "map"),
             new("configure-visualization", "绑定可视化数据", "创建看板，按设备分组选择真实设备与点位。", "visualizations")]);

    public static IReadOnlyList<SolutionPackageDefinition> List() => Packages;

    public static IReadOnlyList<SolutionPackageDefinition> ListLatest() =>
        Packages
            .GroupBy(item => item.PackageId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(item => item.Version, SemanticVersionComparer.Instance).First())
            .OrderBy(item => item.Name, StringComparer.Ordinal)
            .ToArray();

    public static SolutionPackageDefinition GetRequired(string packageId, string? packageVersion = null)
    {
        var candidates = Packages
            .Where(item => string.Equals(item.PackageId, packageId, StringComparison.Ordinal))
            .ToArray();
        var result = string.IsNullOrWhiteSpace(packageVersion)
            ? candidates.OrderByDescending(item => item.Version, SemanticVersionComparer.Instance).FirstOrDefault()
            : candidates.FirstOrDefault(item => string.Equals(item.Version, packageVersion, StringComparison.Ordinal));
        return result ?? throw new DomainRuleException("solution.package_not_found", "应用模板或指定版本不存在。");
    }

    private sealed class SemanticVersionComparer : IComparer<string>
    {
        public static readonly SemanticVersionComparer Instance = new();

        public int Compare(string? left, string? right) =>
            SolutionPackageArtifacts.CompareVersions(left ?? "0.0.0", right ?? "0.0.0");
    }

    private static SolutionDashboardWidgetBlueprint Widget(
        string widgetId,
        string type,
        string title,
        int x,
        int y,
        int width,
        int height) =>
        new(widgetId, type, title, x, y, width, height, JsonSerializer.SerializeToElement(new { }));
}

public static class SolutionResourceId
{
    public static Guid Create(Guid installationId, string stepId)
    {
        if (installationId == Guid.Empty || string.IsNullOrWhiteSpace(stepId))
        {
            throw new DomainRuleException("solution.resource_id_invalid", "安装标识和步骤标识不能为空。");
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{installationId:N}:{stepId.Trim()}"));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes.AsSpan(0, 16));
    }
}
