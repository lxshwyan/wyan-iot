using System.Net;
using System.Text.Json;
using IoTPlatform.Tools.ModbusSimulator;

var arguments = CommandArguments.Parse(args);
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    shutdown.Cancel();
};

try
{
    switch (arguments.Command)
    {
        case "serve":
            await ServeAsync(arguments, shutdown.Token);
            break;
        case "verify":
            Environment.ExitCode = await VerifyAsync(arguments, shutdown.Token);
            break;
        case "provision":
            await ProvisionAsync(arguments, shutdown.Token);
            break;
        case "help":
        case "--help":
        case "-h":
            PrintHelp();
            break;
        default:
            throw new ArgumentException($"Unknown command '{arguments.Command}'. Use 'help' for usage.");
    }
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
    Console.WriteLine("Stopped.");
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    Environment.ExitCode = 1;
}

static async Task ServeAsync(CommandArguments arguments, CancellationToken cancellationToken)
{
    var listenAddress = IPAddress.Parse(arguments.Get("host", "0.0.0.0"));
    var port = arguments.GetInt("port", 1502);
    var count = arguments.GetInt("devices", 100);
    var firstUnitId = checked((byte)arguments.GetInt("first-unit-id", 1));
    var updateInterval = TimeSpan.FromMilliseconds(arguments.GetInt("update-ms", 1_000));
    await using var server = new ModbusFleetServer(new ModbusFleetServerOptions(
        listenAddress, port, count, firstUnitId, updateInterval));
    await server.StartAsync(cancellationToken);
    Console.WriteLine($"Modbus TCP fleet is listening on {listenAddress}:{server.Port}.");
    Console.WriteLine($"Devices: Unit ID {firstUnitId}–{firstUnitId + count - 1}; update interval: {updateInterval.TotalMilliseconds:0} ms.");
    Console.WriteLine("Press Ctrl+C to stop.");
    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
}

static async Task<int> VerifyAsync(CommandArguments arguments, CancellationToken cancellationToken)
{
    var result = await ModbusFleetVerifier.VerifyAsync(
        new ModbusFleetVerificationOptions(
            arguments.Get("host", "127.0.0.1"),
            arguments.GetInt("port", 1502),
            arguments.GetInt("devices", 100),
            checked((byte)arguments.GetInt("first-unit-id", 1)),
            arguments.GetInt("concurrency", 32)),
        cancellationToken);
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    return result.Failed == 0 ? 0 : 1;
}

static async Task ProvisionAsync(CommandArguments arguments, CancellationToken cancellationToken)
{
    var apiUrl = new Uri(arguments.Get("api-url", Environment.GetEnvironmentVariable("IOT_PLATFORM_API_URL") ?? "http://127.0.0.1:5080"));
    var tenantText = arguments.GetOptional("tenant-id") ?? Environment.GetEnvironmentVariable("IOT_TENANT_ID");
    var tenantId = string.IsNullOrWhiteSpace(tenantText) ? (Guid?)null : Guid.Parse(tenantText);
    var host = arguments.Get("device-host", Environment.GetEnvironmentVariable("IOT_MODBUS_HOST") ?? "127.0.0.1");
    var port = arguments.GetInt("device-port", EnvironmentInt("IOT_MODBUS_PORT", 1502));
    var devices = arguments.GetInt("devices", EnvironmentInt("IOT_MODBUS_DEVICE_COUNT", 100));
    var firstUnitId = checked((byte)arguments.GetInt("first-unit-id", EnvironmentInt("IOT_MODBUS_FIRST_UNIT_ID", 1)));
    var timeout = TimeSpan.FromSeconds(arguments.GetInt("activation-timeout-seconds", 90));
    using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    var provisioner = new PlatformFleetProvisioner(httpClient);
    var result = await provisioner.ProvisionAsync(
        new PlatformFleetProvisioningOptions(apiUrl, tenantId, host, port, devices, firstUnitId, ActivationTimeout: timeout),
        cancellationToken);
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
}

static int EnvironmentInt(string key, int fallback) =>
    int.TryParse(Environment.GetEnvironmentVariable(key), out var value) ? value : fallback;

static void PrintHelp() => Console.WriteLine("""
IoTPlatform.ModbusSimulator

  serve      启动承载多 Unit ID 的 Modbus TCP 设备服务器
  verify     使用平台 core.modbus-tcp 驱动验证每台设备的读取、控制与回读
  provision  通过平台公开 API 创建并发布产品、批量创建设备、激活并建立两级分组

常用参数：
  --host 0.0.0.0                 服务监听地址（serve）或连接地址（verify）
  --port 1502                    Modbus TCP 端口
  --devices 100                  设备数量
  --first-unit-id 1              第一个 Unit ID
  --api-url http://127.0.0.1:5080
  --tenant-id <guid>             多租户时必须指定
  --device-host modbus-simulator DeviceGateway 可访问的模拟器主机名
  --device-port 1502

示例：
  dotnet run --project tools/IoTPlatform.ModbusSimulator -- serve
  dotnet run --project tools/IoTPlatform.ModbusSimulator -- verify
  dotnet run --project tools/IoTPlatform.ModbusSimulator -- provision --device-host 127.0.0.1
""");

internal sealed class CommandArguments
{
    private readonly IReadOnlyDictionary<string, string> _values;

    private CommandArguments(string command, IReadOnlyDictionary<string, string> values)
    {
        Command = command;
        _values = values;
    }

    public string Command { get; }

    public static CommandArguments Parse(string[] args)
    {
        var command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0].ToLowerInvariant() : "serve";
        var offset = command == "serve" && (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal)) ? 0 : 1;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = offset; index < args.Length; index += 2)
        {
            var key = args[index];
            if (!key.StartsWith("--", StringComparison.Ordinal) || index + 1 >= args.Length)
                throw new ArgumentException($"Expected '--name value' at argument {index + 1}.");
            values[key[2..]] = args[index + 1];
        }
        return new CommandArguments(command, values);
    }

    public string Get(string name, string fallback) => _values.GetValueOrDefault(name, fallback);
    public string? GetOptional(string name) => _values.GetValueOrDefault(name);
    public int GetInt(string name, int fallback) =>
        _values.TryGetValue(name, out var value) && int.TryParse(value, out var parsed)
            ? parsed
            : _values.ContainsKey(name)
                ? throw new ArgumentException($"--{name} must be an integer.")
                : fallback;
}
