using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.Adapters.NewLifeIoT;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class ModbusTcpDriverTests
{
    [Fact]
    public async Task Engineering_command_values_are_inverted_before_real_protocol_writes_and_read_only_points_are_rejected()
    {
        await using var server = new ModbusFixtureServer();
        await using var driver = new ModbusTcpDriverFactory().Create();
        var point = new DriverPoint("setpoint", "holding:2:int16", "Decimal") { Scale = 0.1, Offset = -10, Minimum = -10, Maximum = 100 };
        var locked = new DriverPoint("locked", "holding:3:int16", "Integer") { Writable = false };
        await driver.StartAsync(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "scaled", Guid.NewGuid(),
            Json($$"""{"host":"127.0.0.1","port":{{server.Port}}}"""),
            Json("""{"unitId":1,"functionMappings":{"set":{"pointId":"setpoint","valueParameter":"value","valueMode":"Engineering"},"raw":{"pointId":"setpoint","valueParameter":"value"},"locked":{"pointId":"locked","value":99}}}"""), [point, locked]), new RecordingSink(), default);
        var response = await driver.InvokeAsync(new("set", Json("""{"value":22.3}"""), "engineering", DateTimeOffset.UtcNow.AddSeconds(5)), default);
        Assert.True(response.Succeeded, response.ErrorMessage);
        var read = await driver.ReadAsync(new([point]), default);
        Assert.Equal(323, Assert.Single(read.Values).Value.GetDouble());
        var rejected = await driver.InvokeAsync(new("set", Json("""{"value":200}"""), "overrange", DateTimeOffset.UtcNow.AddSeconds(5)), default);
        Assert.False(rejected.Succeeded);
        Assert.False((await driver.InvokeAsync(new("locked", Json("{}"), "locked", DateTimeOffset.UtcNow.AddSeconds(5)), default)).Succeeded);
        var raw = await driver.InvokeAsync(new("raw", Json("""{"value":45}"""), "raw", DateTimeOffset.UtcNow.AddSeconds(5)), default);
        Assert.True(raw.Succeeded); Assert.Equal(45, Assert.Single((await driver.ReadAsync(new([point]), default)).Values).Value.GetDouble());
    }

    [Fact]
    public async Task Optional_newlife_driver_batches_reads_and_rejects_unverified_downlink_operations()
    {
        await using var server = new ModbusFixtureServer();
        server.SetHoldingRegister(0, 73);
        var factory = new NewLifeModbusTcpDriverFactory();
        factory.Manifest.Validate();
        await using var driver = factory.Create();
        var holding = new DriverPoint("temperature.raw", "4x0000", "Integer", 2);
        var coil = new DriverPoint("door.output", "0x0005", "Boolean", 1);
        await driver.StartAsync(
            new DriverStartContext(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "newlife-modbus-fixture", Guid.NewGuid(),
                Json($$"""{"host":"127.0.0.1","port":{{server.Port}},"requestTimeoutMs":2000,"batchStep":1}"""),
                Json("""{"unitId":1,"functionMappings":{"door.open":{"pointId":"door.output","value":true}}}"""),
                [holding, coil]),
            new RecordingSink(),
            CancellationToken.None);

        var read = await driver.ReadAsync(new DriverReadRequest([holding]), CancellationToken.None);
        Assert.True(read.Succeeded, read.ErrorMessage);
        Assert.Equal(73, Assert.Single(read.Values).Value.GetInt32());

        var write = await driver.WriteAsync(
            new DriverWriteRequest([new DriverWriteItem(coil, JsonSerializer.SerializeToElement(false))]),
            CancellationToken.None);
        Assert.False(write.Succeeded);
        Assert.Equal("newlife.modbus.read_only", write.ErrorCode);

        var command = await driver.InvokeAsync(
            new DriverCommandRequest("door.open", Json("{}"), "newlife-modbus-command", DateTimeOffset.UtcNow.AddSeconds(5)),
            CancellationToken.None);
        Assert.False(command.Succeeded);
        Assert.Equal("newlife.modbus.read_only", command.ErrorCode);
        Assert.False(server.GetCoil(5));

        // The current upstream NewLife.Modbus implementation does not yet populate diagnostic
        // frame bytes. Keep the manifest at configuration level until this becomes available.
        Assert.Null(read.RequestFrame);
        Assert.Null(read.ResponseFrame);
    }

    [Fact]
    public async Task Power_meter_template_reads_its_declared_register_map_from_protocol_fixture()
    {
        await using var server = new ModbusFixtureServer();
        server.SetHoldingRegister(100, 2_305);
        server.SetHoldingRegister(101, 1_234);
        server.SetHoldingRegister(102, 0);
        server.SetHoldingRegister(103, 4_500);
        server.SetHoldingRegister(104, 1);
        server.SetHoldingRegister(105, 57_920);
        server.SetHoldingRegister(106, 1);
        var template = ProductProfileTemplates.GetRequired("modbus-tcp-power-meter");
        var points = template.Properties
            .Select(point => new DriverPoint(point.PointId, point.Address!, point.DataType.ToString(), point.Length))
            .ToArray();
        await using var driver = new ModbusTcpDriverFactory().Create();
        await driver.StartAsync(
            new DriverStartContext(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "power-meter-fixture", Guid.NewGuid(),
                Json($$"""{"host":"127.0.0.1","port":{{server.Port}},"requestTimeoutMs":2000}"""),
                Json("""{"unitId":1}"""),
                points),
            new RecordingSink(),
            CancellationToken.None);

        var result = await driver.ReadAsync(new DriverReadRequest(points), CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(2_305, result.Values.Single(value => value.PointId == "power.line_voltage_l1").Value.GetInt32());
        Assert.Equal(1_234, result.Values.Single(value => value.PointId == "power.current_l1").Value.GetInt32());
        Assert.Equal(4_500, result.Values.Single(value => value.PointId == "power.active_kw").Value.GetInt32());
        Assert.Equal(123_456, result.Values.Single(value => value.PointId == "power.energy_kwh").Value.GetInt64());
        Assert.True(result.Values.Single(value => value.PointId == "power.breaker_closed").Value.GetBoolean());
    }

    [Fact]
    public async Task Real_tcp_server_supports_poll_write_command_and_readback_frames()
    {
        await using var server = new ModbusFixtureServer();
        server.SetHoldingRegister(0, 42);
        var factory = new ModbusTcpDriverFactory();
        factory.Manifest.Validate();
        await using var driver = factory.Create();
        var deviceId = Guid.NewGuid();
        var sink = new RecordingSink();
        var holding = new DriverPoint("temperature.raw", "holding:0:uint16", "Integer", 0);
        var coil = new DriverPoint("door.output", "coil:5:boolean", "Boolean", 0);
        var context = new DriverStartContext(
            Guid.NewGuid(),
            Guid.NewGuid(),
            deviceId,
            "modbus-fixture-1",
            Guid.NewGuid(),
            Json($$"""{"host":"127.0.0.1","port":{{server.Port}},"requestTimeoutMs":2000}"""),
            Json("""{"unitId":1,"functionMappings":{"door.open":{"pointId":"door.output","value":true}}}"""),
            [holding, coil]);

        await driver.StartAsync(context, sink, CancellationToken.None);
        Assert.Equal(DriverConnectionStatus.Online, Assert.Single(sink.Changes).Status);

        var read = await driver.ReadAsync(new DriverReadRequest([holding]), CancellationToken.None);
        Assert.True(read.Succeeded, read.ErrorMessage);
        Assert.Equal(42, Assert.Single(read.Values).Value.GetInt32());
        Assert.NotEmpty(read.RequestFrame!);
        Assert.NotEmpty(read.ResponseFrame!);

        var write = await driver.WriteAsync(
            new DriverWriteRequest([new DriverWriteItem(coil, JsonSerializer.SerializeToElement(false))]),
            CancellationToken.None);
        Assert.True(write.Succeeded, write.ErrorMessage);
        Assert.False(server.GetCoil(5));

        var command = await driver.InvokeAsync(
            new DriverCommandRequest("door.open", Json("{}"), "modbus-test-command", DateTimeOffset.UtcNow.AddSeconds(5)),
            CancellationToken.None);
        Assert.True(command.Succeeded, command.ErrorMessage);
        Assert.True(server.GetCoil(5));
        Assert.Equal("door.output", command.Output["pointId"].GetString());

        var readback = await driver.ReadAsync(new DriverReadRequest([coil]), CancellationToken.None);
        Assert.True(readback.Succeeded, readback.ErrorMessage);
        Assert.True(Assert.Single(readback.Values).Value.GetBoolean());
    }

    [Fact]
    public async Task Gateway_pipeline_polls_and_controls_a_real_modbus_tcp_endpoint()
    {
        await using var server = new ModbusFixtureServer();
        server.SetHoldingRegister(0, 37);
        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();

        var tenants = new InMemoryTenantAccessStore();
        await tenants.CreateTenantWithOwnerAsync(
            Tenant.Create(tenantId, "Modbus acceptance", now),
            TenantMembership.Create(tenantId, "owner", TenantRole.Owner, now));
        var products = new InMemoryProductProfileStore();
        var temperature = PointDefinition.Create(
            "temperature.raw",
            "Temperature",
            CapabilityDataType.Integer,
            PointAccessMode.Read,
            samplingMode: SamplingMode.Poll,
            samplingIntervalMilliseconds: 100,
            address: "holding:0:uint16");
        var doorOutput = PointDefinition.Create(
            "door.output",
            "Door output",
            CapabilityDataType.Boolean,
            PointAccessMode.ReadWrite,
            address: "coil:5:boolean");
        var temperatureSetpoint = PointDefinition.Create(
            "temperature.setpoint",
            "Temperature setpoint",
            CapabilityDataType.Integer,
            PointAccessMode.ReadWrite,
            address: "holding:10:int16");
        var openDoor = FunctionDefinition.Create(
            "door.open",
            "Open door",
            "{}",
            CommandRiskLevel.High,
            "device",
            5_000,
            OfflineCommandPolicy.Reject,
            true,
            true,
            CommandSuccessCriterion.StateConfirmed,
            "door.output == true");
        var setTemperature = FunctionDefinition.Create(
            "temperature.setpoint.set",
            "Set temperature",
            """{"type":"object","properties":{"value":{"type":"integer"}},"required":["value"]}""",
            CommandRiskLevel.Medium,
            "device",
            5_000,
            OfflineCommandPolicy.Reject,
            true,
            true,
            CommandSuccessCriterion.StateConfirmed,
            "temperature.setpoint == parameters.value");
        var profile = ProductProfile.CreateDraft(
            profileId,
            profileId,
            tenantId,
            "Modbus door controller",
            "Generic",
            "MODBUS-TCP",
            1,
            "core.modbus-tcp",
            "1.x",
            "{}",
            "{}",
            [doorOutput, temperatureSetpoint, temperature],
            [openDoor, setTemperature],
            [],
            null,
            "1.x",
            now).Publish(now);
        await products.AddAsync(profile);

        var devices = new InMemoryDeviceStore();
        var device = Device.Register(
                deviceId,
                tenantId,
                profileId,
                null,
                "Modbus controller 1",
                "modbus-controller-1",
                DeviceKind.Device,
                $$"""{"host":"127.0.0.1","port":{{server.Port}},"requestTimeoutMs":2000}""",
                """{"unitId":1,"functionMappings":{"door.open":{"pointId":"door.output","value":true},"temperature.setpoint.set":{"pointId":"temperature.setpoint","valueParameter":"value"}}}""",
                now,
                DeviceConnectionMode.DriverManaged)
            .Activate(now, false);
        await devices.AddAsync(device);

        var connections = new InMemoryDeviceConnectionStateStore();
        var latest = new InMemoryLatestDeviceStateStore();
        var pipeline = new BoundedIngestionPipeline(100, 10);
        var diagnosticStore = new InMemoryDeviceDiagnosticStore();
        var diagnosticService = new DeviceDiagnosticService(
            diagnosticStore, new SystemIdGenerator(), TimeProvider.System);
        var diagnosticSession = await diagnosticService.StartAsync(
            tenantId, deviceId, "operator", 300, 100);
        var services = new ServiceCollection();
        services.AddSingleton<ITenantAccessStore>(tenants);
        services.AddSingleton<IProductProfileStore>(products);
        services.AddSingleton<IDeviceStore>(devices);
        services.AddSingleton<IDeviceConnectionStateStore>(connections);
        services.AddSingleton<IMessageDeduplicationStore>(new InMemoryMessageDeduplicationStore(TimeProvider.System));
        services.AddSingleton<ILatestDeviceStateStore>(latest);
        services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>();
        services.AddSingleton<ITelemetryTimeSeriesStore, InMemoryTelemetryTimeSeriesStore>();
        services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlatformRealtimePublisher, NullPlatformRealtimePublisher>();
        services.AddSingleton<ITelemetryMessageObserver, NullTelemetryMessageObserver>();
        services.AddSingleton<IIdGenerator, SystemIdGenerator>();
        services.AddSingleton<IDeviceDiagnosticStore>(diagnosticStore);
        services.AddScoped<DeviceDiagnosticCaptureService>();
        services.AddScoped<TelemetryIngestionService>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new ModbusTcpDriverFactory());
        await using var coordinator = new DeviceDriverCoordinator(
            runtime,
            provider.GetRequiredService<IServiceScopeFactory>(),
            pipeline,
            TimeProvider.System,
            NullLogger<DeviceDriverCoordinator>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ingestionTask = pipeline.RunAsync(async (messages, token) =>
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TelemetryIngestionService>()
                .IngestBatchAsync(messages, token);
        }, cancellation.Token);
        var coordinatorTask = coordinator.RunAsync(cancellation.Token);

        IReadOnlyList<LatestPointValue> values = [];
        for (var attempt = 0; attempt < 40 && values.Count == 0; attempt++)
        {
            await Task.Delay(100, cancellation.Token);
            values = await latest.GetAsync(tenantId, deviceId, cancellation.Token);
        }

        Assert.Equal(37, Assert.Single(values, value => value.PointId == "temperature.raw").Value.GetDouble());
        Assert.Equal(
            DeviceConnectivity.Online,
            (await connections.FindAsync(tenantId, deviceId, cancellation.Token))?.Connectivity);

        var command = DeviceCommand.Create(
            Guid.NewGuid(),
            tenantId,
            deviceId,
            profileId,
            openDoor,
            Json("{}"),
            "modbus-acceptance-command-1",
            "acceptance-test",
            TimeProvider.System.GetUtcNow(),
            null);
        var result = await coordinator.DispatchAsync(command, cancellation.Token);

        Assert.True(result.Accepted, result.Message);
        Assert.True(result.StateConfirmed);
        Assert.True(server.GetCoil(5));
        Assert.True(result.Output["readbackValue"].GetBoolean());

        var setpointCommand = DeviceCommand.Create(
            Guid.NewGuid(),
            tenantId,
            deviceId,
            profileId,
            setTemperature,
            Json("""{"value":27}"""),
            "modbus-acceptance-setpoint-1",
            "acceptance-test",
            TimeProvider.System.GetUtcNow(),
            null);
        var setpointResult = await coordinator.DispatchAsync(setpointCommand, cancellation.Token);

        Assert.True(setpointResult.Accepted, setpointResult.Message);
        Assert.True(setpointResult.StateConfirmed);
        Assert.Equal(27, setpointResult.Output["readbackValue"].GetInt32());

        var traces = await diagnosticService.ListTracesAsync(tenantId, diagnosticSession.Id, cancellation.Token);
        Assert.Contains(traces, item => item.OperationKind == DeviceDiagnosticOperationKind.Poll
            && item.RequestFrame is not null && item.ResponseFrame is not null);
        var pollTrace = traces.First(item => item.OperationKind == DeviceDiagnosticOperationKind.Poll
            && item.RequestFrame is not null && item.ResponseFrame is not null);
        Assert.Equal("hex", pollTrace.RequestFrame!.Encoding);
        Assert.NotEmpty(pollTrace.RequestFrame.Content);
        Assert.Contains(traces, item => item.OperationKind == DeviceDiagnosticOperationKind.Command
            && item.CorrelationId == command.Id.ToString("N") && item.RequestFrame is not null);
        Assert.Contains(traces, item => item.OperationKind == DeviceDiagnosticOperationKind.Readback
            && item.CorrelationId == command.Id.ToString("N") && item.ResponseFrame is not null);

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinatorTask);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ingestionTask);
    }

    [Fact]
    public async Task Invalid_address_fails_before_opening_a_device_connection()
    {
        var driver = new ModbusTcpDriverFactory().Create();
        await using (driver)
        {
            var error = await Assert.ThrowsAsync<DriverContractException>(async () =>
                await driver.StartAsync(
                    new DriverStartContext(
                        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "invalid", Guid.NewGuid(),
                        Json("""{"host":"127.0.0.1","port":502}"""), Json("{}"),
                        [new DriverPoint("bad", "vendor-memory", "Integer")]),
                    new RecordingSink(),
                    CancellationToken.None));
            Assert.Equal("modbus.address_invalid", error.Code);
        }
    }

    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();

    private sealed class RecordingSink : IDriverDataSink
    {
        public List<DriverConnectionChange> Changes { get; } = [];
        public ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken)
        {
            Changes.Add(change);
            return ValueTask.CompletedTask;
        }
        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class ModbusFixtureServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Dictionary<ushort, ushort> _holding = [];
        private readonly Dictionary<ushort, bool> _coils = [];
        private readonly Task _acceptTask;

        public ModbusFixtureServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = AcceptAsync(_lifetime.Token);
        }

        public int Port { get; }
        public void SetHoldingRegister(ushort address, ushort value) => _holding[address] = value;
        public bool GetCoil(ushort address) => _coils.GetValueOrDefault(address);

        public async ValueTask DisposeAsync()
        {
            await _lifetime.CancelAsync();
            _listener.Stop();
            try { await _acceptTask; }
            catch (OperationCanceledException) { }
            catch (SocketException) when (_lifetime.IsCancellationRequested) { }
            _lifetime.Dispose();
        }

        private async Task AcceptAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                _ = HandleAsync(client, cancellationToken);
            }
        }

        private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            {
                var stream = client.GetStream();
                while (!cancellationToken.IsCancellationRequested)
                {
                    var header = new byte[7];
                    if (!await TryReadExactlyAsync(stream, header, cancellationToken)) return;
                    var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
                    var pdu = new byte[length - 1];
                    if (!await TryReadExactlyAsync(stream, pdu, cancellationToken)) return;
                    var responsePdu = Handle(pdu);
                    var responseHeader = header.ToArray();
                    BinaryPrimitives.WriteUInt16BigEndian(responseHeader.AsSpan(4), checked((ushort)(responsePdu.Length + 1)));
                    await stream.WriteAsync(responseHeader, cancellationToken);
                    await stream.WriteAsync(responsePdu, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
            }
        }

        private byte[] Handle(byte[] pdu)
        {
            var function = pdu[0];
            var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
            return function switch
            {
                1 => [1, 1, GetCoil(address) ? (byte)1 : (byte)0],
                3 => ReadHolding(address, BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3))),
                5 => WriteCoil(pdu, address),
                6 => WriteSingleRegister(pdu, address),
                16 => WriteMultipleRegisters(pdu, address),
                _ => [(byte)(function | 0x80), 1],
            };
        }

        private byte[] ReadHolding(ushort address, ushort quantity)
        {
            var response = new byte[2 + quantity * 2];
            response[0] = 3;
            response[1] = checked((byte)(quantity * 2));
            for (ushort index = 0; index < quantity; index++)
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + index * 2), _holding.GetValueOrDefault((ushort)(address + index)));
            return response;
        }

        private byte[] WriteCoil(byte[] pdu, ushort address)
        {
            _coils[address] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3)) == 0xff00;
            return pdu.ToArray();
        }

        private byte[] WriteSingleRegister(byte[] pdu, ushort address)
        {
            _holding[address] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
            return pdu.ToArray();
        }

        private byte[] WriteMultipleRegisters(byte[] pdu, ushort address)
        {
            var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
            for (ushort index = 0; index < quantity; index++)
                _holding[(ushort)(address + index)] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(6 + index * 2));
            var response = new byte[5];
            response[0] = 16;
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(1), address);
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(3), quantity);
            return response;
        }

        private static async Task<bool> TryReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
                if (read == 0) return false;
                offset += read;
            }
            return true;
        }
    }
}
