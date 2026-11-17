using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IoTPlatform.Adapters.Redfish;
using IoTPlatform.Adapters.Snmp;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Products;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class IdcProtocolDriverTests
{
    [Fact]
    public void Idc_templates_are_real_profiles_with_defaults_choices_and_standard_addresses()
    {
        var ups = ProductProfileTemplates.GetRequired("snmp-rfc1628-ups");
        var redfish = ProductProfileTemplates.GetRequired("redfish-server-bmc");
        var power = ProductProfileTemplates.GetRequired("modbus-tcp-power-meter");

        Assert.Equal("core.snmp", ups.DriverId);
        Assert.Equal(9, ups.Properties.Count);
        Assert.All(ups.Properties, point => Assert.StartsWith(".1.3.6.1.2.1.33.", point.Address ?? string.Empty, StringComparison.Ordinal));
        Assert.Contains("\"default\":\"v3-auth-priv\"", ups.DeviceConfigSchema, StringComparison.Ordinal);
        Assert.Contains("\"enum\":[\"v3-auth-priv\",\"v3-auth-no-priv\",\"v2c\"]", ups.DeviceConfigSchema, StringComparison.Ordinal);

        Assert.Equal("core.redfish", redfish.DriverId);
        Assert.Equal(5, redfish.Properties.Count);
        Assert.All(redfish.Properties, point => Assert.StartsWith("$system#/", point.Address ?? string.Empty, StringComparison.Ordinal));
        Assert.Contains("IOT_REDFISH_PASSWORD", redfish.DeviceConfigSchema, StringComparison.Ordinal);
        Assert.Equal("core.modbus-tcp", power.DriverId);
        Assert.Equal(5, power.Properties.Count);
        Assert.All(power.Properties, point => Assert.StartsWith("holding:", point.Address ?? string.Empty, StringComparison.Ordinal));
        Assert.Empty(ups.Functions);
        Assert.Empty(redfish.Functions);
        Assert.Empty(power.Functions);
    }

    [Fact]
    public async Task Snmp_v2c_fixture_reads_rfc1628_values_and_redacts_community()
    {
        const string community = "private-fixture-community";
        var environmentName = UniqueEnvironmentName("SNMP_COMMUNITY");
        Environment.SetEnvironmentVariable(environmentName, community);
        try
        {
            await using var agent = new SnmpV2Fixture(community, new Dictionary<string, ISnmpData>
            {
                [".1.3.6.1.2.1.33.1.1.2.0"] = new OctetString("Wyan UPS 9000"),
                [".1.3.6.1.2.1.33.1.2.4.0"] = new Gauge32(87),
            });
            var factory = new SnmpDriverFactory();
            factory.Manifest.Validate();
            await using var driver = factory.Create();
            var sink = new RecordingSink();
            var model = new DriverPoint("model", ".1.3.6.1.2.1.33.1.1.2.0", "String");
            var charge = new DriverPoint("battery.charge", ".1.3.6.1.2.1.33.1.2.4.0", "Integer");
            var context = Context(
                Json($$"""{"host":"127.0.0.1","port":{{agent.Port}},"timeoutMs":2000,"retries":0}"""),
                Json($$"""{"version":"v2c","communityEnvironmentVariable":"{{environmentName}}"}"""),
                [model, charge]);

            await driver.StartAsync(context, sink, CancellationToken.None);
            Assert.Equal(DriverConnectionStatus.Online, Assert.Single(sink.Changes).Status);

            var result = await driver.ReadAsync(new DriverReadRequest([model, charge]), CancellationToken.None);

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal("Wyan UPS 9000", result.Values.Single(value => value.PointId == "model").Value.GetString());
            Assert.Equal(87, result.Values.Single(value => value.PointId == "battery.charge").Value.GetInt32());
            var frames = Encoding.UTF8.GetString(result.RequestFrame!) + Encoding.UTF8.GetString(result.ResponseFrame!);
            Assert.Contains("[REDACTED]", frames, StringComparison.Ordinal);
            Assert.DoesNotContain(community, frames, StringComparison.Ordinal);
            Assert.True(agent.RequestCount >= 2);
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, null);
        }
    }

    [Fact]
    public async Task Snmp_rejects_missing_secret_and_invalid_oid_before_network_io()
    {
        var environmentName = UniqueEnvironmentName("MISSING_SNMP");
        Environment.SetEnvironmentVariable(environmentName, null);
        await using var missingSecret = new SnmpDriverFactory().Create();
        var secretError = await Assert.ThrowsAsync<DriverContractException>(async () =>
            await missingSecret.StartAsync(
                Context(
                    Json("""{"host":"127.0.0.1"}"""),
                    Json($$"""{"version":"v2c","communityEnvironmentVariable":"{{environmentName}}"}"""),
                    [new DriverPoint("model", ".1.3.6.1.2.1.1.1.0", "String")]),
                new RecordingSink(), CancellationToken.None));
        Assert.Equal("snmp.community_unavailable", secretError.Code);

        var availableName = UniqueEnvironmentName("SNMP_COMMUNITY");
        Environment.SetEnvironmentVariable(availableName, "fixture");
        try
        {
            await using var invalidOid = new SnmpDriverFactory().Create();
            var oidError = await Assert.ThrowsAsync<DriverContractException>(async () =>
                await invalidOid.StartAsync(
                    Context(
                        Json("""{"host":"127.0.0.1"}"""),
                        Json($$"""{"version":"v2c","communityEnvironmentVariable":"{{availableName}}"}"""),
                        [new DriverPoint("bad", "UPS-MIB::upsIdentModel.0", "String")]),
                    new RecordingSink(), CancellationToken.None));
            Assert.Equal("snmp.oid_invalid", oidError.Code);
        }
        finally
        {
            Environment.SetEnvironmentVariable(availableName, null);
        }
    }

    [Fact]
    public async Task Redfish_fixture_discovers_system_reads_json_pointers_and_hides_password()
    {
        const string password = "redfish-fixture-secret";
        var environmentName = UniqueEnvironmentName("REDFISH_PASSWORD");
        Environment.SetEnvironmentVariable(environmentName, password);
        try
        {
            await using var service = new RedfishFixture("operator", password);
            var factory = new RedfishDriverFactory();
            factory.Manifest.Validate();
            await using var driver = factory.Create();
            var sink = new RecordingSink();
            var health = new DriverPoint("health", "$system#/Status/Health", "String");
            var power = new DriverPoint("power.state", "$system#/PowerState", "String");
            var processors = new DriverPoint("processor.count", "$system#/ProcessorSummary/Count", "Integer");
            var memory = new DriverPoint("memory.gib", "$system#/MemorySummary/TotalSystemMemoryGiB", "Decimal");
            var context = Context(
                Json($$"""{"baseUrl":"http://127.0.0.1:{{service.Port}}","timeoutMs":2000}"""),
                Json($$"""{"username":"operator","passwordEnvironmentVariable":"{{environmentName}}"}"""),
                [health, power, processors, memory]);

            await driver.StartAsync(context, sink, CancellationToken.None);
            Assert.Equal(DriverConnectionStatus.Online, Assert.Single(sink.Changes).Status);

            var result = await driver.ReadAsync(new DriverReadRequest([health, power, processors, memory]), CancellationToken.None);

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal("OK", result.Values.Single(value => value.PointId == "health").Value.GetString());
            Assert.Equal("On", result.Values.Single(value => value.PointId == "power.state").Value.GetString());
            Assert.Equal(2, result.Values.Single(value => value.PointId == "processor.count").Value.GetInt32());
            Assert.Equal(64, result.Values.Single(value => value.PointId == "memory.gib").Value.GetDouble());
            Assert.Equal(1, service.CollectionRequests);
            Assert.True(service.SystemRequests >= 2);
            Assert.All(service.AuthorizationHeaders, header => Assert.Equal(service.ExpectedAuthorization, header));
            var frames = Encoding.UTF8.GetString(result.RequestFrame!) + Encoding.UTF8.GetString(result.ResponseFrame!);
            Assert.DoesNotContain(password, frames, StringComparison.Ordinal);
            Assert.DoesNotContain(service.ExpectedAuthorization, frames, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, null);
        }
    }

    [Fact]
    public async Task Redfish_rejects_insecure_remote_url_and_missing_password_reference()
    {
        var environmentName = UniqueEnvironmentName("MISSING_REDFISH");
        Environment.SetEnvironmentVariable(environmentName, null);
        await using var remoteHttp = new RedfishDriverFactory().Create();
        var transportError = await Assert.ThrowsAsync<DriverContractException>(async () =>
            await remoteHttp.StartAsync(
                Context(
                    Json("""{"baseUrl":"http://192.0.2.10"}"""),
                    Json($$"""{"username":"operator","passwordEnvironmentVariable":"{{environmentName}}"}"""),
                    [new DriverPoint("health", "$system#/Status/Health", "String")]),
                new RecordingSink(), CancellationToken.None));
        Assert.Equal("redfish.base_url_invalid", transportError.Code);

        await using var missingPassword = new RedfishDriverFactory().Create();
        var passwordError = await Assert.ThrowsAsync<DriverContractException>(async () =>
            await missingPassword.StartAsync(
                Context(
                    Json("""{"baseUrl":"https://192.0.2.10"}"""),
                    Json($$"""{"username":"operator","passwordEnvironmentVariable":"{{environmentName}}"}"""),
                    [new DriverPoint("health", "$system#/Status/Health", "String")]),
                new RecordingSink(), CancellationToken.None));
        Assert.Equal("redfish.password_unavailable", passwordError.Code);
    }

    private static DriverStartContext Context(JsonElement transport, JsonElement device, IReadOnlyList<DriverPoint> points) => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "idc-protocol-fixture", Guid.NewGuid(), transport, device, points);

    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();

    private static string UniqueEnvironmentName(string prefix)
        => $"IOT_TEST_{prefix}_{Guid.NewGuid():N}".ToUpperInvariant();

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

    private sealed class SnmpV2Fixture : IAsyncDisposable
    {
        private readonly UdpClient _socket = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _lifetime = new();
        private readonly string _community;
        private readonly IReadOnlyDictionary<string, ISnmpData> _values;
        private readonly Task _serverTask;

        public SnmpV2Fixture(string community, IReadOnlyDictionary<string, ISnmpData> values)
        {
            _community = community;
            _values = values;
            Port = ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;
            _serverTask = RunAsync(_lifetime.Token);
        }

        public int Port { get; }
        public int RequestCount { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await _lifetime.CancelAsync();
            _socket.Dispose();
            try { await _serverTask; }
            catch (OperationCanceledException) { }
            catch (SocketException) when (_lifetime.IsCancellationRequested) { }
            _lifetime.Dispose();
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var received = await _socket.ReceiveAsync(cancellationToken);
                var request = MessageFactory.ParseMessages(received.Buffer, new UserRegistry()).Single();
                var variables = request.Variables().Select(variable =>
                {
                    var key = "." + variable.Id.ToString().TrimStart('.');
                    return new Variable(variable.Id, _values.TryGetValue(key, out var value) ? value : new NoSuchInstance());
                }).ToList();
                var response = new ResponseMessage(
                    request.RequestId(), VersionCode.V2, new OctetString(_community), ErrorCode.NoError, 0, variables).ToBytes();
                await _socket.SendAsync(response, received.RemoteEndPoint, cancellationToken);
                RequestCount++;
            }
        }
    }

    private sealed class RedfishFixture : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Task _serverTask;

        public RedfishFixture(string username, string password)
        {
            ExpectedAuthorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serverTask = RunAsync(_lifetime.Token);
        }

        public int Port { get; }
        public string ExpectedAuthorization { get; }
        public List<string?> AuthorizationHeaders { get; } = [];
        public int CollectionRequests { get; private set; }
        public int SystemRequests { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await _lifetime.CancelAsync();
            _listener.Stop();
            try { await _serverTask; }
            catch (OperationCanceledException) { }
            catch (SocketException) when (_lifetime.IsCancellationRequested) { }
            _lifetime.Dispose();
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                await HandleAsync(client, cancellationToken);
            }
        }

        private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(cancellationToken) ?? string.Empty;
            string? authorization = null;
            while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 } header)
            {
                if (header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                    authorization = header[(header.IndexOf(':') + 1)..].Trim();
            }
            AuthorizationHeaders.Add(authorization);
            var path = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? string.Empty;
            string body;
            var status = "200 OK";
            if (authorization != ExpectedAuthorization)
            {
                status = "401 Unauthorized";
                body = "{}";
            }
            else if (path == "/redfish/v1/Systems")
            {
                CollectionRequests++;
                body = """{"Members":[{"@odata.id":"/redfish/v1/Systems/1"}]}""";
            }
            else if (path == "/redfish/v1/Systems/1")
            {
                SystemRequests++;
                body = """{"Status":{"Health":"OK"},"PowerState":"On","Model":"Fixture Server","ProcessorSummary":{"Count":2},"MemorySummary":{"TotalSystemMemoryGiB":64}}""";
            }
            else
            {
                status = "404 Not Found";
                body = "{}";
            }
            var payload = Encoding.UTF8.GetBytes(body);
            var headers = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers, cancellationToken);
            await stream.WriteAsync(payload, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
    }
}
