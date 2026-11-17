using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Diagnostics;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class DataPipelineTests
{
    [Fact]
    public async Task Verified_failure_keeps_order_timing_and_redacted_values_without_cross_tenant_access()
    {
        var store = new InMemoryPlatformDocumentStore(); var clock = new PipelineClock();
        var service = new DataPipelineDiagnostics(store, clock, new());
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        var capture = service.Begin("HTTP");
        capture.Identify(tenant, device, true, "packet-1", "correlation-1", clock.GetUtcNow().AddMinutes(-1), 1);
        capture.Complete(); capture.Start("Decode"); clock.Advance(TimeSpan.FromMilliseconds(12));
        capture.Complete(input: new { temperature = "bad", password = "must-not-leak" });
        capture.Start("Model"); capture.Fail(new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("product.value_invalid", "temperature必须是数值"));
        await capture.SaveAsync("Failed");
        var saved = await service.FindAsync(tenant, capture.Id);
        Assert.NotNull(saved); Assert.Equal(new[] { "Receive", "Decode", "Model" }, saved.Steps.Select(s => s.Stage));
        Assert.Equal(12, saved.Steps[1].DurationMilliseconds);
        Assert.Equal("product.value_invalid", saved.Steps[2].Code);
        Assert.DoesNotContain("must-not-leak", JsonSerializer.Serialize(saved));
        Assert.Null(await service.FindAsync(Guid.NewGuid(), capture.Id));
        Assert.Equal(device, (await service.QueryAsync(tenant, new(ParentId: device))).Items.Single().ParentId);
    }

    [Fact]
    public async Task Unverified_identity_never_persists_payload_and_repeated_attempts_are_sampled()
    {
        var service = new DataPipelineDiagnostics(new InMemoryPlatformDocumentStore(), new PipelineClock(), new());
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        for (var i = 0; i < 10; i++)
        {
            var capture = service.Begin("MQTT"); capture.Identify(tenant, device, false, "claimed-id");
            capture.Complete(input: new { value = "private-value" });
            await capture.SaveAsync("Rejected");
        }
        var records = await service.QueryAsync(tenant, new());
        Assert.Equal(1, records.Total);
        var saved = records.Items.Single().Read<DataPipelineRecord>();
        Assert.Null(saved.MessageId); Assert.False(saved.IdentityVerified);
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(saved));
    }

    [Fact]
    public async Task Expiry_and_per_device_limits_keep_retention_bounded()
    {
        var clock = new PipelineClock();
        var service = new DataPipelineDiagnostics(new InMemoryPlatformDocumentStore(), clock, new(1, 20, 1));
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        Guid first = default;
        for (var i = 0; i < 25; i++)
        {
            var capture = service.Begin("Driver"); first = i == 0 ? capture.Id : first;
            capture.Identify(tenant, device, true); capture.Complete(); await capture.SaveAsync("Stored");
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Equal(20, (await service.QueryAsync(tenant, new())).Total);
        Assert.Null(await service.FindAsync(tenant, first));
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, (await service.QueryAsync(tenant, new())).Total);
        Assert.Equal(20, await service.PurgeExpiredAsync());
    }

    [Fact]
    public async Task Local_final_trace_keeps_the_persist_receipt_over_an_older_cloud_buffer_snapshot()
    {
        var clock = new PipelineClock();
        var service = new DataPipelineDiagnostics(new InMemoryPlatformDocumentStore(), clock, new());
        var capture = service.Begin("Driver");
        capture.Identify(Guid.NewGuid(), Guid.NewGuid(), true, "durable-message");
        capture.Start("Collect"); capture.Complete(); capture.Start("Queue"); capture.Complete("Buffered");
        await capture.SaveAsync("Buffered");
        clock.Advance(TimeSpan.FromSeconds(2));
        var recovery = await service.ResumeAsync(capture.Snapshot("Buffered"));
        for (var i = 0; i < 15; i++)
        {
            recovery.Start("Recovery"); recovery.Complete(); recovery.Start("Persist");
            recovery.Fail("edge.transport_unavailable", "等待恢复");
        }
        clock.Advance(TimeSpan.FromSeconds(1));
        recovery.Start("Persist"); recovery.Complete(output: new { accepted = true });
        var local = recovery.Snapshot("StoredLate");
        var forwarded = await service.ResumeAsync(local);
        await forwarded.SaveAsync(local.State);
        await capture.SaveAsync("Buffered");
        var saved = await service.FindAsync(local.TenantId, local.Id);
        Assert.NotNull(saved); Assert.Equal("StoredLate", saved.State);
        Assert.Equal("Collect", saved.Steps[0].Stage);
        Assert.InRange(saved.Steps.Count, 1, 24);
        Assert.Equal("Persist", saved.Steps[^1].Stage);
        Assert.Equal("Succeeded", saved.Steps[^1].Outcome);
        Assert.Contains("accepted", saved.Steps[^1].Output);
    }

    private sealed class PipelineClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 3, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }
}
