using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.ModbusRtu;

public sealed class ModbusRtuDriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.modbus-rtu",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "Modbus RTU",
        Vendor: "IoTPlatform",
        Models: ["Generic Modbus RTU slave/device"],
        Capabilities: new HashSet<string>(StringComparer.Ordinal)
        {
            DriverCapabilities.Poll,
            DriverCapabilities.Write,
            DriverCapabilities.Command,
        },
        TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "serial" },
        TransportConfigSchema: """
            {
              "type":"object",
              "required":["portName"],
              "properties":{
                "portName":{"type":"string","title":"串口设备","description":"例如 /dev/ttyUSB0 或 COM3","minLength":1,"maxLength":256},
                "baudRate":{"type":"integer","title":"波特率","default":9600,"minimum":300,"maximum":4000000},
                "dataBits":{"type":"integer","title":"数据位","default":8,"minimum":5,"maximum":8},
                "parity":{"title":"校验位","default":"None","enum":["None","Odd","Even","Mark","Space"]},
                "stopBits":{"title":"停止位","default":"One","enum":["One","OnePointFive","Two"]},
                "requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":3000,"minimum":100,"maximum":60000},
                "retries":{"type":"integer","title":"失败重试次数","default":2,"minimum":0,"maximum":10},
                "retryDelayMs":{"type":"integer","title":"重试间隔（毫秒）","default":100,"minimum":0,"maximum":10000}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "properties":{
                "unitId":{"type":"integer","title":"从站地址 Unit ID","default":1,"minimum":1,"maximum":247},
                "byteOrder":{"title":"字节序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},
                "wordOrder":{"title":"字序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},
                "functionMappings":{"type":"object","title":"功能映射（高级）","description":"将稳定功能标识映射到 Profile 属性；一般由产品模板提供"}
              },
              "additionalProperties":true
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(1_000, 1, 60_000, 1),
        EntryPoint: typeof(ModbusRtuDriver).FullName!,
        Checksum: null,
        Signature: null,
        License: "MIT (NModbus); platform adapter Apache-2.0",
        Support: "生产连接器；每个目标型号都需验证串口参数、总线拓扑和寄存器点表。");

    public IPlatformDeviceDriver Create() => new ModbusRtuDriver(Manifest);
}
