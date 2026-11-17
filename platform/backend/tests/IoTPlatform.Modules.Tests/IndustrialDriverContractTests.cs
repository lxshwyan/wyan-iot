using System.Text.Json;
using IoTPlatform.Adapters.Bacnet;
using IoTPlatform.Adapters.ModbusRtu;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.Adapters.OpcUa;
using IoTPlatform.Adapters.S7;
using IoTPlatform.Adapters.Snmp;
using IoTPlatform.Adapters.Redfish;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.DriverRuntime;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class IndustrialDriverContractTests
{
    [Fact]
    public async Task Built_in_industrial_packages_register_as_replaceable_driver_factories()
    {
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new ModbusTcpDriverFactory());
        runtime.Register(new ModbusRtuDriverFactory());
        runtime.Register(new OpcUaDriverFactory());
        runtime.Register(new BacnetDriverFactory());
        runtime.Register(new S7DriverFactory());
        runtime.Register(new SnmpDriverFactory());
        runtime.Register(new RedfishDriverFactory());

        var manifests = runtime.ListManifests();
        Assert.Equal(7, manifests.Count);
        Assert.Equal(
            ["core.bacnet-ip", "core.modbus-rtu", "core.modbus-tcp", "core.opc-ua", "core.redfish", "core.s7", "core.snmp"],
            manifests.Select(item => item.DriverId).ToArray());
        Assert.All(manifests, manifest =>
        {
            manifest.Validate();
            Assert.Contains(DriverCapabilities.Poll, manifest.Capabilities);
        });
        Assert.All(
            manifests.Where(item => item.DriverId is not ("core.snmp" or "core.redfish")),
            manifest =>
            {
                Assert.Contains(DriverCapabilities.Write, manifest.Capabilities);
                Assert.Contains(DriverCapabilities.Command, manifest.Capabilities);
            });
        Assert.All(
            manifests.Where(item => item.DriverId is "core.snmp" or "core.redfish"),
            manifest =>
            {
                Assert.Equal([DriverCapabilities.Poll], manifest.Capabilities);
                Assert.Equal(DriverCertificationLevels.ProtocolFixture, manifest.Certification?.Level);
                Assert.NotEmpty(manifest.Certification!.VerifiedScenarios);
                Assert.NotEmpty(manifest.Certification.PendingScenarios);
            });
        Assert.Equal(
            DriverCertificationLevels.ProtocolFixture,
            manifests.Single(item => item.DriverId == "core.modbus-tcp").Certification?.Level);
        Assert.Equal(
            DriverCertificationLevels.Configuration,
            manifests.Single(item => item.DriverId == "core.bacnet-ip").Certification?.Level);
        Assert.Contains(DriverCapabilities.Discover, manifests.Single(item => item.DriverId == "core.bacnet-ip").Capabilities);
    }

    [Theory]
    [MemberData(nameof(InvalidAddressCases))]
    public async Task Invalid_point_address_is_rejected_before_network_or_serial_io(
        IPlatformDriverFactory factory,
        string transportConfig,
        string deviceConfig,
        string invalidAddress,
        string expectedCode)
    {
        await using var driver = factory.Create();
        var exception = await Assert.ThrowsAsync<DriverContractException>(async () =>
            await driver.StartAsync(
                new DriverStartContext(
                    Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "contract-fixture", Guid.NewGuid(),
                    Json(transportConfig), Json(deviceConfig),
                    [new DriverPoint("invalid.point", invalidAddress, "Integer")]),
                new NullDriverSink(),
                CancellationToken.None));

        Assert.Equal(expectedCode, exception.Code);
    }

    public static TheoryData<IPlatformDriverFactory, string, string, string, string> InvalidAddressCases => new()
    {
        {
            new ModbusRtuDriverFactory(),
            """{"portName":"/dev/does-not-open"}""",
            "{}",
            "vendor-memory",
            "modbus_rtu.address_invalid"
        },
        {
            new OpcUaDriverFactory(),
            """{"endpointUrl":"opc.tcp://127.0.0.1:4840","pkiRoot":"/tmp/iot-platform-opc-contract"}""",
            "{}",
            "ns=not-a-number;s=invalid",
            "opcua.node_id_invalid"
        },
        {
            new BacnetDriverFactory(),
            "{}",
            """{"address":"127.0.0.1"}""",
            "unknown-object:0:present-value",
            "bacnet.address_invalid"
        },
        {
            new S7DriverFactory(),
            """{"host":"127.0.0.1","cpuType":"S71200"}""",
            "{}",
            "not-an-s7-address",
            "s7.address_invalid"
        },
    };

    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();

    private sealed class NullDriverSink : IDriverDataSink
    {
        public ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
