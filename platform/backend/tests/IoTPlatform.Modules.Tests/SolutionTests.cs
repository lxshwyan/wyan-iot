using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Solutions;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class SolutionTests
{
    [Fact]
    public void Idc_package_has_deployable_drafts_and_only_requires_gateway_drivers()
    {
        var package = SolutionPackageCatalog.GetRequired("idc-essentials", "1.0.0");

        Assert.Equal("1.0.0", package.Version);
        Assert.Equal(5, package.Products.Count);
        Assert.Equal(4, package.Groups.Count);
        Assert.Equal(
            ["core.modbus-tcp", "core.modbus-rtu", "core.bacnet-ip"],
            package.RequiredDriverIds);
        Assert.DoesNotContain("mqtt.normalized", package.RequiredDriverIds);
        Assert.Contains(package.NextTasks, item => item.TaskId == "connect-video");
    }

    [Fact]
    public async Task Installation_is_resumable_idempotent_and_optimistically_locked()
    {
        var tenantId = Guid.NewGuid();
        var package = SolutionPackageCatalog.GetRequired("idc-essentials", "1.0.0");
        var store = new InMemorySolutionInstallationStore();
        var service = new SolutionInstallationService(store, new SystemIdGenerator(), TimeProvider.System);

        var started = await service.StartOrResumeAsync(tenantId, package);
        var resourceId = SolutionResourceId.Create(started.Id, "product.environment");
        var recorded = await service.RecordResourceAsync(
            started,
            "product.environment",
            "product-profile",
            resourceId,
            "机房环境传感器");
        var replayed = await service.RecordResourceAsync(
            recorded,
            "product.environment",
            "product-profile",
            resourceId,
            "机房环境传感器");

        Assert.Equal(recorded.Revision, replayed.Revision);
        Assert.Single(replayed.Resources);
        Assert.Equal(resourceId, SolutionResourceId.Create(started.Id, "product.environment"));

        var stale = started.RecordResource(
            "group.environment",
            "device-group",
            Guid.NewGuid(),
            "环境与消防",
            DateTimeOffset.UtcNow);
        Assert.False(await store.TryUpdateAsync(stale, started.Revision));

        var completed = await service.CompleteAsync(recorded);
        Assert.Equal(SolutionInstallationStatus.Completed, completed.Status);
        Assert.Same(completed, await service.StartOrResumeAsync(tenantId, package));
    }

    [Fact]
    public void Resource_identifier_rejects_empty_installation_id()
    {
        var error = Assert.Throws<DomainRuleException>(() =>
            SolutionResourceId.Create(Guid.Empty, "product.environment"));

        Assert.Equal("solution.resource_id_invalid", error.ErrorCode);
    }

    [Fact]
    public void Latest_idc_package_is_additive_and_artifact_digest_rejects_tampering()
    {
        var package = SolutionPackageCatalog.GetRequired("idc-essentials");

        Assert.Equal("1.1.0", package.Version);
        Assert.Equal(7, package.Products.Count);
        Assert.Equal(5, package.Groups.Count);
        Assert.Contains(package.Products, item => item.TemplateId == "snmp-rfc1628-ups");
        Assert.Contains(package.Products, item => item.TemplateId == "redfish-server-bmc");

        var artifact = SolutionPackageArtifacts.Create(package);
        var validated = SolutionPackageArtifacts.Validate(artifact);
        Assert.Equal(package, validated.Definition);

        var error = Assert.Throws<DomainRuleException>(() =>
            SolutionPackageArtifacts.Validate(artifact with { Name = "被篡改模板" }));
        Assert.Equal("solution.artifact_digest_mismatch", error.ErrorCode);
    }

    [Fact]
    public void Artifact_json_rejects_unknown_fields()
    {
        var artifact = SolutionPackageArtifacts.Create(
            SolutionPackageCatalog.GetRequired("idc-essentials", "1.1.0"));
        var json = JsonSerializer.Serialize(artifact);
        var withUnknownField = $"{json[..^1]},\"unexpectedRuntimeSetting\":true}}";

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<SolutionPackageArtifact>(withUnknownField));
    }

    [Fact]
    public async Task Customer_overlay_is_scope_limited_and_import_is_idempotent()
    {
        var tenantId = Guid.NewGuid();
        var baseline = SolutionPackageCatalog.GetRequired("idc-essentials", "1.1.0");
        var overlay = baseline with
        {
            PackageId = "customer-a-idc",
            Version = "1.0.0",
            Name = "客户 A 机房监控",
            DashboardName = "客户 A 运维总览",
            Products = baseline.Products.Select(item => item.StepId == "product.environment"
                ? item with { Name = "A 区环境传感器" }
                : item).ToArray(),
        };
        SolutionPackageArtifacts.ValidateCustomerOverlay(baseline, overlay);
        var artifact = SolutionPackageArtifacts.Create(
            overlay,
            SolutionPackageKind.CustomerOverlay,
            baseline.PackageId,
            baseline.Version);
        var store = new InMemorySolutionPackageStore();
        var service = new SolutionPackageRegistrationService(store, new SystemIdGenerator(), TimeProvider.System);

        var first = await service.ImportAsync(tenantId, artifact, "tester");
        var replay = await service.ImportAsync(tenantId, artifact, "tester");

        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(SolutionPackageKind.CustomerOverlay, first.Kind);
        Assert.Equal("idc-essentials", first.BasePackageId);

        var invalid = overlay with
        {
            RequiredDriverIds = [.. overlay.RequiredDriverIds, "forbidden.driver"],
        };
        var error = Assert.Throws<DomainRuleException>(() =>
            SolutionPackageArtifacts.ValidateCustomerOverlay(baseline, invalid));
        Assert.Equal("solution.overlay_scope_invalid", error.ErrorCode);
    }
}
