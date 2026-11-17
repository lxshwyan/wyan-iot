using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.Bacnet;

public sealed class BacnetDriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.bacnet-ip",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "BACnet/IP",
        Vendor: "IoTPlatform",
        Models: ["Generic BACnet/IP device"],
        Capabilities: new HashSet<string>(StringComparer.Ordinal)
        {
            DriverCapabilities.Poll,
            DriverCapabilities.Write,
            DriverCapabilities.Command,
            DriverCapabilities.Discover,
        },
        TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "udp" },
        TransportConfigSchema: """
            {
              "type":"object",
              "properties":{
                "localPort":{"type":"integer","title":"本地 UDP 端口","default":47808,"minimum":1,"maximum":65535},
                "localAddress":{"type":"string","title":"本地绑定地址","description":"留空时由系统选择网卡","minLength":1,"maxLength":64},
                "timeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":2000,"minimum":100,"maximum":60000},
                "retries":{"type":"integer","title":"失败重试次数","default":3,"minimum":1,"maximum":10},
                "discoveryWindowMs":{"type":"integer","title":"发现窗口（毫秒）","default":2000,"minimum":100,"maximum":30000}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "required":["address"],
              "properties":{
                "address":{"type":"string","title":"设备地址","description":"BACnet/IP 目标地址","minLength":1,"maxLength":256},
                "deviceId":{"type":"integer","title":"BACnet Device ID","minimum":0,"maximum":4194303},
                "writePriority":{"type":"integer","title":"写优先级","default":8,"minimum":1,"maximum":16},
                "functionMappings":{"type":"object","title":"功能映射（高级）","description":"将稳定功能标识映射到 Profile 属性；一般由产品模板提供"}
              },
              "additionalProperties":true
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(10_000, 1, 60_000, 1_024),
        EntryPoint: typeof(BacnetDriver).FullName!,
        Checksum: null,
        Signature: null,
        License: "MIT (BACnet library); platform adapter Apache-2.0",
        Support: "已具备可运行连接器与配置契约验证。正式使用前需按现场控制器验证 BACnet 服务互操作、BBMD/网络路由、对象清单和写入优先级。",
        Certification: new DriverCertification(
            DriverCertificationLevels.Configuration,
            new DateTimeOffset(2026, 10, 9, 0, 0, 0, TimeSpan.Zero),
            "platform/backend/tests/IoTPlatform.Modules.Tests/IndustrialDriverContractTests.cs",
            ["Manifest and configuration schema", "point-address rejection before network I/O", "driver lifecycle build contract"],
            ["BACnet protocol-service fixture", "BBMD and routed network", "HVAC controller model and firmware"]));

    public IPlatformDeviceDriver Create() => new BacnetDriver(Manifest);
}
