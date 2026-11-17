using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Maintenance;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class MaintenanceTests
{
    [Fact]
    public async Task Firmware_and_rollout_are_immutable_intent_linked_to_a_command_batch()
    {
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var service = new MaintenanceService(new InMemoryMaintenanceStore(), new SystemIdGenerator(), TimeProvider.System);
        var package = await service.CreateFirmwareAsync(
            tenantId, profileId, "控制器固件", "2.1.0", new Uri("https://downloads.example.test/fw.bin"),
            new string('a', 64), 1024);
        var task = await service.CreateTaskAsync(
            tenantId, MaintenanceTaskKind.Ota, "机房分批升级", package.Id, [deviceId],
            "firmware.update", JsonSerializer.SerializeToElement(new { packageId = package.Id }), 4);

        var submitted = await service.AttachBatchAsync(tenantId, task.Id, batchId);
        var cancelled = await service.RequestCancellationAsync(tenantId, task.Id);

        Assert.Equal(batchId, submitted.CommandBatchId);
        Assert.Equal(MaintenanceTaskStatus.Submitted, submitted.Status);
        Assert.Equal(MaintenanceTaskStatus.CancellationRequested, cancelled.Status);
        Assert.Equal(3, cancelled.Revision);
    }

    [Fact]
    public void Firmware_requires_https_checksum_and_bounded_size()
    {
        var error = Assert.Throws<DomainRuleException>(() => FirmwarePackage.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "固件", "1.0",
            new Uri("http://example.test/fw.bin"), "invalid", 0, DateTimeOffset.UtcNow));
        Assert.Equal("maintenance.firmware_uri_invalid", error.ErrorCode);
    }
}
