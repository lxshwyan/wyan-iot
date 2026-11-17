using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.ModbusTcp;

public sealed class ModbusTcpDriver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private ModbusTcpSettings? _settings;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(
        DriverStartContext context,
        IDriverDataSink sink,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.modbus.already_started", "Modbus TCP driver is already started.");

        _settings = ModbusTcpSettings.Parse(context.TransportConfig, context.DeviceConfig);
        foreach (var point in context.Points)
        {
            ModbusAddress.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.modbus.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }

        _context = context;
        _sink = sink;
        try
        {
            await ConnectAsync(cancellationToken);
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow),
                cancellationToken);
        }
        catch (Exception exception)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Faulted, exception.Message, DateTimeOffset.UtcNow),
                cancellationToken);
            ResetConnection();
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
        ResetConnection();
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

    public async ValueTask<DriverReadResult> ReadAsync(
        DriverReadRequest request,
        CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Points.Count == 0)
            return new DriverReadResult(true, []);

        await _io.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);
            var addresses = request.Points
                .Select((point, index) => new IndexedModbusAddress(index, ModbusAddress.Parse(point)))
                .ToArray();
            var values = new DriverValue?[request.Points.Count];
            byte[]? lastRequest = null;
            byte[]? lastResponse = null;
            foreach (var batch in BuildReadBatches(addresses))
            {
                var exchange = await ReadRangeAsync(
                    batch.ReadFunction,
                    batch.StartOffset,
                    batch.Quantity,
                    cancellationToken);
                lastRequest = exchange.RequestFrame;
                lastResponse = exchange.ResponseFrame;
                var timestamp = DateTimeOffset.UtcNow;
                foreach (var indexed in batch.Addresses)
                {
                    values[indexed.Index] = new DriverValue(
                        indexed.Address.Point.PointId,
                        DecodeValue(indexed.Address, ExtractPointData(batch, indexed.Address, exchange.Data)),
                        timestamp,
                        DriverDataQuality.Good);
                }
            }

            return new DriverReadResult(
                true,
                values.Select(value => value
                    ?? throw new ModbusProtocolException("Modbus batch read did not return every requested point."))
                    .ToArray(),
                RequestFrame: lastRequest,
                ResponseFrame: lastResponse);
        }
        catch (Exception exception) when (exception is IOException or SocketException or TimeoutException or ModbusProtocolException)
        {
            ResetConnection();
            return new DriverReadResult(
                false,
                [],
                exception is TimeoutException ? "modbus.timeout" : "modbus.read_failed",
                exception.Message, RequestFrame: (exception as ModbusProtocolException)?.RequestFrame, ResponseFrame: (exception as ModbusProtocolException)?.ResponseFrame);
        }
        finally
        {
            _io.Release();
        }
    }

    public async ValueTask<DriverOperationResult> WriteAsync(
        DriverWriteRequest request,
        CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Items.Count == 0)
            return Succeeded(0, null, null);

        await _io.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);
            byte[]? lastRequest = null;
            byte[]? lastResponse = null;
            foreach (var item in request.Items)
            {
                var exchange = await WritePointAsync(ModbusAddress.Parse(item.Point), item.Value, cancellationToken);
                lastRequest = exchange.RequestFrame;
                lastResponse = exchange.ResponseFrame;
            }

            return Succeeded(request.Items.Count, lastRequest, lastResponse);
        }
        catch (Exception exception) when (exception is IOException or SocketException or TimeoutException or ModbusProtocolException or DriverContractException or OverflowException)
        {
            ResetConnection();
            return Failed("modbus.write_failed", exception.Message, (exception as ModbusProtocolException)?.RequestFrame, (exception as ModbusProtocolException)?.ResponseFrame);
        }
        finally
        {
            _io.Release();
        }
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(
        DriverCommandRequest request,
        CancellationToken cancellationToken)
    {
        var context = RequireStarted();
        if (!DriverFunctionMapping.TryResolve(context.DeviceConfig, request, _points, out var point, out var mapped, out var error))
            return Failed("modbus.command_invalid", error!);
        var value = mapped!.Value;
        var result = await WriteAsync(
            new DriverWriteRequest([new DriverWriteItem(point!, value)]),
            cancellationToken);
        if (!result.Succeeded)
            return result;

        var output = new Dictionary<string, JsonElement>(result.Output, StringComparer.Ordinal)
        {
            ["pointId"] = JsonSerializer.SerializeToElement(point!.PointId),
            ["writtenValue"] = value,
        };
        return result with { Output = output, EchoValue = value };
    }

    public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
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

    private async ValueTask<ModbusExchange> ReadRangeAsync(
        byte readFunction,
        ushort offset,
        ushort quantity,
        CancellationToken cancellationToken)
    {
        Span<byte> payload = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(payload, offset);
        BinaryPrimitives.WriteUInt16BigEndian(payload[2..], quantity);
        var exchange = await ExchangeAsync(readFunction, payload.ToArray(), cancellationToken);
        if (exchange.Data.Length < 2)
            throw new ModbusProtocolException("Modbus read response is too short.");
        var byteCount = exchange.Data[1];
        if (exchange.Data.Length != byteCount + 2)
            throw new ModbusProtocolException("Modbus read byte count does not match the response length.");
        var expectedByteCount = readFunction is 1 or 2
            ? (quantity + 7) / 8
            : quantity * 2;
        if (byteCount != expectedByteCount)
            throw new ModbusProtocolException("Modbus read byte count does not match the requested quantity.");
        return exchange with { Data = exchange.Data.AsSpan(2).ToArray() };
    }

    private static IReadOnlyList<ModbusReadBatch> BuildReadBatches(IReadOnlyList<IndexedModbusAddress> addresses)
    {
        // Do not bridge unmapped addresses. Some devices reject a range when
        // even one register in that range is unsupported.
        const int maximumGap = 0;
        var batches = new List<ModbusReadBatch>();
        foreach (var functionGroup in addresses.GroupBy(item => item.Address.ReadFunction).OrderBy(group => group.Key))
        {
            var maximumQuantity = functionGroup.Key is 1 or 2 ? 2_000 : 125;
            var current = new List<IndexedModbusAddress>();
            var start = 0;
            var end = 0;
            foreach (var indexed in functionGroup.OrderBy(item => item.Address.Offset))
            {
                var pointStart = indexed.Address.Offset;
                var pointEnd = pointStart + indexed.Address.Quantity;
                if (current.Count == 0)
                {
                    current.Add(indexed);
                    start = pointStart;
                    end = pointEnd;
                    continue;
                }

                var mergedEnd = Math.Max(end, pointEnd);
                if (pointStart - end > maximumGap || mergedEnd - start > maximumQuantity)
                {
                    batches.Add(CreateBatch(functionGroup.Key, start, end, current));
                    current = [indexed];
                    start = pointStart;
                    end = pointEnd;
                    continue;
                }

                current.Add(indexed);
                end = mergedEnd;
            }

            if (current.Count > 0)
                batches.Add(CreateBatch(functionGroup.Key, start, end, current));
        }

        return batches;
    }

    private static ModbusReadBatch CreateBatch(
        byte readFunction,
        int start,
        int end,
        IReadOnlyList<IndexedModbusAddress> addresses) => new(
            readFunction,
            checked((ushort)start),
            checked((ushort)(end - start)),
            addresses.ToArray());

    private static byte[] ExtractPointData(ModbusReadBatch batch, ModbusAddress address, byte[] data)
    {
        var relativeOffset = address.Offset - batch.StartOffset;
        if (address.Space is ModbusSpace.Coil or ModbusSpace.DiscreteInput)
        {
            var byteOffset = relativeOffset / 8;
            var bitOffset = relativeOffset % 8;
            if (byteOffset >= data.Length)
                throw new ModbusProtocolException($"Modbus response did not contain point '{address.Point.PointId}'.");
            return [(byte)((data[byteOffset] >> bitOffset) & 1)];
        }

        var start = relativeOffset * 2;
        var length = address.Quantity * 2;
        if (start + length > data.Length)
            throw new ModbusProtocolException($"Modbus response did not contain point '{address.Point.PointId}'.");
        return data.AsSpan(start, length).ToArray();
    }

    private async ValueTask<ModbusExchange> WritePointAsync(
        ModbusAddress address,
        JsonElement value,
        CancellationToken cancellationToken)
    {
        if (address.Space == ModbusSpace.Coil)
        {
            var enabled = ToBoolean(value);
            Span<byte> payload = stackalloc byte[4];
            BinaryPrimitives.WriteUInt16BigEndian(payload, address.Offset);
            BinaryPrimitives.WriteUInt16BigEndian(payload[2..], enabled ? (ushort)0xff00 : (ushort)0x0000);
            return await ExchangeAsync(5, payload.ToArray(), cancellationToken);
        }

        if (address.Space != ModbusSpace.HoldingRegister)
            throw new DriverContractException("modbus.point_read_only", $"Point '{address.Point.PointId}' is not writable.");

        var encoded = EncodeValue(address, value);
        if (encoded.Length == 2)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteUInt16BigEndian(payload, address.Offset);
            encoded.CopyTo(payload, 2);
            return await ExchangeAsync(6, payload, cancellationToken);
        }

        if (encoded.Length % 2 != 0 || encoded.Length / 2 > 123)
            throw new DriverContractException("modbus.write_length_invalid", "Modbus register write must contain 1 to 123 registers.");
        var registers = checked((ushort)(encoded.Length / 2));
        var multiplePayload = new byte[5 + encoded.Length];
        BinaryPrimitives.WriteUInt16BigEndian(multiplePayload, address.Offset);
        BinaryPrimitives.WriteUInt16BigEndian(multiplePayload.AsSpan(2), registers);
        multiplePayload[4] = checked((byte)encoded.Length);
        encoded.CopyTo(multiplePayload, 5);
        return await ExchangeAsync(16, multiplePayload, cancellationToken);
    }

    private async ValueTask<ModbusExchange> ExchangeAsync(
        byte function,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        var settings = _settings ?? throw new DriverContractException("driver.modbus.not_started", "Modbus TCP driver is not started.");
        var stream = _stream ?? throw new IOException("Modbus TCP connection is not available.");
        var transactionId = unchecked(++_transactionId);
        var request = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(request, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4), checked((ushort)(payload.Length + 2)));
        request[6] = settings.UnitId;
        request[7] = function;
        payload.CopyTo(request, 8);

        using var timeout = new CancellationTokenSource(settings.RequestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await stream.WriteAsync(request, linked.Token);
            await stream.FlushAsync(linked.Token);
            var header = new byte[7];
            await ReadExactlyAsync(stream, header, linked.Token);
            var responseTransactionId = BinaryPrimitives.ReadUInt16BigEndian(header);
            var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
            var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            if (responseTransactionId != transactionId || protocolId != 0 || header[6] != settings.UnitId || length is < 2 or > 254)
                throw new ModbusProtocolException("Modbus MBAP response does not match the request.");
            var responsePdu = new byte[length - 1];
            await ReadExactlyAsync(stream, responsePdu, linked.Token);
            var responseFrame = new byte[header.Length + responsePdu.Length];
            header.CopyTo(responseFrame, 0);
            responsePdu.CopyTo(responseFrame, header.Length);
            if (responsePdu[0] == (byte)(function | 0x80))
                throw new ModbusProtocolException($"Modbus device returned exception code 0x{responsePdu.ElementAtOrDefault(1):X2}.", request, responseFrame);
            if (responsePdu[0] != function)
                throw new ModbusProtocolException("Modbus response function does not match the request.", request, responseFrame);
            return new ModbusExchange(request, responseFrame, responsePdu);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Modbus request exceeded {settings.RequestTimeout.TotalMilliseconds:0} ms.");
        }
    }

    private JsonElement DecodeValue(ModbusAddress address, byte[] data)
    {
        if (address.Space is ModbusSpace.Coil or ModbusSpace.DiscreteInput)
            return JsonSerializer.SerializeToElement((data[0] & 1) != 0);

        var normalized = NormalizeRegisterOrder(data, _settings!);
        return address.Encoding switch
        {
            ModbusEncoding.Boolean => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadUInt16BigEndian(normalized) != 0),
            ModbusEncoding.Int16 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadInt16BigEndian(normalized)),
            ModbusEncoding.UInt16 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadUInt16BigEndian(normalized)),
            ModbusEncoding.Int32 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadInt32BigEndian(normalized)),
            ModbusEncoding.UInt32 => JsonSerializer.SerializeToElement(BinaryPrimitives.ReadUInt32BigEndian(normalized)),
            ModbusEncoding.Float32 => JsonSerializer.SerializeToElement(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(normalized))),
            ModbusEncoding.Float64 => JsonSerializer.SerializeToElement(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(normalized))),
            ModbusEncoding.Ascii => JsonSerializer.SerializeToElement(Encoding.ASCII.GetString(normalized).TrimEnd('\0', ' ')),
            _ => throw new DriverContractException("modbus.encoding_unsupported", $"Encoding {address.Encoding} is not supported."),
        };
    }

    private byte[] EncodeValue(ModbusAddress address, JsonElement value)
    {
        var canonical = address.Encoding switch
        {
            ModbusEncoding.Boolean => EncodeUInt16(ToBoolean(value) ? (ushort)1 : (ushort)0),
            ModbusEncoding.Int16 => EncodeInt16(checked((short)ToInt64(value))),
            ModbusEncoding.UInt16 => EncodeUInt16(checked((ushort)ToInt64(value))),
            ModbusEncoding.Int32 => EncodeInt32(checked((int)ToInt64(value))),
            ModbusEncoding.UInt32 => EncodeUInt32(checked((uint)ToInt64(value))),
            ModbusEncoding.Float32 => EncodeInt32(BitConverter.SingleToInt32Bits(checked((float)ToDouble(value)))),
            ModbusEncoding.Float64 => EncodeInt64(BitConverter.DoubleToInt64Bits(ToDouble(value))),
            ModbusEncoding.Ascii => EncodeAscii(value, address.Quantity * 2),
            _ => throw new DriverContractException("modbus.encoding_unsupported", $"Encoding {address.Encoding} is not supported."),
        };
        return ApplyRegisterOrder(canonical, _settings!);
    }

    private async ValueTask EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client is { Connected: true } && _stream is not null)
            return;
        await ConnectAsync(cancellationToken);
        if (_context is not null && _sink is not null)
        {
            await _sink.OnConnectionChangedAsync(
                new DriverConnectionChange(_context.DeviceId, DriverConnectionStatus.Online, "reconnected", DateTimeOffset.UtcNow),
                cancellationToken);
        }
    }

    private async ValueTask ConnectAsync(CancellationToken cancellationToken)
    {
        var settings = _settings ?? throw new DriverContractException("driver.modbus.not_started", "Modbus TCP driver is not configured.");
        ResetConnection();
        var client = new TcpClient { NoDelay = true };
        using var timeout = new CancellationTokenSource(settings.ConnectTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, linked.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"Modbus connection exceeded {settings.ConnectTimeout.TotalMilliseconds:0} ms.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
        _client = client;
        _stream = client.GetStream();
    }

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.modbus.not_started", "Modbus TCP driver is not started.");

    private void ResetConnection()
    {
        try { _stream?.Dispose(); } catch (IOException) { }
        try { _client?.Dispose(); } catch (SocketException) { }
        _stream = null;
        _client = null;
    }

    private static async ValueTask ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0)
                throw new IOException("Modbus TCP peer closed the connection.");
            offset += read;
        }
    }

    private static byte[] NormalizeRegisterOrder(byte[] source, ModbusTcpSettings settings) =>
        ApplyRegisterOrder(source, settings);

    private static byte[] ApplyRegisterOrder(byte[] source, ModbusTcpSettings settings)
    {
        if (source.Length % 2 != 0)
            throw new ModbusProtocolException("Register payload length must be even.");
        var result = source.ToArray();
        if (settings.ByteOrder == ModbusByteOrder.LittleEndian)
        {
            for (var index = 0; index < result.Length; index += 2)
                (result[index], result[index + 1]) = (result[index + 1], result[index]);
        }
        if (settings.WordOrder == ModbusByteOrder.LittleEndian && result.Length > 2)
        {
            for (var left = 0; left < result.Length / 2; left += 2)
            {
                var right = result.Length - left - 2;
                if (left >= right) break;
                (result[left], result[right]) = (result[right], result[left]);
                (result[left + 1], result[right + 1]) = (result[right + 1], result[left + 1]);
            }
        }
        return result;
    }

    private static bool ToBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var number) => number != 0,
        _ => throw new DriverContractException("modbus.value_invalid", "Boolean Modbus value must be true, false, 0 or 1."),
    };

    private static long ToInt64(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result)
        ? result
        : throw new DriverContractException("modbus.value_invalid", "Modbus integer value is invalid.");

    private static double ToDouble(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var result) && double.IsFinite(result)
        ? result
        : throw new DriverContractException("modbus.value_invalid", "Modbus numeric value is invalid.");

    private static byte[] EncodeInt16(short value) { var bytes = new byte[2]; BinaryPrimitives.WriteInt16BigEndian(bytes, value); return bytes; }
    private static byte[] EncodeUInt16(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); return bytes; }
    private static byte[] EncodeInt32(int value) { var bytes = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); return bytes; }
    private static byte[] EncodeUInt32(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value); return bytes; }
    private static byte[] EncodeInt64(long value) { var bytes = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(bytes, value); return bytes; }
    private static byte[] EncodeAscii(JsonElement value, int length)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new DriverContractException("modbus.value_invalid", "ASCII Modbus value must be a string.");
        var encoded = Encoding.ASCII.GetBytes(value.GetString() ?? string.Empty);
        if (encoded.Length > length)
            throw new DriverContractException("modbus.value_too_long", $"ASCII Modbus value exceeds {length} bytes.");
        var result = new byte[length];
        encoded.CopyTo(result, 0);
        return result;
    }

    private static DriverOperationResult Succeeded(int affectedCount, byte[]? request, byte[]? response) => new(
        true,
        "Succeeded",
        new Dictionary<string, JsonElement> { ["affectedCount"] = JsonSerializer.SerializeToElement(affectedCount) },
        RequestFrame: request,
        ResponseFrame: response);

    private static DriverOperationResult Failed(string code, string message, byte[]? request = null, byte[]? response = null) => new(
        false,
        "Failed",
        new Dictionary<string, JsonElement>(),
        code,
        message, RequestFrame: request, ResponseFrame: response);

    private sealed record ModbusExchange(byte[] RequestFrame, byte[] ResponseFrame, byte[] Data);
    private sealed record IndexedModbusAddress(int Index, ModbusAddress Address);
    private sealed record ModbusReadBatch(
        byte ReadFunction,
        ushort StartOffset,
        ushort Quantity,
        IReadOnlyList<IndexedModbusAddress> Addresses);
}

