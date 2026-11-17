using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.ModbusTcp;

public sealed class ModbusTcpDriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.modbus-tcp",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "Modbus TCP",
        Vendor: "IoTPlatform",
        Models: ["Generic Modbus TCP server/device"],
        Capabilities: new HashSet<string>(StringComparer.Ordinal)
        {
            DriverCapabilities.Poll,
            DriverCapabilities.Write,
            DriverCapabilities.Command,
        },
        TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "tcp" },
        TransportConfigSchema: """
            {
              "type":"object",
              "required":["host"],
              "properties":{
                "host":{"type":"string","title":"主机地址","description":"设备 IP 地址或可解析的主机名","minLength":1,"maxLength":253},
                "port":{"type":"integer","title":"TCP 端口","default":502,"minimum":1,"maximum":65535},
                "connectTimeoutMs":{"type":"integer","title":"连接超时（毫秒）","default":5000,"minimum":100,"maximum":60000},
                "requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":3000,"minimum":100,"maximum":60000}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "properties":{
                "unitId":{"type":"integer","title":"从站地址 Unit ID","default":1,"minimum":0,"maximum":255},
                "byteOrder":{"title":"字节序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},
                "wordOrder":{"title":"字序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},
                "functionMappings":{"type":"object","title":"功能映射（高级）","description":"将稳定功能标识映射到 Profile 属性；一般由产品模板提供"}
              },
              "additionalProperties":true
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(10_000, 1, 30_000, 1),
        EntryPoint: typeof(ModbusTcpDriver).FullName!,
        Checksum: null,
        Signature: null,
        License: "Apache-2.0",
        Support: "平台参考驱动；正式使用前必须按目标设备型号验证寄存器点表。",
        Certification: new DriverCertification(
            DriverCertificationLevels.ProtocolFixture,
            new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero),
            "platform/backend/tests/IoTPlatform.Modules.Tests/ModbusTcpDriverTests.cs",
            ["TCP/MBAP polling", "coil and register writes", "mapped command and state readback", "gateway telemetry pipeline"],
            ["vendor register map", "device connection limits", "target firmware and long-running reconnect"]));

    public IPlatformDeviceDriver Create() => new ModbusTcpDriver(Manifest);
}
