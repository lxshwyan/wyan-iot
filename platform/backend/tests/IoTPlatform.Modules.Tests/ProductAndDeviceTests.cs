using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Application.Messaging;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class ProductAndDeviceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Product_profile_is_normalized_and_versioned()
    {
        var service = new ProductProfileService(
            new InMemoryProductProfileStore(),
            new SequentialIdGenerator(),
            new FixedTimeProvider(Now));

        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var profile = await service.CreateAsync(new(tenantId, " UPS ", " Vendor ", " Model-A "));

        Assert.Equal(tenantId, profile.TenantId);
        Assert.Equal("UPS", profile.Name);
        Assert.Equal("Vendor", profile.Manufacturer);
        Assert.Equal(1, profile.Version);
        Assert.False(profile.Published);
        Assert.Equal(Now, profile.CreatedAt);
    }

    [Fact]
    public async Task Product_profiles_are_isolated_by_tenant()
    {
        var tenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var service = new ProductProfileService(
            new InMemoryProductProfileStore(),
            new SequentialIdGenerator(),
            new FixedTimeProvider(Now));

        var productA = await service.CreateAsync(new(tenantA, "UPS", "Vendor", "Model-A"));
        await service.CreateAsync(new(tenantB, "UPS", "Vendor", "Model-A"));

        Assert.Single(await service.ListAsync(tenantA));
        await Assert.ThrowsAsync<ResourceNotFoundException>(async () =>
            await service.GetRequiredAsync(tenantB, productA.Id));
    }

    [Fact]
    public async Task Tenant_dashboard_is_revisioned_validated_and_isolated()
    {
        var tenantId = Guid.NewGuid();
        var service = new TenantDashboardService(
            new InMemoryTenantDashboardStore(), new SequentialIdGenerator(), new FixedTimeProvider(Now));
        var widgets = new[]
        {
            new DashboardWidget("devices", "device-metric", "设备", 0, 0, 3, 2, JsonSerializer.SerializeToElement(new { }))
        };
        var created = await service.SaveAsync(tenantId, "运行概览", widgets, 0);
        var updated = await service.SaveAsync(tenantId, "IDC 运行概览", widgets, created.Revision);

        Assert.Equal(2, updated.Revision);
        Assert.Equal("IDC 运行概览", (await service.FindAsync(tenantId))?.Name);
        var conflict = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.SaveAsync(tenantId, "过期修改", widgets, created.Revision));
        Assert.Equal("dashboard.revision_conflict", conflict.ErrorCode);
        Assert.Null(await service.FindAsync(Guid.NewGuid()));
    }

    [Fact]
    public void Profile_schema_subset_validates_command_payloads_without_vendor_types()
    {
        const string schema = """
            {
              "type": "object",
              "required": ["durationMs"],
              "properties": {
                "durationMs": { "type": "integer", "minimum": 100, "maximum": 5000 }
              },
              "additionalProperties": false
            }
            """;

        Assert.Empty(ProfileSchemaValidator.ValidateInstance(schema, "{\"durationMs\":1000}"));
        var issues = ProfileSchemaValidator.ValidateInstance(schema, "{\"durationMs\":50,\"raw\":true}");
        Assert.Contains(issues, issue => issue.Code == "schema.minimum");
        Assert.Contains(issues, issue => issue.Code == "schema.additional_property");
    }

    [Fact]
    public void Alibaba_tsl_import_and_export_preserve_platform_capabilities()
    {
        using var tsl = JsonDocument.Parse("""
            {
              "schema": "https://iotx-tsl.oss-ap-southeast-1.aliyuncs.com/schema.json",
              "profile": { "version": "1.0", "productKey": "sample" },
              "properties": [
                { "identifier": "Temperature", "name": "温度", "accessMode": "readOnly", "dataType": { "type": "float", "specs": { "min": "-40", "max": "125", "step": "0.1", "unit": "℃" } } },
                { "identifier": "DoorOpen", "name": "开门输出", "accessMode": "readWrite", "dataType": { "type": "bool", "specs": { "0": "关闭", "1": "打开" } } }
              ],
              "events": [
                { "identifier": "ForcedOpen", "name": "强行开门", "outputData": [
                  { "identifier": "zone", "name": "区域", "required": true, "dataType": { "type": "int", "specs": { "min": "1", "max": "64" } } }
                ] }
              ],
              "services": [
                { "identifier": "OpenDoor", "name": "远程开门", "inputData": [
                  { "identifier": "durationMs", "name": "开门时长", "required": true, "dataType": { "type": "int", "specs": { "min": "100", "max": "30000" } } }
                ] }
              ]
            }
            """);

        var translated = AliyunTslTranslator.Import(tsl.RootElement);

        var temperature = Assert.Single(translated.Properties, point => point.PointId == "temperature");
        Assert.Equal("temperature", temperature.PointId);
        Assert.Equal(1, temperature.Precision);
        Assert.Equal("℃", temperature.Unit);
        Assert.Contains(translated.Properties, point => point.PointId == "dooropen");
        var alarm = Assert.Single(translated.Events);
        Assert.Equal("forcedopen", alarm.EventType);
        Assert.Empty(ProfileSchemaValidator.ValidateInstance(alarm.PayloadSchema, "{\"zone\":7}"));
        Assert.Equal("opendoor", Assert.Single(translated.Functions).FunctionId);

        var profile = ProductProfile.CreateDraft(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "门禁", "Vendor", "AC-1", 1,
            "mqtt.normalized", "1.x", "{}", "{}", translated.Properties,
            translated.Functions, translated.Events,
            translated.WidgetHints, "1.x", Now);
        var exported = AliyunTslTranslator.Export(profile);
        Assert.Equal(2, exported.GetProperty("properties").GetArrayLength());
        Assert.Equal("forcedopen", exported.GetProperty("events")[0].GetProperty("identifier").GetString());
        Assert.Equal("opendoor", exported.GetProperty("services")[0].GetProperty("identifier").GetString());
    }

    [Fact]
    public async Task Published_profile_is_immutable_and_next_version_reports_breaking_changes()
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var service = new ProductProfileService(
            new InMemoryProductProfileStore(),
            new SequentialIdGenerator(),
            new FixedTimeProvider(Now));
        var draft = await service.CreateAsync(new(
            tenantId,
            "UPS",
            "Vendor",
            "Model-A",
            DriverId: "simulator"));
        var point = PointDefinition.Create(
            "input.voltage",
            "Input voltage",
            CapabilityDataType.Decimal,
            PointAccessMode.Read,
            unit: "V",
            samplingMode: SamplingMode.Push);
        draft = await service.ReplaceDraftDefinitionAsync(new(
            tenantId,
            draft.Id,
            draft.Revision,
            draft.Name,
            draft.DriverId,
            draft.DriverVersionRange,
            draft.TransportConfigSchema,
            draft.DeviceConfigSchema,
            [point],
            [],
            [],
            null,
            "1.x"));
        var published = await service.PublishAsync(tenantId, draft.Id, draft.Revision);

        Assert.True(published.Published);
        Assert.NotNull(published.Checksum);
        await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.ReplaceDraftDefinitionAsync(new(
                tenantId,
                published.Id,
                published.Revision,
                published.Name,
                published.DriverId,
                published.DriverVersionRange,
                "{}",
                "{}",
                [],
                [],
                [],
                null,
                "1.x")));

        var next = await service.CreateNextVersionAsync(tenantId, published.Id);
        next = await service.ReplaceDraftDefinitionAsync(new(
            tenantId,
            next.Id,
            next.Revision,
            next.Name,
            next.DriverId,
            next.DriverVersionRange,
            next.TransportConfigSchema,
            next.DeviceConfigSchema,
            [],
            [],
            [],
            null,
            "1.x"));
        var compatibility = await service.CheckCompatibilityAsync(tenantId, next.Id);

        Assert.False(compatibility.BackwardCompatible);
        Assert.Contains(compatibility.Issues, issue => issue.Code == "capability.removed");
        var error = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.PublishAsync(tenantId, next.Id, next.Revision));
        Assert.Equal("product.incompatible_version", error.ErrorCode);
    }

    [Fact]
    public async Task Parent_device_from_another_tenant_is_not_visible()
    {
        var tenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var profileId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var store = new InMemoryDeviceStore();
        var service = CreateDeviceService(store);
        var parent = await service.CreateAsync(new(tenantA, profileId, null, "报警主机", "panel-1"));

        var exception = await Assert.ThrowsAsync<ResourceNotFoundException>(async () =>
            await service.CreateAsync(new(tenantB, profileId, parent.Id, "回路 1", "loop-1")));

        Assert.Equal("device.parent_not_found", exception.ErrorCode);
    }

    [Fact]
    public async Task External_device_id_is_unique_inside_a_tenant()
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var profileId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var service = CreateDeviceService(new InMemoryDeviceStore());

        await service.CreateAsync(new(tenantId, profileId, null, "UPS A", "ups-1"));
        var exception = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.CreateAsync(new(tenantId, profileId, null, "UPS B", "UPS-1")));

        Assert.Equal("device.external_id_duplicate", exception.ErrorCode);
    }

    [Fact]
    public async Task Device_requires_a_credential_to_activate_and_decommission_revokes_it()
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var profileId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var credentialStore = new InMemoryDeviceCredentialStore();
        var connectionStore = new InMemoryDeviceConnectionStateStore();
        var service = new DeviceService(
            new InMemoryDeviceStore(),
            credentialStore,
            connectionStore,
            new SequentialIdGenerator(),
            new FixedTimeProvider(Now));
        var device = await service.CreateAsync(new(
            tenantId,
            profileId,
            null,
            "Gateway",
            "gateway-1",
            DeviceKind.Gateway));

        var credentialRequired = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.ActivateAsync(tenantId, device.Id, device.Revision));
        Assert.Equal("device.credential_required", credentialRequired.ErrorCode);

        var issued = await service.IssueCredentialAsync(
            tenantId,
            device.Id,
            DeviceCredentialType.ApiToken,
            "primary",
            Now.AddDays(30));
        Assert.NotEqual(issued.Secret, issued.Credential.SecretHash);
        Assert.True(issued.Credential.Verify(issued.Secret));
        device = await service.ActivateAsync(tenantId, device.Id, device.Revision);
        Assert.Equal(DeviceLifecycleStatus.Active, device.LifecycleStatus);

        device = await service.DecommissionAsync(tenantId, device.Id, device.Revision);
        Assert.Equal(DeviceLifecycleStatus.Decommissioned, device.LifecycleStatus);
        Assert.All(
            await credentialStore.ListAsync(tenantId, device.Id),
            credential => Assert.Equal(DeviceCredentialStatus.Revoked, credential.Status));
        Assert.Equal(
            DeviceConnectivity.Offline,
            (await connectionStore.FindAsync(tenantId, device.Id))?.Connectivity);
    }

    [Fact]
    public async Task Child_devices_inherit_parent_connection_mode_and_do_not_require_own_credentials()
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var profileId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var service = new DeviceService(
            new InMemoryDeviceStore(),
            new InMemoryDeviceCredentialStore(),
            new InMemoryDeviceConnectionStateStore(),
            new SequentialIdGenerator(),
            new FixedTimeProvider(Now));

        var parent = await service.CreateAsync(new(
            tenantId,
            profileId,
            null,
            "Modbus gateway",
            "modbus-gateway-1",
            DeviceKind.Gateway,
            ConnectionMode: DeviceConnectionMode.DriverManaged));
        parent = await service.ActivateAsync(tenantId, parent.Id, parent.Revision);

        var child = await service.CreateAsync(new(
            tenantId,
            profileId,
            parent.Id,
            "Alarm input 1",
            "alarm-input-1",
            DeviceKind.Child));
        child = await service.ActivateAsync(tenantId, child.Id, child.Revision);

        Assert.Equal(DeviceLifecycleStatus.Active, parent.LifecycleStatus);
        Assert.Equal(DeviceConnectionMode.DriverManaged, parent.ConnectionMode);
        Assert.Equal(DeviceLifecycleStatus.Active, child.LifecycleStatus);
        Assert.Equal(DeviceConnectionMode.DriverManaged, child.ConnectionMode);

        var mqttParent = await service.CreateAsync(new(
            tenantId,
            profileId,
            null,
            "MQTT gateway",
            "mqtt-gateway-1",
            DeviceKind.Gateway,
            ConnectionMode: DeviceConnectionMode.PlatformAuthenticated));
        await service.IssueCredentialAsync(
            tenantId,
            mqttParent.Id,
            DeviceCredentialType.ApiToken,
            "mqtt-primary",
            Now.AddDays(30));
        mqttParent = await service.ActivateAsync(tenantId, mqttParent.Id, mqttParent.Revision);

        var mqttChild = await service.CreateAsync(new(
            tenantId,
            profileId,
            mqttParent.Id,
            "Alarm input 2",
            "alarm-input-2",
            DeviceKind.Child,
            ConnectionMode: DeviceConnectionMode.DriverManaged));
        mqttChild = await service.ActivateAsync(tenantId, mqttChild.Id, mqttChild.Revision);

        Assert.Equal(DeviceConnectionMode.PlatformAuthenticated, mqttChild.ConnectionMode);
        Assert.Equal(DeviceLifecycleStatus.Active, mqttChild.LifecycleStatus);
    }

    [Fact]
    public async Task Ingestion_buffer_is_bounded_and_preserves_message_order()
    {
        IBoundedMessageBuffer<int> buffer = new ChannelMessageBuffer<int>(capacity: 2);
        await buffer.WriteAsync(1);
        await buffer.WriteAsync(2);

        await using var reader = buffer.ReadAllAsync().GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(1, reader.Current);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(2, reader.Current);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChannelMessageBuffer<int>(capacity: 0));
    }

    [Fact]
    public async Task Tenant_roles_and_explicit_deny_are_enforced()
    {
        var store = new InMemoryTenantAccessStore();
        var tenant = Tenant.Create(Guid.NewGuid(), "Tenant A", Now);
        await store.AddTenantAsync(tenant);
        await store.UpsertMembershipAsync(
            TenantMembership.Create(tenant.Id, "operator-1", TenantRole.Operator, Now));
        var access = new TenantAccessService(store);
        var actor = new ActorPrincipal("operator-1", null);

        await access.EnsureAuthorizedAsync(
            actor,
            tenant.Id,
            PlatformActions.CommandsExecute,
            "device",
            Guid.NewGuid());

        await store.AddGrantAsync(ResourceGrant.Create(
            Guid.NewGuid(),
            tenant.Id,
            actor.SubjectId,
            "device",
            null,
            PlatformActions.CommandsExecute,
            GrantEffect.Deny,
            Now));

        var exception = await Assert.ThrowsAsync<AccessDeniedException>(async () =>
            await access.EnsureAuthorizedAsync(
                actor,
                tenant.Id,
                PlatformActions.CommandsExecute,
                "device",
                Guid.NewGuid()));
        Assert.Equal("access.explicitly_denied", exception.ErrorCode);
    }

    [Fact]
    public async Task Tenant_membership_never_grants_access_to_another_tenant()
    {
        var store = new InMemoryTenantAccessStore();
        var tenantA = Tenant.Create(Guid.NewGuid(), "Tenant A", Now);
        var tenantB = Tenant.Create(Guid.NewGuid(), "Tenant B", Now);
        await store.AddTenantAsync(tenantA);
        await store.AddTenantAsync(tenantB);
        await store.UpsertMembershipAsync(
            TenantMembership.Create(tenantA.Id, "viewer-1", TenantRole.Viewer, Now));

        var exception = await Assert.ThrowsAsync<AccessDeniedException>(async () =>
            await new TenantAccessService(store).EnsureAuthorizedAsync(
                new ActorPrincipal("viewer-1", null),
                tenantB.Id,
                PlatformActions.DevicesRead,
                "device"));
        Assert.Equal("access.tenant_denied", exception.ErrorCode);
    }

    private sealed class SequentialIdGenerator : IIdGenerator
    {
        private int _value;

        public Guid NewGuid()
        {
            var bytes = new byte[16];
            BitConverter.GetBytes(Interlocked.Increment(ref _value)).CopyTo(bytes, 0);
            return new Guid(bytes);
        }
    }

    private static DeviceService CreateDeviceService(InMemoryDeviceStore store) =>
        new(
            store,
            new InMemoryDeviceCredentialStore(),
            new InMemoryDeviceConnectionStateStore(),
            new SequentialIdGenerator(),
            new FixedTimeProvider(Now));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
