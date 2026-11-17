using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Ports;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using NModbus;
using NModbus.Serial;

namespace IoTPlatform.Adapters.ModbusRtu;

public sealed class ModbusRtuDriver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private ModbusRtuSettings? _settings;
    private SerialPort? _port;
    private IModbusMaster? _master;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.modbus_rtu.already_started", "Modbus RTU driver is already started.");

        _settings = ModbusRtuSettings.Parse(context.TransportConfig, context.DeviceConfig);
        foreach (var point in context.Points)
        {
            RtuPointAddress.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.modbus_rtu.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }

        _context = context;
        _sink = sink;
        try
        {
            Open();
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow),
                cancellationToken);
        }
        catch (Exception exception)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Faulted, exception.Message, DateTimeOffset.UtcNow),
                cancellationToken);
            Reset();
            _context = null;
            _sink = null;
            _settings = null;
            _points.Clear();
            throw;
        }
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        var context = _context;
        var sink = _sink;
        Reset();
        _context = null;
        _sink = null;
        _settings = null;
        _points.Clear();
        if (context is not null && sink is not null)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Offline, "stopped", DateTimeOffset.UtcNow),
                cancellationToken);
        }
    }

    public async ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Points.Count == 0)
            return new DriverReadResult(true, []);

        await _io.WaitAsync(cancellationToken);
        try
        {
            EnsureOpen();
            var values = new List<DriverValue>(request.Points.Count);
            foreach (var point in request.Points)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var address = RtuPointAddress.Parse(point).WithDefaultUnit(_settings!.UnitId);
                values.Add(new DriverValue(
                    point.PointId,
                    await ReadValueAsync(address, cancellationToken),
                    DateTimeOffset.UtcNow,
                    DriverDataQuality.Good));
            }
            return new DriverReadResult(true, values);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException)
        {
            Reset();
            return new DriverReadResult(false, [], exception is TimeoutException ? "modbus_rtu.timeout" : "modbus_rtu.read_failed", exception.Message);
        }
        catch (OperationCanceledException)
        {
            Reset();
            throw;
        }
        finally
        {
            _io.Release();
        }
    }

    public async ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Items.Count == 0)
            return Success(0);

        await _io.WaitAsync(cancellationToken);
        try
        {
            EnsureOpen();
            foreach (var item in request.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WriteValueAsync(RtuPointAddress.Parse(item.Point).WithDefaultUnit(_settings!.UnitId), item.Value, cancellationToken);
            }
            return Success(request.Items.Count);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException or DriverContractException or OverflowException)
        {
            Reset();
            return Failure("modbus_rtu.write_failed", exception.Message);
        }
        catch (OperationCanceledException)
        {
            Reset();
            throw;
        }
        finally
        {
            _io.Release();
        }
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        var context = RequireStarted();
        if (!DriverFunctionMapping.TryResolve(context.DeviceConfig, request, _points, out var point, out var value, out var error))
            return Failure("modbus_rtu.command_invalid", error!);

        var result = await WriteAsync(new DriverWriteRequest([new DriverWriteItem(point!, value!.Value)]), cancellationToken);
        if (!result.Succeeded)
            return result;
        var output = new Dictionary<string, JsonElement>(result.Output, StringComparer.Ordinal)
        {
            ["pointId"] = JsonSerializer.SerializeToElement(point!.PointId),
            ["writtenValue"] = value.Value,
        };
        return result with { Output = output, EchoValue = value.Value };
    }

    public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        yield break;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _io.Dispose();
    }

    private async ValueTask<JsonElement> ReadValueAsync(RtuPointAddress address, CancellationToken cancellationToken)
    {
        var master = _master ?? throw new IOException("Modbus RTU connection is not available.");
        if (address.Space == RtuSpace.Coil)
            return JsonSerializer.SerializeToElement((await master.ReadCoilsAsync(address.UnitId, address.Offset, 1).WaitAsync(cancellationToken))[0]);
        if (address.Space == RtuSpace.Discrete)
            return JsonSerializer.SerializeToElement((await master.ReadInputsAsync(address.UnitId, address.Offset, 1).WaitAsync(cancellationToken))[0]);

        var registers = address.Space == RtuSpace.Holding
            ? await master.ReadHoldingRegistersAsync(address.UnitId, address.Offset, address.Quantity).WaitAsync(cancellationToken)
            : await master.ReadInputRegistersAsync(address.UnitId, address.Offset, address.Quantity).WaitAsync(cancellationToken);
        return RtuValueCodec.Decode(address, registers, _settings!);
    }

    private async ValueTask WriteValueAsync(RtuPointAddress address, JsonElement value, CancellationToken cancellationToken)
    {
        var master = _master ?? throw new IOException("Modbus RTU connection is not available.");
        if (address.Space == RtuSpace.Coil)
        {
            await master.WriteSingleCoilAsync(address.UnitId, address.Offset, RtuValueCodec.Boolean(value)).WaitAsync(cancellationToken);
            return;
        }
        if (address.Space != RtuSpace.Holding)
            throw new DriverContractException("modbus_rtu.point_read_only", $"Point '{address.Point.PointId}' is read-only.");

        var registers = RtuValueCodec.Encode(address, value, _settings!);
        if (registers.Length == 1)
            await master.WriteSingleRegisterAsync(address.UnitId, address.Offset, registers[0]).WaitAsync(cancellationToken);
        else
            await master.WriteMultipleRegistersAsync(address.UnitId, address.Offset, registers).WaitAsync(cancellationToken);
    }

    private void Open()
    {
        var settings = _settings ?? throw new DriverContractException("driver.modbus_rtu.not_started", "Modbus RTU driver is not configured.");
        Reset();
        var port = new SerialPort(settings.PortName, settings.BaudRate, settings.Parity, settings.DataBits, settings.StopBits)
        {
            ReadTimeout = settings.RequestTimeoutMilliseconds,
            WriteTimeout = settings.RequestTimeoutMilliseconds,
        };
        port.Open();
        var master = new ModbusFactory().CreateRtuMaster(new SerialPortAdapter(port));
        master.Transport.ReadTimeout = settings.RequestTimeoutMilliseconds;
        master.Transport.WriteTimeout = settings.RequestTimeoutMilliseconds;
        master.Transport.Retries = settings.Retries;
        master.Transport.WaitToRetryMilliseconds = settings.RetryDelayMilliseconds;
        _port = port;
        _master = master;
    }

    private void EnsureOpen()
    {
        if (_port?.IsOpen == true && _master is not null)
            return;
        Open();
    }

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.modbus_rtu.not_started", "Modbus RTU driver is not started.");

    private void Reset()
    {
        try { _master?.Dispose(); } catch (IOException) { }
        try { _port?.Dispose(); } catch (IOException) { }
        _master = null;
        _port = null;
    }

    private static DriverOperationResult Success(int count) => new(
        true, "Succeeded",
        new Dictionary<string, JsonElement> { ["affectedCount"] = JsonSerializer.SerializeToElement(count) });

    private static DriverOperationResult Failure(string code, string message) => new(
        false, "Failed", new Dictionary<string, JsonElement>(), code, message);
}

