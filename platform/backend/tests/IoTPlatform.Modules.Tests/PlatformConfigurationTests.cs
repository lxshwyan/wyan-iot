using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Tenancy;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class PlatformConfigurationTests
{
    [Fact]
    public async Task Locations_and_provider_settings_are_tenant_scoped_and_optimistic()
    {
        var store = new InMemoryDeviceLocationStore(); var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        var location = DeviceLocation.Create(tenant, device, "Fixed", 0, 0, null, null, 300, 1, DateTimeOffset.UtcNow);
        Assert.True(await store.TrySaveAsync(location, 0)); Assert.False(await store.TrySaveAsync(location, 0));
        Assert.Null(await store.FindAsync(Guid.NewGuid(), device));
        Assert.False(await store.TryDeleteAsync(tenant, device, 2));
        Assert.True(await store.TrySaveAsync(location with { Revision = 2 }, 1));
        Assert.True(await store.TryDeleteAsync(tenant, device, 2));
        Assert.Throws<DomainRuleException>(() => DeviceLocation.Create(tenant, device, "Fixed", 181, 0, null, null, 300, 1, DateTimeOffset.UtcNow));
        Assert.Throws<DomainRuleException>(() => DeviceLocation.Create(tenant, device, "Telemetry", null, null, "same", "same", 300, 1, DateTimeOffset.UtcNow));
        Assert.Throws<DomainRuleException>(() => TenantMapSettings.Create(tenant, "javascript:alert(1)", 1, DateTimeOffset.UtcNow));
        var settings = TenantMapSettings.Create(tenant, TenantMapSettings.DefaultStyleUrl, 1, DateTimeOffset.UtcNow);
        Assert.True(await store.TrySaveSettingsAsync(settings, 0)); Assert.False(await store.TrySaveSettingsAsync(settings, 0));
    }

    [Fact]
    public async Task Multiple_dashboards_preserve_revisions_scope_and_isolation()
    {
        var store = new InMemoryVisualizationDashboardStore(); var tenant = Guid.NewGuid();
        var widget = new DashboardWidget("metric", "device-metric", "设备数", 0, 0, 3, 2, JsonSerializer.SerializeToElement(new { }));
        var first = VisualizationDashboard.Create(Guid.NewGuid(), tenant, "农田", "Field", null, [widget], DateTimeOffset.UtcNow);
        var second = VisualizationDashboard.Create(Guid.NewGuid(), tenant, "社区", "Operations", null, [widget], DateTimeOffset.UtcNow);
        Assert.True(await store.TrySaveAsync(first, 0)); Assert.True(await store.TrySaveAsync(second, 0));
        Assert.Equal(2, (await store.ListAsync(tenant)).Count); Assert.Empty(await store.ListAsync(Guid.NewGuid()));
        var updated = first.Replace("农田监控", "Monitoring", null, [widget], 1, DateTimeOffset.UtcNow);
        Assert.True(await store.TrySaveAsync(updated, 1)); Assert.False(await store.TrySaveAsync(updated, 1));
        Assert.Throws<DomainRuleException>(() => first.Replace("x", "Monitoring", null, [widget], 2, DateTimeOffset.UtcNow));
        Assert.Throws<DomainRuleException>(() => VisualizationDashboard.Create(Guid.NewGuid(), tenant, "重叠", "Field", null, [widget, widget with { WidgetId = "other" }], DateTimeOffset.UtcNow));
        Assert.False(await store.TryDeleteAsync(tenant, first.Id, 1)); Assert.True(await store.TryDeleteAsync(tenant, first.Id, 2));
    }

    [Fact]
    public async Task Editing_a_rule_creates_a_draft_version_and_publication_replaces_the_old_version()
    {
        var store = new InMemoryRuleStore(); var service = new RuleService(store, TimeProvider.System); var tenant = Guid.NewGuid();
        var condition = RuleCondition.Create(Guid.NewGuid(), "temperature", RuleComparison.GreaterThan, 30, 1);
        var first = await service.CreateAsync(tenant, "高温", "high", AlarmSeverity.Warning, condition, 60, 10, null);
        await service.PublishAsync(tenant, first.Id);
        var next = await service.CreateAsync(tenant, "高温", "high", AlarmSeverity.Warning, condition with { Threshold = 35 }, 60, 10, null, sourceRuleId: first.Id);
        Assert.Equal(first.RuleKey, next.RuleKey); Assert.Equal(2, next.Version); Assert.Equal(RuleStatus.Draft, next.Status);
        Assert.Equal(first.Id, Assert.Single(await store.ListPublishedAsync(tenant)).Id);
        await service.PublishAsync(tenant, next.Id);
        Assert.Equal(next.Id, Assert.Single(await store.ListPublishedAsync(tenant)).Id);
    }

    [Fact]
    public void Industry_templates_are_valid_models_and_resource_definitions_without_device_samples()
    {
        foreach (var id in new[] { "mqtt-agriculture-sensor", "mqtt-community-meter", "mqtt-location-tracker" })
        {
            var template = ProductProfileTemplates.GetRequired(id);
            var profile = ProductProfile.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), template.Name, "Configured vendor", id, 1,
                template.DriverId, template.DriverVersionRange, template.TransportConfigSchema, template.DeviceConfigSchema,
                template.Properties, template.Functions, template.Events, template.WidgetHints, template.PlatformContractRange, DateTimeOffset.UtcNow);
            Assert.Equal(ProfileStatus.Published, profile.Publish(DateTimeOffset.UtcNow).Status);
        }
        Assert.NotEmpty(SolutionPackageCatalog.GetRequired("agriculture-monitoring").Products);
        foreach (var package in SolutionPackageCatalog.ListLatest()) SolutionPackageArtifacts.Create(package);
        Assert.NotEmpty(SolutionPackageCatalog.GetRequired("community-facilities").Products);
    }
}