internal enum ModbusSpace
{
    Coil,
    DiscreteInput,
    HoldingRegister,
    InputRegister,
}

internal enum ModbusEncoding
{
    Boolean,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Float32,
    Float64,
    Ascii,
}

internal sealed record ModbusAddress(
    DriverPoint Point,
    ModbusSpace Space,
    ushort Offset,
    ModbusEncoding Encoding,
    ushort Quantity,
    byte ReadFunction)
{
    public static ModbusAddress Parse(DriverPoint point)
    {
        var values = point.Address.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (values.Length is < 2 or > 3 || !ushort.TryParse(values[1], out var offset))
            throw new DriverContractException("modbus.address_invalid", $"Point '{point.PointId}' address must use space:offset[:encoding].");
        var space = values[0].ToLowerInvariant() switch
        {
            "coil" => ModbusSpace.Coil,
            "discrete" => ModbusSpace.DiscreteInput,
            "holding" => ModbusSpace.HoldingRegister,
            "input" => ModbusSpace.InputRegister,
            _ => throw new DriverContractException("modbus.address_space_invalid", $"Point '{point.PointId}' has an unsupported Modbus address space."),
        };
        var encoding = values.Length == 3
            ? ParseEncoding(values[2], point.PointId)
            : DefaultEncoding(point, space);
        if (space is ModbusSpace.Coil or ModbusSpace.DiscreteInput && encoding != ModbusEncoding.Boolean)
            throw new DriverContractException("modbus.bit_encoding_invalid", $"Bit point '{point.PointId}' must use boolean encoding.");
        var quantity = QuantityFor(encoding, point.Length);
        if ((long)offset + quantity > ushort.MaxValue + 1L)
            throw new DriverContractException("modbus.address_range_invalid", $"Point '{point.PointId}' exceeds the Modbus address range.");
        return new ModbusAddress(
            point,
            space,
            offset,
            encoding,
            space is ModbusSpace.Coil or ModbusSpace.DiscreteInput ? (ushort)1 : quantity,
            space switch
            {
                ModbusSpace.Coil => 1,
                ModbusSpace.DiscreteInput => 2,
                ModbusSpace.HoldingRegister => 3,
                ModbusSpace.InputRegister => 4,
                _ => throw new UnreachableException(),
            });
    }

    private static ModbusEncoding ParseEncoding(string value, string pointId) => value.ToLowerInvariant() switch
    {
        "bool" or "boolean" => ModbusEncoding.Boolean,
        "int16" => ModbusEncoding.Int16,
        "uint16" => ModbusEncoding.UInt16,
        "int32" => ModbusEncoding.Int32,
        "uint32" => ModbusEncoding.UInt32,
        "float32" or "single" => ModbusEncoding.Float32,
        "float64" or "double" => ModbusEncoding.Float64,
        "ascii" or "string" => ModbusEncoding.Ascii,
        _ => throw new DriverContractException("modbus.encoding_invalid", $"Point '{pointId}' has an unsupported Modbus encoding."),
    };

    private static ModbusEncoding DefaultEncoding(DriverPoint point, ModbusSpace space)
    {
        if (space is ModbusSpace.Coil or ModbusSpace.DiscreteInput)
            return ModbusEncoding.Boolean;
        return point.DataType.ToLowerInvariant() switch
        {
            "boolean" => ModbusEncoding.Boolean,
            "integer" or "enumeration" => ModbusEncoding.Int16,
            "decimal" => ModbusEncoding.Float32,
            "string" => ModbusEncoding.Ascii,
            _ => throw new DriverContractException("modbus.encoding_required", $"Point '{point.PointId}' requires an explicit Modbus encoding."),
        };
    }

    private static ushort QuantityFor(ModbusEncoding encoding, int configuredLength) => encoding switch
    {
        ModbusEncoding.Boolean or ModbusEncoding.Int16 or ModbusEncoding.UInt16 => 1,
        ModbusEncoding.Int32 or ModbusEncoding.UInt32 or ModbusEncoding.Float32 => 2,
        ModbusEncoding.Float64 => 4,
        ModbusEncoding.Ascii when configuredLength is > 0 and <= 246 => checked((ushort)((configuredLength + 1) / 2)),
        ModbusEncoding.Ascii => throw new DriverContractException("modbus.string_length_required", "ASCII Modbus points require a byte Length between 1 and 246."),
        _ => throw new UnreachableException(),
    };
}

