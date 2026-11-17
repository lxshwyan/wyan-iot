using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.S7;

public sealed class S7DriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.s7",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "Siemens S7 TCP",
        Vendor: "IoTPlatform",
        Models: ["S7-200", "S7-300", "S7-400", "S7-1200", "S7-1500", "LOGO! 0BA8"],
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
              "required":["host","cpuType"],
              "properties":{
                "host":{"type":"string","title":"PLC 地址","description":"PLC 的 IP 地址或可解析主机名","minLength":1,"maxLength":253},
                "cpuType":{"title":"CPU 系列","enum":["S7200","S7300","S7400","S71200","S71500","Logo0BA8"]},
                "rack":{"type":"integer","title":"Rack","default":0,"minimum":0,"maximum":7},
                "slot":{"type":"integer","title":"Slot","description":"S7-300/400 未填写时默认 2，其他系列默认 0","minimum":0,"maximum":31},
                "readTimeoutMs":{"type":"integer","title":"读取超时（毫秒）","default":5000,"minimum":100,"maximum":60000},
                "writeTimeoutMs":{"type":"integer","title":"写入超时（毫秒）","default":5000,"minimum":100,"maximum":60000}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "properties":{"functionMappings":{"type":"object","title":"功能映射（高级）","description":"将稳定功能标识映射到 Profile 属性；一般由产品模板提供"}},
              "additionalProperties":true
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(10_000, 1, 60_000, 1),
        EntryPoint: typeof(S7Driver).FullName!,
        Checksum: null,
        Signature: null,
        License: "MIT (S7.Net Plus); platform adapter Apache-2.0",
        Support: "生产连接器；每个项目需验证 PLC 系列、机架/槽位、优化数据块设置和地址映射。");

    public IPlatformDeviceDriver Create() => new S7Driver(Manifest);
}
