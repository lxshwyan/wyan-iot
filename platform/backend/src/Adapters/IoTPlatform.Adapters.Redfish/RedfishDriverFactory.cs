using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.Redfish;

public sealed class RedfishDriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.redfish",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "DMTF Redfish",
        Vendor: "IoTPlatform",
        Models: ["Redfish-compatible BMC/server"],
        Capabilities: new HashSet<string>(StringComparer.Ordinal) { DriverCapabilities.Poll },
        TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "https" },
        TransportConfigSchema: """
            {
              "type":"object",
              "required":["baseUrl"],
              "properties":{
                "baseUrl":{"type":"string","title":"Redfish 服务地址","description":"例如 https://10.0.0.21；生产环境必须使用 HTTPS","minLength":8,"maxLength":2048},
                "timeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":5000,"minimum":500,"maximum":60000},
                "maxResponseBytes":{"type":"integer","title":"单资源响应上限","default":1048576,"minimum":1024,"maximum":8388608}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "required":["username"],
              "properties":{
                "username":{"type":"string","title":"BMC 用户名","minLength":1,"maxLength":256},
                "passwordEnvironmentVariable":{"type":"string","title":"密码环境变量名","description":"平台只保存变量名，不保存 BMC 密码","default":"IOT_REDFISH_PASSWORD","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},
                "resourceOverrides":{"type":"object","title":"资源路径覆盖（高级）","description":"多系统 BMC 才需覆盖 system、chassis 或 manager 的 @odata.id"}
              },
              "additionalProperties":false
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(10_000, 8, 60_000, 1_024),
        EntryPoint: typeof(RedfishDriver).FullName!,
        Checksum: null,
        Signature: null,
        License: "DMTF Redfish open standard; platform adapter Apache-2.0",
        Support: "已通过带认证的资源发现和 JSON Pointer 轮询协议夹具验证。必须启用 TLS 校验；具体 BMC 型号与固件仍需实机认证。",
        Certification: new DriverCertification(
            DriverCertificationLevels.ProtocolFixture,
            new DateTimeOffset(2026, 10, 17, 0, 0, 0, TimeSpan.Zero),
            "platform/backend/tests/IoTPlatform.Modules.Tests/IdcProtocolDriverTests.cs",
            ["Basic-authenticated ComputerSystem discovery", "JSON Pointer typed polling", "credential-free diagnostic frames"],
            ["session authentication", "vendor BMC firmware", "power actions and account lockout behavior"]));

    public IPlatformDeviceDriver Create() => new RedfishDriver(Manifest);
}
