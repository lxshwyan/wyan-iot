using System.Text;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class DeviceDiagnosticTests
{
    [Fact]
    public async Task Session_enforces_ttl_device_uniqueness_and_tenant_capacity()
    {
        var now = new DateTimeOffset(2026, 10, 18, 1, 0, 0, TimeSpan.Zero);
        var time = new MutableTimeProvider(now);
        var store = new InMemoryDeviceDiagnosticStore();
        var service = new DeviceDiagnosticService(store, new SystemIdGenerator(), time);
        var tenantId = Guid.NewGuid();
        var firstDevice = Guid.NewGuid();

        var first = await service.StartAsync(tenantId, firstDevice, "operator", 30, 10);
        var duplicate = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.StartAsync(tenantId, firstDevice, "operator", 30, 10));
        Assert.Equal("diagnostics.device_session_exists", duplicate.ErrorCode);

        for (var index = 0; index < DeviceDiagnosticService.TenantActiveSessionLimit - 1; index++)
            await service.StartAsync(tenantId, Guid.NewGuid(), "operator", 30, 10);
        var capacity = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.StartAsync(tenantId, Guid.NewGuid(), "operator", 30, 10));
        Assert.Equal("diagnostics.tenant_capacity_reached", capacity.ErrorCode);
        Assert.Equal(5, (await store.ListActiveTargetsAsync(now)).Count);

        time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal("Expired", (await service.GetRequiredAsync(tenantId, first.Id)).EffectiveStatus(time.GetUtcNow()));
        Assert.Empty(await store.ListActiveTargetsAsync(time.GetUtcNow()));
        Assert.NotNull(await service.StartAsync(tenantId, firstDevice, "operator", 30, 10));
    }

    [Fact]
    public async Task Trace_capture_is_bounded_correlated_and_redacted()
    {
        var now = new DateTimeOffset(2026, 10, 18, 1, 0, 0, TimeSpan.Zero);
        var time = new MutableTimeProvider(now);
        var store = new InMemoryDeviceDiagnosticStore();
        var ids = new SystemIdGenerator();
        var sessions = new DeviceDiagnosticService(store, ids, time);
        var capture = new DeviceDiagnosticCaptureService(store, ids, time);
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var session = await sessions.StartAsync(tenantId, deviceId, "operator", 300, 10);
        var frame = Encoding.UTF8.GetBytes("Authorization: Bearer secret-token\npassword=plain-text");

        for (var index = 0; index < 10; index++)
        {
            var outcome = await capture.RecordAsync(
                tenantId, deviceId, DeviceDiagnosticOperationKind.Command, "command-001", ["power.state"],
                frame, Encoding.UTF8.GetBytes("status=ok"),
                new { password = "payload-secret", value = index }, new { value = index * 2 },
                12.3456, index != 3, index == 3 ? "driver.failed" : null,
                index == 3 ? "token=another-secret" : null);
            Assert.Equal(index == 9 ? DiagnosticAppendOutcome.CapacityReached : DiagnosticAppendOutcome.Appended, outcome);
        }

        var stored = await sessions.GetRequiredAsync(tenantId, session.Id);
        Assert.Equal(DeviceDiagnosticSessionStatus.CapacityReached, stored.Status);
        Assert.Equal(10, stored.EntryCount);
        var traces = await sessions.ListTracesAsync(tenantId, session.Id);
        Assert.Equal(Enumerable.Range(1, 10).Select(value => (long)value), traces.Select(item => item.Sequence));
        var first = traces[0];
        Assert.Equal("command-001", first.CorrelationId);
        Assert.Contains("[REDACTED]", first.RequestFrame!.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", first.RequestFrame.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("payload-secret", first.DecodedPayload, StringComparison.Ordinal);
        Assert.Equal(12.346, first.DurationMilliseconds);
        Assert.Empty(await store.ListActiveTargetsAsync(time.GetUtcNow()));
        Assert.Equal(DiagnosticAppendOutcome.NoActiveSession, await capture.RecordAsync(
            tenantId, deviceId, DeviceDiagnosticOperationKind.Poll, null, [], null, null, null, null,
            1, true, null, null));
    }

    [Fact]
    public void Frames_and_payloads_are_truncated_with_integrity_evidence()
    {
        var frame = DiagnosticSanitizer.FormatFrame(Enumerable.Repeat((byte)'A', 5_000).ToArray());
        var payload = DiagnosticSanitizer.FormatPayload(new string('B', 20_000));

        Assert.NotNull(frame);
        Assert.True(frame.Truncated);
        Assert.Equal(5_000, frame.OriginalBytes);
        Assert.Equal(DiagnosticSanitizer.MaxFrameBytes, frame.Content.Length);
        Assert.Equal(64, frame.Sha256.Length);
        Assert.NotNull(payload);
        Assert.EndsWith("…[TRUNCATED]", payload, StringComparison.Ordinal);
    }

    private sealed class MutableTimeProvider(DateTimeOffset value) : TimeProvider
    {
        private DateTimeOffset _value = value;
        public override DateTimeOffset GetUtcNow() => _value;
        public void Advance(TimeSpan valueToAdd) => _value += valueToAdd;
    }
}
