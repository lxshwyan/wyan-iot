using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using NewLife.IoT.Drivers;
using NewLife.IoT.ThingModels;

namespace IoTPlatform.Adapters.NewLifeIoT;

/// <summary>
/// Optional NewLife.Modbus implementation. It intentionally uses a separate driver id so existing
/// deployments keep the platform reference Modbus driver unless an operator explicitly selects it.
/// </summary>
public sealed class NewLifeModbusTcpDriverFactory : IPlatformDriverFactory
{
    private readonly NewLifeIoTDriverFactory _inner;

    public NewLifeModbusTcpDriverFactory()
    {
        Manifest = new DriverManifest(
            DriverId: "newlife.modbus-tcp",
            Version: "2.1.0",
            PlatformContractRange: "1.x",
            Protocol: "Modbus TCP",
            Vendor: "NewLifeX",
            Models: ["Generic Modbus TCP server/device"],
            Capabilities: new HashSet<string>(StringComparer.Ordinal)
            {
                DriverCapabilities.Poll,
            },
            TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "tcp" },
            TransportConfigSchema: """
                {
                  "type":"object",
                  "required":["host"],
                  "properties":{
                    "host":{"type":"string","title":"主机地址","description":"设备 IP 地址或可解析的主机名","minLength":1,"maxLength":253},
                    "port":{"type":"integer","title":"TCP 端口","default":502,"minimum":1,"maximum":65535},
                    "requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":3000,"minimum":100,"maximum":60000},
                    "batchStep":{"type":"integer","title":"合并读取间隔","description":"相邻地址间隔不超过该值时合并读取","default":1,"minimum":0,"maximum":256},
                    "batchSize":{"type":"integer","title":"单批最大寄存器数","description":"0 表示使用驱动默认值","default":0,"minimum":0,"maximum":2000},
                    "batchDelayMs":{"type":"integer","title":"批间延迟（毫秒）","default":0,"minimum":0,"maximum":10000}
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
                    "functionMappings":{"type":"object","title":"功能映射（高级）","description":"一般由产品模板提供，无需现场填写"}
                  },
                  "additionalProperties":true
                }
                """,
            IsolationMode: DriverIsolationMode.InProcess,
            ResourceLimits: new DriverResourceLimits(10_000, 1, 30_000, 1),
            EntryPoint: typeof(NewLife.IoT.Drivers.ModbusTcpDriver).FullName!,
            Checksum: null,
            Signature: null,
            License: "MIT",
            Support: "可选只读 NewLife.Modbus 适配器，支持批量轮询。地址使用 0x0001/1x0001/3x0001/4x0001 等 NewLife 格式；写入、命令、回读和原始诊断帧请使用 core.modbus-tcp。上游 TCP 分片写响应仍待验证。",
            Certification: new DriverCertification(
                DriverCertificationLevels.ProtocolFixture,
                new DateTimeOffset(2026, 10, 17, 0, 0, 0, TimeSpan.Zero),
                "platform/backend/tests/IoTPlatform.Modules.Tests/ModbusTcpDriverTests.cs",
                ["NewLife.Modbus TCP fixture polling", "typed thing-model decoding", "platform contract mapping", "bounded diagnostics toggle"],
                ["write and command", "fragmented TCP write response", "raw request/response frame capture", "vendor register map", "target firmware and long-running reconnect"]));

        _inner = new NewLifeIoTDriverFactory(
            Manifest,
            static () => new NewLifeModbusTcpPlatformDriver(),
            SerializeParameter);
    }

    public DriverManifest Manifest { get; }

    public IPlatformDeviceDriver Create() => new ReadOnlyAdapter(_inner.Create(), Manifest);

    private static string SerializeParameter(DriverStartContext context)
    {
        var transport = context.TransportConfig;
        var device = context.DeviceConfig;
        var host = RequiredString(transport, "host");
        var port = Integer(transport, "port", 502);
        return JsonSerializer.Serialize(new
        {
            Server = $"{host}:{port}",
            Host = Integer(device, "unitId", 1),
            ReadCode = 3,
            WriteCode = 6,
            Timeout = Integer(transport, "requestTimeoutMs", 3_000),
            BatchStep = Integer(transport, "batchStep", 1),
            BatchSize = Integer(transport, "batchSize", 0),
            BatchDelay = Integer(transport, "batchDelayMs", 0),
        });
    }

    private static string RequiredString(JsonElement value, string name)
    {
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(property.GetString()))
            return property.GetString()!.Trim();
        throw new DriverContractException("driver.newlife_modbus.host_required", "NewLife Modbus TCP host is required.");
    }

    private static int Integer(JsonElement value, string name, int fallback)
        => value.ValueKind == JsonValueKind.Object
           && value.TryGetProperty(name, out var property)
           && property.TryGetInt32(out var result)
            ? result
            : fallback;

    private sealed class ReadOnlyAdapter(IPlatformDeviceDriver inner, DriverManifest manifest) : IPlatformDeviceDriver, IPlatformDriverDiagnostics
    {
        public DriverManifest Manifest { get; } = manifest;
        public ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken) => inner.StartAsync(context, sink, cancellationToken);
        public ValueTask StopAsync(CancellationToken cancellationToken) => inner.StopAsync(cancellationToken);
        public ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken) => inner.ReadAsync(request, cancellationToken);
        public ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Unsupported("write"));
        public ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Unsupported("command"));
        public IAsyncEnumerable<DiscoveredDevice> DiscoverAsync(CancellationToken cancellationToken) => inner.DiscoverAsync(cancellationToken);
        public void SetDiagnostics(bool enabled)
        {
            if (inner is IPlatformDriverDiagnostics diagnostics)
                diagnostics.SetDiagnostics(enabled);
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
        private static DriverOperationResult Unsupported(string operation) => new(
            false,
            "Unsupported",
            new Dictionary<string, JsonElement>(),
            "newlife.modbus.read_only",
            $"NewLife Modbus adapter is read-only; use core.modbus-tcp for {operation} operations.");
    }
}

/// <summary>
/// Compatibility shim for the current upstream boolean codec. NewLife.IoT encodes booleans as a
/// one-byte property payload, while Modbus coils require a UInt16 command value. Keep this small
/// protocol-specific correction here until upstream provides the same behavior.
/// </summary>
internal sealed class NewLifeModbusTcpPlatformDriver : NewLife.IoT.Drivers.ModbusTcpDriver
{
    public override async Task<ReadResult> ReadAsync(INode node, IPoint[] points, CancellationToken cancellationToken = default)
    {
        var result = await base.ReadAsync(node, points, cancellationToken);
        if (!result.IsSuccess || result.Values.Length == 0)
            return result;

        var values = result.Values.ToArray();
        for (var index = 0; index < result.Points.Length && index < values.Length; index++)
        {
            if (IsBoolean(result.Points[index]) && values[index] is byte[] bytes)
                values[index] = bytes.Any(value => value != 0);
        }
        var corrected = new ReadResult
        {
            IsSuccess = result.IsSuccess,
            Code = result.Code,
            Message = result.Message,
            Timestamp = result.Timestamp,
            Quality = result.Quality,
            Points = result.Points,
            Values = values,
            RequestBytes = result.RequestBytes,
            ResponseBytes = result.ResponseBytes,
        };
        foreach (var pair in result.Items)
            corrected[pair.Key] = pair.Value;
        return corrected;
    }

    private static bool IsBoolean(IPoint point)
        => point.Type?.Equals("bool", StringComparison.OrdinalIgnoreCase) == true
           || point.Type?.Equals("boolean", StringComparison.OrdinalIgnoreCase) == true;
}
