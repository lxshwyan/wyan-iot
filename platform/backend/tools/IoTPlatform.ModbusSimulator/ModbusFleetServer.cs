using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace IoTPlatform.Tools.ModbusSimulator;

public sealed record ModbusFleetServerOptions(
    IPAddress ListenAddress,
    int Port = 1502,
    int DeviceCount = 100,
    byte FirstUnitId = 1,
    TimeSpan? UpdateInterval = null)
{
    public TimeSpan EffectiveUpdateInterval => UpdateInterval ?? TimeSpan.FromSeconds(1);

    public void Validate()
    {
        if (Port is < 0 or > 65_535)
            throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 0 and 65535.");
        if (DeviceCount is < 1 or > 247)
            throw new ArgumentOutOfRangeException(nameof(DeviceCount), "Device count must be between 1 and 247.");
        if (FirstUnitId is 0 or > 247 || FirstUnitId + DeviceCount - 1 > 247)
            throw new ArgumentOutOfRangeException(nameof(FirstUnitId), "The Unit ID range must stay within 1..247.");
        if (EffectiveUpdateInterval < TimeSpan.FromMilliseconds(100)
            || EffectiveUpdateInterval > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(UpdateInterval), "Update interval must be between 100 ms and 1 minute.");
    }
}

public sealed class ModbusFleetServer : IAsyncDisposable
{
    private readonly ModbusFleetServerOptions _options;
    private readonly IReadOnlyDictionary<byte, ModbusFleetDevice> _devices;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<long, Task> _clients = [];
    private TcpListener? _listener;
    private Task? _acceptTask;
    private Task? _updateTask;
    private long _clientSequence;
    private long _requestCount;

    public ModbusFleetServer(ModbusFleetServerOptions options)
    {
        options.Validate();
        _options = options;
        _devices = Enumerable.Range(options.FirstUnitId, options.DeviceCount)
            .Select(value => new ModbusFleetDevice(checked((byte)value)))
            .ToDictionary(device => device.UnitId);
    }