internal enum RtuSpace { Coil, Discrete, Holding, Input }
internal enum RtuEncoding { Boolean, Int16, UInt16, Int32, UInt32, Float32, Float64, Ascii }
internal enum RtuByteOrder { BigEndian, LittleEndian }

internal sealed record RtuPointAddress(
    DriverPoint Point,
    RtuSpace Space,
    byte UnitId,
    ushort Offset,
    RtuEncoding Encoding,
    ushort Quantity)
{
    public static RtuPointAddress Parse(DriverPoint point)
    {
        var parts = point.Address.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        byte parsedUnit = 0;
        var firstIsUnit = parts.Length is 3 or 4 && byte.TryParse(parts[0], out parsedUnit);
        var shift = firstIsUnit ? 1 : 0;
        if (parts.Length - shift is < 2 or > 3 || !ushort.TryParse(parts[shift + 1], out var offset))
            throw new DriverContractException("modbus_rtu.address_invalid", $"Point '{point.PointId}' must use [unitId:]space:offset[:encoding].");
        var unitId = firstIsUnit ? parsedUnit : (byte)0;
        if (firstIsUnit && unitId is 0 or > 247)
            throw new DriverContractException("modbus_rtu.unit_invalid", $"Point '{point.PointId}' unit id must be 1..247.");
        var space = parts[shift].ToLowerInvariant() switch
        {
            "coil" => RtuSpace.Coil,
            "discrete" => RtuSpace.Discrete,
            "holding" => RtuSpace.Holding,
            "input" => RtuSpace.Input,
            _ => throw new DriverContractException("modbus_rtu.space_invalid", $"Point '{point.PointId}' has an unsupported Modbus space."),
        };
        var encoding = parts.Length - shift == 3 ? ParseEncoding(parts[shift + 2], point.PointId) : DefaultEncoding(point, space);
        if (space is RtuSpace.Coil or RtuSpace.Discrete && encoding != RtuEncoding.Boolean)
            throw new DriverContractException("modbus_rtu.bit_encoding_invalid", $"Point '{point.PointId}' must use boolean encoding.");
        ushort quantity = encoding switch
        {
            RtuEncoding.Boolean or RtuEncoding.Int16 or RtuEncoding.UInt16 => 1,
            RtuEncoding.Int32 or RtuEncoding.UInt32 or RtuEncoding.Float32 => 2,
            RtuEncoding.Float64 => 4,
            RtuEncoding.Ascii when point.Length is > 0 and <= 246 => checked((ushort)((point.Length + 1) / 2)),
            RtuEncoding.Ascii => throw new DriverContractException("modbus_rtu.string_length_required", "ASCII points require Length 1..246."),
            _ => throw new UnreachableException(),
        };
        return new RtuPointAddress(point, space, unitId, offset, encoding, quantity);
    }

    public RtuPointAddress WithDefaultUnit(byte defaultUnit) => UnitId == 0 ? this with { UnitId = defaultUnit } : this;

    private static RtuEncoding ParseEncoding(string value, string pointId) => value.ToLowerInvariant() switch
    {
        "bool" or "boolean" => RtuEncoding.Boolean,
        "int16" => RtuEncoding.Int16,
        "uint16" => RtuEncoding.UInt16,
        "int32" => RtuEncoding.Int32,
        "uint32" => RtuEncoding.UInt32,
        "float32" or "single" => RtuEncoding.Float32,
        "float64" or "double" => RtuEncoding.Float64,
        "ascii" or "string" => RtuEncoding.Ascii,
        _ => throw new DriverContractException("modbus_rtu.encoding_invalid", $"Point '{pointId}' has an unsupported encoding."),
    };

    private static RtuEncoding DefaultEncoding(DriverPoint point, RtuSpace space)
    {
        if (space is RtuSpace.Coil or RtuSpace.Discrete) return RtuEncoding.Boolean;
        return point.DataType.ToLowerInvariant() switch
        {
            "boolean" => RtuEncoding.Boolean,
            "integer" or "enumeration" => RtuEncoding.Int16,
            "decimal" => RtuEncoding.Float32,
            "string" => RtuEncoding.Ascii,
            _ => throw new DriverContractException("modbus_rtu.encoding_required", $"Point '{point.PointId}' requires an encoding."),
        };
    }
}