internal enum ModbusByteOrder
{
    BigEndian,
    LittleEndian,
}

internal sealed record ModbusTcpSettings(
    string Host,
    int Port,
    byte UnitId,
    ModbusByteOrder ByteOrder,
    ModbusByteOrder WordOrder,
    TimeSpan ConnectTimeout,
    TimeSpan RequestTimeout)
{
    public static ModbusTcpSettings Parse(JsonElement transportConfig, JsonElement deviceConfig)
    {
        if (transportConfig.ValueKind != JsonValueKind.Object
            || !transportConfig.TryGetProperty("host", out var hostValue)
            || hostValue.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(hostValue.GetString()))
        {
            throw new DriverContractException("modbus.host_required", "transportConfig.host is required.");
        }
        var host = hostValue.GetString()!.Trim();
        if (host.Length > 253)
            throw new DriverContractException("modbus.host_invalid", "Modbus host cannot exceed 253 characters.");
        var port = ReadInteger(transportConfig, "port", 502, 1, 65_535);
        var connectTimeout = ReadInteger(transportConfig, "connectTimeoutMs", 5_000, 100, 60_000);
        var requestTimeout = ReadInteger(transportConfig, "requestTimeoutMs", 3_000, 100, 60_000);
        var unitId = ReadInteger(deviceConfig, "unitId", 1, 0, 255);
        return new ModbusTcpSettings(
            host,
            port,
            checked((byte)unitId),
            ReadOrder(deviceConfig, "byteOrder"),
            ReadOrder(deviceConfig, "wordOrder"),
            TimeSpan.FromMilliseconds(connectTimeout),
            TimeSpan.FromMilliseconds(requestTimeout));
    }

    private static int ReadInteger(JsonElement value, string name, int fallback, int minimum, int maximum)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var property))
            return fallback;
        if (!property.TryGetInt32(out var result) || result < minimum || result > maximum)
            throw new DriverContractException("modbus.config_invalid", $"{name} must be between {minimum} and {maximum}.");
        return result;
    }

    private static ModbusByteOrder ReadOrder(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var property))
            return ModbusByteOrder.BigEndian;
        return property.GetString() switch
        {
            "BigEndian" => ModbusByteOrder.BigEndian,
            "LittleEndian" => ModbusByteOrder.LittleEndian,
            _ => throw new DriverContractException("modbus.byte_order_invalid", $"{name} must be BigEndian or LittleEndian."),
        };
    }
}

internal sealed class ModbusProtocolException(string message, byte[]? requestFrame = null, byte[]? responseFrame = null) : IOException(message)
{
    public byte[]? RequestFrame { get; } = requestFrame;
    public byte[]? ResponseFrame { get; } = responseFrame;
}