    public int Port { get; private set; }
    public long RequestCount => Interlocked.Read(ref _requestCount);
    public IReadOnlyCollection<ModbusFleetDevice> Devices => _devices.Values.ToArray();

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_listener is not null)
            throw new InvalidOperationException("Modbus fleet server is already running.");

        _listener = new TcpListener(_options.ListenAddress, _options.Port);
        _listener.Start(backlog: Math.Max(128, _options.DeviceCount * 2));
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = AcceptAsync(_lifetime.Token);
        _updateTask = UpdateAsync(_lifetime.Token);
        return Task.CompletedTask;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await StartAsync(cancellationToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        _listener?.Stop();
        foreach (var task in new[] { _acceptTask, _updateTask }.Where(task => task is not null))
        {
            try { await task!; }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (SocketException) when (_lifetime.IsCancellationRequested) { }
        }

        var clients = _clients.Values.ToArray();
        if (clients.Length > 0)
        {
            try { await Task.WhenAll(clients).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception exception) when (exception is TimeoutException or OperationCanceledException or SocketException or IOException) { }
        }
        _lifetime.Dispose();
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        var listener = _listener ?? throw new InvalidOperationException("Server is not running.");
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(cancellationToken);
            client.NoDelay = true;
            var id = Interlocked.Increment(ref _clientSequence);
            var task = HandleClientAsync(client, cancellationToken);
            _clients[id] = task;
            _ = task.ContinueWith(
                completedTask =>
                {
                    _clients.TryRemove(id, out _);
                    _ = completedTask.Exception;
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private async Task UpdateAsync(CancellationToken cancellationToken)
    {
        var interval = _options.EffectiveUpdateInterval;
        using var timer = new PeriodicTimer(interval);
        var last = DateTimeOffset.UtcNow;
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - last;
            foreach (var device in _devices.Values)
                device.Tick(now, elapsed);
            last = now;
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            var stream = client.GetStream();
            while (!cancellationToken.IsCancellationRequested)
            {
                var header = new byte[7];
                if (!await TryReadExactlyAsync(stream, header, cancellationToken))
                    return;

                var protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                if (protocolId != 0 || length is < 2 or > 254)
                    return;

                var pdu = new byte[length - 1];
                if (!await TryReadExactlyAsync(stream, pdu, cancellationToken))
                    return;

                Interlocked.Increment(ref _requestCount);
                var unitId = header[6];
                var responsePdu = _devices.TryGetValue(unitId, out var device)
                    ? HandleRequest(device, pdu)
                    : Exception(pdu[0], 0x0B);
                BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), checked((ushort)(responsePdu.Length + 1)));
                await stream.WriteAsync(header, cancellationToken);
                await stream.WriteAsync(responsePdu, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
        }
    }

    private static byte[] HandleRequest(ModbusFleetDevice device, byte[] pdu)
    {
        if (pdu.Length < 1)
            return [0x80, 0x03];

        try
        {
            return pdu[0] switch
            {
                1 => ReadBits(device, pdu, discrete: false),
                2 => ReadBits(device, pdu, discrete: true),
                3 => ReadRegisters(device, pdu, input: false),
                4 => ReadRegisters(device, pdu, input: true),
                5 => WriteSingleCoil(device, pdu),
                6 => WriteSingleRegister(device, pdu),
                15 => WriteMultipleCoils(device, pdu),
                16 => WriteMultipleRegisters(device, pdu),
                _ => Exception(pdu[0], 0x01),
            };
        }
        catch (ArgumentException)
        {
            return Exception(pdu[0], 0x03);
        }
    }

    private static byte[] ReadBits(ModbusFleetDevice device, byte[] pdu, bool discrete)
    {
        EnsureLength(pdu, 5);
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (quantity is 0 or > 2_000)
            return Exception(pdu[0], 0x03);
        if (!device.TryReadBits(discrete, address, quantity, out var values))
            return Exception(pdu[0], 0x02);

        var byteCount = (quantity + 7) / 8;
        var response = new byte[2 + byteCount];
        response[0] = pdu[0];
        response[1] = checked((byte)byteCount);
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index])
                response[2 + index / 8] |= checked((byte)(1 << (index % 8)));
        }
        return response;
    }

    private static byte[] ReadRegisters(ModbusFleetDevice device, byte[] pdu, bool input)
    {
        EnsureLength(pdu, 5);
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (quantity is 0 or > 125)
            return Exception(pdu[0], 0x03);
        if (!device.TryReadRegisters(input, address, quantity, out var values))
            return Exception(pdu[0], 0x02);

        var response = new byte[2 + values.Length * 2];
        response[0] = pdu[0];
        response[1] = checked((byte)(values.Length * 2));
        for (var index = 0; index < values.Length; index++)
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + index * 2), values[index]);
        return response;
    }

    private static byte[] WriteSingleCoil(ModbusFleetDevice device, byte[] pdu)
    {
        EnsureLength(pdu, 5);
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var encoded = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (encoded is not 0x0000 and not 0xFF00)
            return Exception(pdu[0], 0x03);
        return device.TryWriteCoils(address, [encoded == 0xFF00]) ? pdu.ToArray() : Exception(pdu[0], 0x02);
    }

    private static byte[] WriteSingleRegister(ModbusFleetDevice device, byte[] pdu)
    {
        EnsureLength(pdu, 5);
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var value = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        return device.TryWriteHoldingRegisters(address, [value]) ? pdu.ToArray() : Exception(pdu[0], 0x03);
    }

    private static byte[] WriteMultipleCoils(ModbusFleetDevice device, byte[] pdu)
    {
        if (pdu.Length < 6)
            throw new ArgumentException("Invalid multiple-coil request.");
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        var byteCount = pdu[5];
        if (quantity is 0 or > 1_968 || byteCount != (quantity + 7) / 8 || pdu.Length != 6 + byteCount)
            return Exception(pdu[0], 0x03);
        var values = Enumerable.Range(0, quantity)
            .Select(index => (pdu[6 + index / 8] & (1 << (index % 8))) != 0)
            .ToArray();
        return device.TryWriteCoils(address, values) ? WriteAcknowledgement(pdu[0], address, quantity) : Exception(pdu[0], 0x02);
    }

    private static byte[] WriteMultipleRegisters(ModbusFleetDevice device, byte[] pdu)
    {
        if (pdu.Length < 6)
            throw new ArgumentException("Invalid multiple-register request.");
        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        var byteCount = pdu[5];
        if (quantity is 0 or > 123 || byteCount != quantity * 2 || pdu.Length != 6 + byteCount)
            return Exception(pdu[0], 0x03);
        var values = new ushort[quantity];
        for (var index = 0; index < values.Length; index++)
            values[index] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(6 + index * 2));
        return device.TryWriteHoldingRegisters(address, values) ? WriteAcknowledgement(pdu[0], address, quantity) : Exception(pdu[0], 0x03);
    }

    private static byte[] WriteAcknowledgement(byte function, ushort address, ushort quantity)
    {
        var response = new byte[5];
        response[0] = function;
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(3), quantity);
        return response;
    }

    private static byte[] Exception(byte function, byte code) => [(byte)(function | 0x80), code];

    private static void EnsureLength(byte[] pdu, int expected)
    {
        if (pdu.Length != expected)
            throw new ArgumentException("Invalid Modbus PDU length.");
    }

    private static async Task<bool> TryReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