internal sealed record ModbusRtuSettings(
    string PortName,
    int BaudRate,
    Parity Parity,
    int DataBits,
    StopBits StopBits,
    byte UnitId,
    RtuByteOrder ByteOrder,
    RtuByteOrder WordOrder,
    int RequestTimeoutMilliseconds,
    int Retries,
    int RetryDelayMilliseconds)
{
    public static ModbusRtuSettings Parse(JsonElement transport, JsonElement device)
    {
        if (transport.ValueKind != JsonValueKind.Object
            || !transport.TryGetProperty("portName", out var portNameValue)
            || portNameValue.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(portNameValue.GetString()))
            throw new DriverContractException("modbus_rtu.port_required", "transportConfig.portName is required.");
        var portName = portNameValue.GetString()!.Trim();
        if (portName.Length > 256)
            throw new DriverContractException("modbus_rtu.port_invalid", "Serial port name cannot exceed 256 characters.");
        return new ModbusRtuSettings(
            portName,
            Integer(transport, "baudRate", 9_600, 300, 4_000_000),
            EnumValue(transport, "parity", Parity.None),
            Integer(transport, "dataBits", 8, 5, 8),
            EnumValue(transport, "stopBits", StopBits.One),
            checked((byte)Integer(device, "unitId", 1, 1, 247)),
            EnumValue(device, "byteOrder", RtuByteOrder.BigEndian),
            EnumValue(device, "wordOrder", RtuByteOrder.BigEndian),
            Integer(transport, "requestTimeoutMs", 3_000, 100, 60_000),
            Integer(transport, "retries", 2, 0, 10),
            Integer(transport, "retryDelayMs", 100, 0, 10_000));
    }

    private static int Integer(JsonElement source, string name, int fallback, int min, int max)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(name, out var property)) return fallback;
        if (!property.TryGetInt32(out var value) || value < min || value > max)
            throw new DriverContractException("modbus_rtu.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }

    private static T EnumValue<T>(JsonElement source, string name, T fallback) where T : struct, Enum
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(name, out var property)) return fallback;
        if (property.ValueKind != JsonValueKind.String || !Enum.TryParse<T>(property.GetString(), false, out var value))
            throw new DriverContractException("modbus_rtu.config_invalid", $"{name} has an unsupported value.");
        return value;
    }
}

