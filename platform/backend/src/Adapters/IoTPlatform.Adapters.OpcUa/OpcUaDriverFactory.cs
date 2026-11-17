using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.OpcUa;

public sealed class OpcUaDriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.opc-ua",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "OPC UA",
        Vendor: "IoTPlatform",
        Models: ["Generic OPC UA server/device"],
        Capabilities: new HashSet<string>(StringComparer.Ordinal)
        {
            DriverCapabilities.Poll,
            DriverCapabilities.Write,
            DriverCapabilities.Command,
        },
        TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "opc.tcp", "opc.https", "opc.wss" },
        TransportConfigSchema: """
            {
              "type":"object",
              "required":["endpointUrl","pkiRoot"],
              "properties":{
                "endpointUrl":{"type":"string","title":"服务端点","description":"例如 opc.tcp://10.0.0.8:4840","minLength":1,"maxLength":2048},
                "pkiRoot":{"type":"string","title":"PKI 目录","description":"Gateway 容器内的证书信任目录","minLength":1,"maxLength":1024},
                "useSecurity":{"type":"boolean","title":"启用安全会话","default":true},
                "autoAcceptUntrustedCertificates":{"type":"boolean","title":"自动接受未受信证书","description":"生产环境应保持关闭","default":false},
                "sessionTimeoutMs":{"type":"integer","title":"会话超时（毫秒）","default":60000,"minimum":1000,"maximum":3600000}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "properties":{
                "username":{"type":"string","title":"用户名","description":"留空时使用匿名认证","maxLength":256},
                "passwordEnvironmentVariable":{"type":"string","title":"密码环境变量名","description":"只保存环境变量名，不在设备配置中保存密码","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},
                "functionMappings":{"type":"object","title":"功能映射（高级）","description":"将稳定功能标识映射到 Profile 属性；一般由产品模板提供"}
              },
              "additionalProperties":true
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(10_000, 4, 60_000, 4_096),
        EntryPoint: typeof(OpcUaDriver).FullName!,
        Checksum: null,
        Signature: null,
        License: "OPC Foundation MIT-compatible source license; platform adapter Apache-2.0",
        Support: "生产连接器默认拒绝不受信任证书；每台服务器都需验证端点安全策略、PKI 和命名空间/节点映射。");

    public IPlatformDeviceDriver Create() => new OpcUaDriver(Manifest);
}
