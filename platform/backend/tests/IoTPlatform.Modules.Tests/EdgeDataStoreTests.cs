using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class EdgeDataStoreTests
{
    [Fact]
    public void Pending_payload_and_configuration_survive_reopening_with_the_same_keys()
    {
        using var fixture = new EdgeFixture(); var message = Message("persisted-message", fixture.Clock.GetUtcNow());
        var profile = ProductProfile.CreateDraft(message.ProfileId, message.ProfileId, message.TenantId,
            "温度", "Test", "T1", 1, "core.modbus-tcp", "1.x", "{}", "{}",
            [PointDefinition.Create("temperature", "温度", CapabilityDataType.Decimal, PointAccessMode.Read,
                "℃", scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1000, address: "holding:0:int16")],
            [], [], null, "1.x", fixture.Clock.GetUtcNow()).Publish(fixture.Clock.GetUtcNow());
        var device = Device.Register(message.DeviceId, message.TenantId, profile.Id, null, "温度设备", "t1", DeviceKind.Device,
            "{}", "{}", fixture.Clock.GetUtcNow(), DeviceConnectionMode.DriverManaged).Activate(fixture.Clock.GetUtcNow(), false);
        using (var store = fixture.Open())
        {
            Assert.True(store.Enqueue(message)); Assert.False(store.Enqueue(message));
            store.SaveConfiguration(new([device], [profile], fixture.Clock.GetUtcNow()));
        }
        using (var reopened = fixture.Open())
        {
            var pending = Assert.Single(reopened.Pending());
            Assert.Equal(message.MessageId, pending.Message.MessageId);
            Assert.Equal(message.ObservedAt, pending.Message.ObservedAt);
            Assert.Equal(123456.789, pending.Message.Payload["temperature"].GetDouble());
            var configuration = reopened.Configuration(); Assert.NotNull(configuration);
            Assert.Equal(device.Id, Assert.Single(configuration.Devices).Id);
            Assert.Equal(0.1, Assert.Single(Assert.Single(configuration.Profiles).Properties).Scale);
            reopened.Confirm(pending.Id); Assert.Empty(reopened.Pending());
        }
        var bytes = File.ReadAllBytes(Path.Combine(fixture.State, "edge.db"));
        Assert.DoesNotContain("123456.789", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Capacity_rejects_new_data_without_overwriting_existing_data()
    {
        using var fixture = new EdgeFixture(); using var store = fixture.Open(1);
        store.Enqueue(Message("first", fixture.Clock.GetUtcNow()));
        var error = Assert.Throws<DomainRuleException>(() => store.Enqueue(Message("second", fixture.Clock.GetUtcNow())));
        Assert.Equal("edge.capacity_exceeded", error.ErrorCode);
        Assert.Equal("first", Assert.Single(store.Pending()).Message.MessageId);
        Assert.Equal(1, store.Status().Rejected);
    }

    [Fact]
    public void Failed_delivery_retries_with_backoff_and_expiry_retains_evidence()
    {
        using var fixture = new EdgeFixture(); using var store = fixture.Open();
        var message = Message("retry", fixture.Clock.GetUtcNow()); store.Enqueue(message);
        var pending = Assert.Single(store.Pending()); store.Fail(pending.Id, "edge.transport_unavailable", false);
        Assert.Empty(store.Pending()); fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, Assert.Single(store.Pending()).Attempts);
        store.Fail(pending.Id, "edge.profile_binding_changed", true);
        Assert.Empty(store.Pending()); Assert.Equal(1, Assert.Single(store.Status().Devices).Quarantined);
        Assert.True(store.Retry(message.TenantId, message.DeviceId));
        Assert.Single(store.Pending()); fixture.Clock.Advance(TimeSpan.FromHours(73));
        Assert.Empty(store.Pending()); Assert.Equal(1, Assert.Single(store.Status().Devices).Expired);
        Assert.False(store.Retry(message.TenantId, message.DeviceId));
    }

    [Fact]
    public void State_directory_rejects_a_second_writer_and_requires_the_matching_keys()
    {
        using var fixture = new EdgeFixture();
        using (var first = fixture.Open()) Assert.Throws<IOException>(() => fixture.Open());
        var other = Path.Combine(fixture.Root, "other-keys"); Directory.CreateDirectory(other);
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => new EdgeDataStore(
            new(fixture.State), fixture.Clock, DataProtectionProvider.Create(new DirectoryInfo(other))));
    }

    [Fact]
    public void Retrying_and_discarding_are_tenant_scoped_and_commit_idempotent_receipts()
    {
        using var fixture = new EdgeFixture(); using var store = fixture.Open();
        var old = Message("expired", fixture.Clock.GetUtcNow()); store.Enqueue(old);
        fixture.Clock.Advance(TimeSpan.FromHours(73));
        var fresh = old with { MessageId = "fresh", ReceivedAt = fixture.Clock.GetUtcNow(), ObservedAt = fixture.Clock.GetUtcNow() };
        store.Enqueue(fresh); store.Pending();
        var id = Guid.NewGuid(); Assert.Equal(0, store.ApplyAction(Guid.NewGuid(), Guid.NewGuid(), old.DeviceId, "DiscardExpired"));
        Assert.Equal(1, store.ApplyAction(id, old.TenantId, old.DeviceId, "DiscardExpired"));
        Assert.Equal(1, store.ApplyAction(id, old.TenantId, old.DeviceId, "DiscardExpired"));
        var pending = Assert.Single(store.Pending()); Assert.Equal("fresh", pending.Message.MessageId);
        store.Fail(pending.Id, "edge.profile_unavailable", true);
        Assert.Equal(1, store.ApplyAction(Guid.NewGuid(), old.TenantId, old.DeviceId, "RetryQuarantined"));
        Assert.Single(store.Pending());
    }

    private static DeviceMessageEnvelope Message(string id, DateTimeOffset now) => new("1.0", id,
        Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 1, DeviceMessageKind.Telemetry, DeviceMessageSource.Driver,
        now.AddSeconds(-1), now, null, TelemetryQuality.Good, id,
        new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(123456.789) });

    private sealed class EdgeFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "iot-edge-test-" + Guid.NewGuid().ToString("N"));
        public string State => Path.Combine(Root, "state");
        public EdgeClock Clock { get; } = new();
        public EdgeDataStore Open(int limit = 100) => new(new(State, limit), Clock,
            DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Root, "keys"))));
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    private sealed class EdgeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 3, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan value) => _now += value;
    }
}