internal static class RtuValueCodec
{
    public static JsonElement Decode(RtuPointAddress address, ushort[] registers, ModbusRtuSettings settings)
    {
        var bytes = ApplyOrder(registers.SelectMany(value => new[] { (byte)(value >> 8), (byte)value }).ToArray(), settings);
        return address.Encoding switch
        {
            RtuEncoding.Boolean => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadUInt16BigEndian(bytes) != 0),
            RtuEncoding.Int16 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadInt16BigEndian(bytes)),
            RtuEncoding.UInt16 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadUInt16BigEndian(bytes)),
            RtuEncoding.Int32 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadInt32BigEndian(bytes)),
            RtuEncoding.UInt32 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadUInt32BigEndian(bytes)),
            RtuEncoding.Float32 => JsonSerializer.SerializeToElement(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes))),
            RtuEncoding.Float64 => JsonSerializer.SerializeToElement(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(bytes))),
            RtuEncoding.Ascii => JsonSerializer.SerializeToElement(Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' ')),
            _ => throw new UnreachableException(),
        };
    }

    public static ushort[] Encode(RtuPointAddress address, JsonElement value, ModbusRtuSettings settings)
    {
        var bytes = address.Encoding switch
        {
            RtuEncoding.Boolean => Bytes(Boolean(value) ? (ushort)1 : (ushort)0),
            RtuEncoding.Int16 => Bytes(checked((short)Integer(value))),
            RtuEncoding.UInt16 => Bytes(checked((ushort)Integer(value))),
            RtuEncoding.Int32 => Bytes(checked((int)Integer(value))),
            RtuEncoding.UInt32 => Bytes(checked((uint)Integer(value))),
            RtuEncoding.Float32 => Bytes(BitConverter.SingleToInt32Bits(checked((float)Number(value)))),
            RtuEncoding.Float64 => Bytes(BitConverter.DoubleToInt64Bits(Number(value))),
            RtuEncoding.Ascii => Ascii(value, address.Quantity * 2),
            _ => throw new UnreachableException(),
        };
        bytes = ApplyOrder(bytes, settings);
        var registers = new ushort[bytes.Length / 2];
        for (var index = 0; index < registers.Length; index++)
            registers[index] = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(index * 2, 2));
        return registers;
    }

    public static bool Boolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var number) => number != 0,
        _ => throw new DriverContractException("modbus_rtu.value_invalid", "Boolean value must be true, false, 0 or 1."),
    };

    private static long Integer(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result)
        ? result
        : throw new DriverContractException("modbus_rtu.value_invalid", "Integer value is invalid.");

    private static double Number(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var result) && double.IsFinite(result)
        ? result
        : throw new DriverContractException("modbus_rtu.value_invalid", "Numeric value is invalid.");

    private static byte[] ApplyOrder(byte[] source, ModbusRtuSettings settings)
    {
        var result = source.ToArray();
        if (settings.ByteOrder == RtuByteOrder.LittleEndian)
            for (var index = 0; index < result.Length; index += 2)
                (result[index], result[index + 1]) = (result[index + 1], result[index]);
        if (settings.WordOrder == RtuByteOrder.LittleEndian && result.Length > 2)
            for (var left = 0; left < result.Length / 2; left += 2)
            {
                var right = result.Length - left - 2;
                if (left >= right) break;
                (result[left], result[right]) = (result[right], result[left]);
                (result[left + 1], result[right + 1]) = (result[right + 1], result[left + 1]);
            }
        return result;
    }

    private static byte[] Bytes(short value) { var bytes = new byte[2]; BinaryPrimitives.WriteInt16BigEndian(bytes, value); return bytes; }
    private static byte[] Bytes(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); return bytes; }
    private static byte[] Bytes(int value) { var bytes = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); return bytes; }
    private static byte[] Bytes(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value); return bytes; }
    private static byte[] Bytes(long value) { var bytes = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(bytes, value); return bytes; }
    private static byte[] Ascii(JsonElement value, int length)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new DriverContractException("modbus_rtu.value_invalid", "ASCII value must be a string.");
        var encoded = Encoding.ASCII.GetBytes(value.GetString() ?? string.Empty);
        if (encoded.Length > length)
            throw new DriverContractException("modbus_rtu.value_too_long", $"ASCII value exceeds {length} bytes.");
        var result = new byte[length];
        encoded.CopyTo(result, 0);
        return result;
    }
}
