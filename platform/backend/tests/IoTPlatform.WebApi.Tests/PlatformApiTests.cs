using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using IoTPlatform.BuildingBlocks.Contracts.Devices;
using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Contracts.Commands;
using IoTPlatform.BuildingBlocks.Contracts.Rules;
using IoTPlatform.BuildingBlocks.Contracts.Solutions;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Video;
using IoTPlatform.Modules.Operations;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class PlatformApiTests : IClassFixture<SimulatorApiFactory>
{
    private readonly HttpClient _client;
    private readonly WebApplicationFactory<Program> _factory;

    public PlatformApiTests(SimulatorApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Health_endpoint_reports_the_service()
    {
        var response = await _client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("IoTPlatform.WebApi", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Product_and_child_device_can_be_created_through_the_public_api()
    {
        var tenant = await CreateTenantAsync();
        var tenantId = tenant.Id;
        var productResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenantId,
                "消防报警主机",
                "示例厂商",
                "Panel-A",
                DriverId: "simulator"));
        productResponse.EnsureSuccessStatusCode();
        var product = await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>();
        Assert.NotNull(product);
        var publishResponse = await _client.PostAsJsonAsync(
            $"/api/v1/products/{product.Id}/publish?tenantId={tenantId}",
            new PublishProfileRequest(product.Revision));
        publishResponse.EnsureSuccessStatusCode();

        var parentResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(tenantId, product.Id, null, "报警主机 1", "panel-1"));
        parentResponse.EnsureSuccessStatusCode();
        var parent = await parentResponse.Content.ReadFromJsonAsync<DeviceResponse>();
        Assert.NotNull(parent);

        var childResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(tenantId, product.Id, parent.Id, "回路 1", "loop-1"));
        childResponse.EnsureSuccessStatusCode();
        var child = await childResponse.Content.ReadFromJsonAsync<DeviceResponse>();

        Assert.NotNull(child);
        Assert.Equal(parent.Id, child.ParentDeviceId);
        Assert.Equal(parent.ConnectionMode, child.ConnectionMode);
    }

    [Fact]
    public async Task Device_list_and_detail_expose_current_connectivity_and_last_seen()
    {
        var tenant = await CreateTenantAsync();
        var productResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id,
                "机房温湿度传感器",
                "Test",
                $"TH-{Guid.NewGuid():N}",
                DriverId: "simulator"));
        productResponse.EnsureSuccessStatusCode();
        var product = await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>()
            ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/products/{product.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(product.Revision))).EnsureSuccessStatusCode();

        var deviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(
                tenant.Id,
                product.Id,
                null,
                "A 区温湿度传感器",
                $"sensor-{Guid.NewGuid():N}"));
        deviceResponse.EnsureSuccessStatusCode();
        var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceResponse>()
            ?? throw new InvalidOperationException();
        var observedAt = DateTimeOffset.UtcNow.AddSeconds(-2);

        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeviceService>()
                .RecordOnlineAsync(tenant.Id, device.Id, "api-test-session", observedAt);
        }

        using var listDocument = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/devices/?tenantId={tenant.Id}"));
        var listedDevice = Assert.Single(listDocument.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("Online", listedDevice.GetProperty("connectivity").GetString());
        Assert.Equal(observedAt, listedDevice.GetProperty("lastSeenAt").GetDateTimeOffset());

        var detail = await _client.GetFromJsonAsync<DeviceResponse>(
            $"/api/v1/devices/{device.Id}?tenantId={tenant.Id}");
        Assert.NotNull(detail);
        Assert.Equal("Online", detail.Connectivity);
        Assert.Equal(observedAt, detail.LastSeenAt);
    }

    [Fact]
    public async Task Product_templates_and_aliyun_tsl_interoperability_are_available_through_the_public_api()
    {
        var tenant = await CreateTenantAsync();
        var templates = await _client.GetFromJsonAsync<ProductTemplateSummary[]>($"/api/v1/products/templates?tenantId={tenant.Id}");
        Assert.NotNull(templates);
        Assert.Contains(templates, item => item.TemplateId == "mqtt-alarm-panel" && item.EventCount == 2);

        var customName = $"现场温度模板-{Guid.NewGuid():N}";
        var createTemplate = await _client.PostAsJsonAsync(
            "/api/v1/products/templates",
            new CreateProductTemplateRequest(
                tenant.Id,
                customName,
                "环境监测",
                "用于验证租户模板的新增、修改、复用与删除。",
                "mqtt.normalized",
                "1.x",
                "{}",
                "{}",
                [new PointDefinitionDto("temperature", "温度", "Decimal", "Read", "℃", SamplingMode: "Push")],
                [],
                [],
                null,
                "1.x"));
        createTemplate.EnsureSuccessStatusCode();
        var customTemplate = await createTemplate.Content.ReadFromJsonAsync<ProductTemplateResponse>();
        Assert.NotNull(customTemplate);
        Assert.True(customTemplate.Editable);
        Assert.Equal("Tenant", customTemplate.Source);

        var updateTemplate = await _client.PutAsJsonAsync(
            $"/api/v1/products/templates/{customTemplate.TemplateId}",
            new ReplaceProductTemplateRequest(
                tenant.Id,
                customTemplate.Revision!.Value,
                $"{customName}-更新",
                customTemplate.Category,
                customTemplate.Description,
                customTemplate.DriverId,
                customTemplate.DriverVersionRange,
                customTemplate.TransportConfigSchema,
                customTemplate.DeviceConfigSchema,
                customTemplate.Properties,
                customTemplate.Functions,
                customTemplate.Events,
                customTemplate.WidgetHints,
                customTemplate.PlatformContractRange));
        updateTemplate.EnsureSuccessStatusCode();
        customTemplate = await updateTemplate.Content.ReadFromJsonAsync<ProductTemplateResponse>();
        Assert.NotNull(customTemplate);
        Assert.Equal(2, customTemplate.Revision);

        var customProductResponse = await _client.PostAsJsonAsync(
            $"/api/v1/products/templates/{customTemplate.TemplateId}",
            new CreateProductFromTemplateRequest(tenant.Id, "现场温度设备", "示例厂商", $"TS-{Guid.NewGuid():N}"));
        customProductResponse.EnsureSuccessStatusCode();
        var customProduct = await customProductResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>();
        Assert.NotNull(customProduct);
        Assert.Equal("temperature", Assert.Single(customProduct.Properties).PointId);

        var deleteTemplate = await _client.DeleteAsync(
            $"/api/v1/products/templates/{customTemplate.TemplateId}?tenantId={tenant.Id}&expectedRevision={customTemplate.Revision}");
        Assert.Equal(HttpStatusCode.NoContent, deleteTemplate.StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/products/templates/{customTemplate.TemplateId}?tenantId={tenant.Id}")).StatusCode);

        var fromTemplate = await _client.PostAsJsonAsync(
            "/api/v1/products/templates/modbus-tcp-access-controller",
            new CreateProductFromTemplateRequest(tenant.Id, "A区门禁控制器", "示例厂商", "AC-100"));
        fromTemplate.EnsureSuccessStatusCode();
        var templateProfile = await fromTemplate.Content.ReadFromJsonAsync<ProfileVersionResponse>();
        Assert.NotNull(templateProfile);
        Assert.Equal("core.modbus-tcp", templateProfile.DriverId);
        Assert.Contains(templateProfile.Functions, item => item.FunctionId == "door.open");

        var tsl = JsonSerializer.SerializeToElement(new
        {
            schema = "https://iotx-tsl.oss-ap-southeast-1.aliyuncs.com/schema.json",
            profile = new { version = "1.0", productKey = "sample" },
            properties = new object[]
            {
                new { identifier = "Temperature", name = "温度", accessMode = "readOnly", dataType = new { type = "float", specs = new { min = "-40", max = "125", step = "0.1", unit = "℃" } } }
            },
            events = Array.Empty<object>(),
            services = Array.Empty<object>()
        });
        var importedResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/import/aliyun-tsl",
            new ImportAliyunTslRequest(tenant.Id, "阿里温度传感器", "示例厂商", "TS-1", tsl, "mqtt.normalized", "1.x"));
        importedResponse.EnsureSuccessStatusCode();
        var imported = await importedResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>();
        Assert.NotNull(imported);
        Assert.Equal("temperature", Assert.Single(imported.Properties).PointId);

        var exported = JsonDocument.Parse(await _client.GetStringAsync($"/api/v1/products/{imported.Id}/export/aliyun-tsl?tenantId={tenant.Id}"));
        Assert.Equal("temperature", exported.RootElement.GetProperty("properties")[0].GetProperty("identifier").GetString());
    }

    [Fact]
    public async Task Rule_creation_is_scoped_to_a_profile_point_and_validates_linkage_parameters()
    {
        var tenant = await CreateTenantAsync();
        var profileResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id,
                "机柜环境控制器",
                "Test",
                $"Rack-{Guid.NewGuid():N}",
                DriverId: "simulator",
                Properties:
                [
                    new PointDefinitionDto("temperature", "机柜温度", "Decimal", "Read", "℃", Minimum: -20, Maximum: 100),
                ],
                Functions:
                [
                    new FunctionDefinitionDto(
                        "fan.set",
                        "设置风机",
                        """{"type":"object","required":["enabled"],"properties":{"enabled":{"type":"boolean"}},"additionalProperties":false}""",
                        "High",
                        "device",
                        5_000,
                        "Reject",
                        true,
                        true,
                        "DeviceAcknowledged"),
                ]));
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>() ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(profile.Revision))).EnsureSuccessStatusCode();
        var deviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(tenant.Id, profile.Id, null, "A01 机柜", $"rack-{Guid.NewGuid():N}"));
        deviceResponse.EnsureSuccessStatusCode();
        var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceResponse>() ?? throw new InvalidOperationException();

        var valid = new CreateRuleRequest(
            tenant.Id,
            "机柜温度过高",
            "temperature.threshold",
            "Warning",
            new RuleConditionDto(device.Id, "temperature", "GreaterThan", 35, 2),
            60,
            20,
            new RuleLinkageDto(device.Id, "fan.set", JsonSerializer.SerializeToElement(new { enabled = true }), 3));
        var unconfirmed = await _client.PostAsJsonAsync("/api/v1/rules/", valid);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        Assert.Equal("command.confirmation_required", JsonDocument.Parse(await unconfirmed.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        using var confirmedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/rules/") { Content = JsonContent.Create(valid) };
        confirmedRequest.Headers.Add("X-Control-Confirmation", "fan.set");
        var createdResponse = await _client.SendAsync(confirmedRequest);
        createdResponse.EnsureSuccessStatusCode();
        var created = await createdResponse.Content.ReadFromJsonAsync<RuleResponse>() ?? throw new InvalidOperationException();
        Assert.Equal(device.Id, created.Condition.DeviceId);
        Assert.Equal("temperature", created.Condition.PointId);

        var unknownPoint = await _client.PostAsJsonAsync(
            "/api/v1/rules/",
            valid with { Name = "错误点位", Condition = valid.Condition with { PointId = "unknown" } });
        Assert.Equal(HttpStatusCode.BadRequest, unknownPoint.StatusCode);
        Assert.Equal("rule.point_not_found", JsonDocument.Parse(await unknownPoint.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        var invalidParameters = await _client.PostAsJsonAsync(
            "/api/v1/rules/",
            valid with { Name = "错误参数", Linkage = valid.Linkage! with { Parameters = JsonSerializer.SerializeToElement(new { }) } });
        Assert.Equal(HttpStatusCode.BadRequest, invalidParameters.StatusCode);
        Assert.Equal("rule.linkage_parameters_invalid", JsonDocument.Parse(await invalidParameters.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Alarm_operations_api_escalates_notifies_and_requires_recovery_before_work_order_verification()
    {
        var tenant = await CreateTenantAsync();
        var groupResponse = await _client.PostAsJsonAsync(
            "/api/v1/incident-operations/responder-groups",
            new
            {
                tenantId = tenant.Id,
                name = "IDC 一线值班",
                memberSubjectIds = new[] { "development-admin" },
            });
        groupResponse.EnsureSuccessStatusCode();
        var group = JsonDocument.Parse(await groupResponse.Content.ReadAsStringAsync()).RootElement;
        var groupId = group.GetProperty("id").GetGuid();

        var policyResponse = await _client.PostAsJsonAsync(
            "/api/v1/incident-operations/policies",
            new
            {
                tenantId = tenant.Id,
                name = "严重告警立即建单",
                minimumSeverity = "Critical",
                autoCreateWorkOrder = true,
                stages = new[] { new { level = 1, responderGroupId = groupId, afterMinutes = 0 } },
            });
        policyResponse.EnsureSuccessStatusCode();

        var alarm = new Alarm(
            Guid.NewGuid(), tenant.Id, Guid.NewGuid(), Guid.NewGuid(), "temperature.high",
            AlarmSeverity.Critical, AlarmStatus.Active, "机柜温度 42°C", "operations-api-correlation",
            1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, null);
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAlarmStore>().UpsertAsync(alarm);
            await scope.ServiceProvider.GetRequiredService<IAlarmLifecycleObserver>()
                .ObserveAsync(alarm, AlarmLifecycleChange.Active);
        }

        var incidents = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/incident-operations/incidents?tenantId={tenant.Id}")).RootElement;
        Assert.Equal("Exhausted", Assert.Single(incidents.EnumerateArray()).GetProperty("status").GetString());
        var notifications = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/incident-operations/notifications?tenantId={tenant.Id}")).RootElement;
        var notification = Assert.Single(notifications.EnumerateArray());
        Assert.Equal("development-admin", notification.GetProperty("recipientSubjectId").GetString());
        (await _client.PostAsJsonAsync(
            $"/api/v1/incident-operations/notifications/{notification.GetProperty("id").GetGuid()}/read",
            new { tenantId = tenant.Id })).EnsureSuccessStatusCode();

        var workOrders = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/incident-operations/work-orders?tenantId={tenant.Id}")).RootElement;
        var workOrder = Assert.Single(workOrders.EnumerateArray());
        var workOrderId = workOrder.GetProperty("id").GetGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            await services.GetRequiredService<IDeviceStore>().AddAsync(Device.Create(alarm.DeviceId, tenant.Id, Guid.NewGuid(),
                null, "告警传感器", "alarm-sensor", alarm.FirstOccurredAt));
            var operations = services.GetRequiredService<IOperationsStore>();
            var original = (await operations.FindWorkOrderAsync(tenant.Id, workOrderId))!;
            var first = (await operations.FindIncidentByAlarmAsync(tenant.Id, alarm.Id))!;
            for (var index = 1; index <= 501; index++)
            {
                var newer = first with { Id = Guid.NewGuid(), AlarmId = Guid.NewGuid(), LastOccurredAt = first.LastOccurredAt.AddSeconds(index) };
                await operations.TryAddIncidentAsync(newer);
                await operations.AddWorkOrderAsync(original with { Id = Guid.NewGuid(), AlarmId = newer.AlarmId,
                    IncidentId = newer.Id, Number = $"WO-test-{index}", UpdatedAt = original.UpdatedAt.AddSeconds(index) });
            }
        }
        var alarmPage = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/alarms/query?tenantId={tenant.Id}&includeOperations=true");
        var linked = Assert.Single(alarmPage.GetProperty("items").EnumerateArray());
        Assert.Equal(workOrderId, linked.GetProperty("workOrderId").GetGuid());
        Assert.Equal("Exhausted", linked.GetProperty("incidentStatus").GetString());
        var linkedOrder = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/incident-operations/work-orders/{workOrderId}?tenantId={tenant.Id}");
        Assert.Equal(linked.GetProperty("workOrderNumber").GetString(), linkedOrder.GetProperty("number").GetString());
        async Task<HttpResponseMessage> Transition(string action, string? comment = null) =>
            await _client.PostAsJsonAsync(
                $"/api/v1/incident-operations/work-orders/{workOrderId}/transition",
                new { tenantId = tenant.Id, action, comment });

        (await Transition("accept")).EnsureSuccessStatusCode();
        (await Transition("start")).EnsureSuccessStatusCode();
        (await Transition("request-verification", "现场温度已恢复并观察 15 分钟")).EnsureSuccessStatusCode();
        var premature = await Transition("verify", "复核通过");
        Assert.Equal(HttpStatusCode.BadRequest, premature.StatusCode);
        Assert.Equal(
            "operations.work_order_alarm_not_recovered",
            JsonDocument.Parse(await premature.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        var recovered = alarm.Recover(DateTimeOffset.UtcNow);
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAlarmStore>().UpsertAsync(recovered);
            await scope.ServiceProvider.GetRequiredService<IAlarmLifecycleObserver>()
                .ObserveAsync(recovered, AlarmLifecycleChange.Recovered);
        }
        var verified = await Transition("verify", "复核通过");
        verified.EnsureSuccessStatusCode();
        Assert.Equal("Closed", JsonDocument.Parse(await verified.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());
        var activities = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/incident-operations/work-orders/{workOrderId}/activities?tenantId={tenant.Id}")).RootElement;
        Assert.Equal(5, activities.GetArrayLength());
    }

    [Fact]
    public async Task Tenant_dashboard_can_be_created_read_and_revision_protected()
    {
        var tenant = await CreateTenantAsync();
        var initial = JsonDocument.Parse(await _client.GetStringAsync($"/api/v1/dashboard/?tenantId={tenant.Id}"));
        Assert.Equal(JsonValueKind.Null, initial.RootElement.GetProperty("dashboard").ValueKind);
        var widget = new DashboardWidgetRequest(
            "devices", "device-metric", "设备", 0, 0, 3, 2,
            JsonSerializer.SerializeToElement(new { }));
        var savedResponse = await _client.PutAsJsonAsync(
            "/api/v1/dashboard/",
            new SaveDashboardRequest(tenant.Id, "IDC 运行概览", 0, [widget]));
        savedResponse.EnsureSuccessStatusCode();
        var saved = JsonDocument.Parse(await savedResponse.Content.ReadAsStringAsync());
        Assert.Equal(1, saved.RootElement.GetProperty("revision").GetInt64());

        var loaded = JsonDocument.Parse(await _client.GetStringAsync($"/api/v1/dashboard/?tenantId={tenant.Id}"));
        Assert.Equal("IDC 运行概览", loaded.RootElement.GetProperty("dashboard").GetProperty("name").GetString());

        var stale = await _client.PutAsJsonAsync(
            "/api/v1/dashboard/",
            new SaveDashboardRequest(tenant.Id, "过期修改", 0, [widget]));
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        var problem = JsonDocument.Parse(await stale.Content.ReadAsStringAsync());
        Assert.Equal("dashboard.revision_conflict", problem.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Idc_assets_support_hierarchy_rack_conflicts_and_atomic_import()
    {
        var tenant = await CreateTenantAsync();
        var profileResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id, "机柜服务器", "Test", $"Server-{Guid.NewGuid():N}", DriverId: "simulator"));
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>()
            ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(profile.Revision))).EnsureSuccessStatusCode();

        async Task<DeviceResponse> CreateDevice(string name)
        {
            var response = await _client.PostAsJsonAsync(
                "/api/v1/devices/",
                new CreateDeviceRequest(tenant.Id, profile.Id, null, name, $"server-{Guid.NewGuid():N}"));
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<DeviceResponse>() ?? throw new InvalidOperationException();
        }

        var firstDevice = await CreateDevice("服务器 01");
        var secondDevice = await CreateDevice("服务器 02");

        async Task<JsonElement> CreateNode(
            long expectedRevision, string kind, string code, string name, Guid? parentId = null, int? rackUnits = null)
        {
            var response = await _client.PostAsJsonAsync("/api/v1/assets/nodes", new
            {
                tenantId = tenant.Id,
                expectedCatalogueRevision = expectedRevision,
                parentId,
                kind,
                code,
                name,
                description = (string?)null,
                rackUnits,
            });
            response.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        }

        var site = await CreateNode(0, "Site", "SITE-A", "A 园区");
        var room = await CreateNode(1, "Room", "ROOM-101", "101 机房", site.GetProperty("id").GetGuid());
        var rack = await CreateNode(2, "Rack", "RACK-A01", "A01 机柜", room.GetProperty("id").GetGuid(), 42);

        var placed = await _client.PutAsJsonAsync(
            $"/api/v1/assets/devices/{firstDevice.Id}/placement",
            new
            {
                tenantId = tenant.Id,
                expectedCatalogueRevision = 3,
                nodeId = rack.GetProperty("id").GetGuid(),
                startUnit = 10,
                unitHeight = 2,
            });
        placed.EnsureSuccessStatusCode();

        var conflict = await _client.PutAsJsonAsync(
            $"/api/v1/assets/devices/{secondDevice.Id}/placement",
            new
            {
                tenantId = tenant.Id,
                expectedCatalogueRevision = 4,
                nodeId = rack.GetProperty("id").GetGuid(),
                startUnit = 11,
                unitHeight = 1,
            });
        Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
        Assert.Equal(
            "assets.rack_position_conflict",
            JsonDocument.Parse(await conflict.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        var invalidPreview = await _client.PostAsJsonAsync("/api/v1/assets/imports/preview", new
        {
            tenantId = tenant.Id,
            schemaVersion = "1.0",
            nodes = new object[]
            {
                new { kind = "Unknown", code = "BAD", name = "Bad", parentCode = (string?)null, description = (string?)null, rackUnits = (int?)null },
                new { kind = "Room", code = "ROOM-X", name = "Missing room", parentCode = "MISSING", description = (string?)null, rackUnits = (int?)null },
            },
            placements = new[]
            {
                new { deviceExternalId = "missing-device", nodeCode = "MISSING", startUnit = (int?)null, unitHeight = (int?)null },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPreview.StatusCode);
        var invalidProblem = JsonDocument.Parse(await invalidPreview.Content.ReadAsStringAsync());
        Assert.Equal("assets.import_validation_failed", invalidProblem.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal(3, invalidProblem.RootElement.GetProperty("issues").GetArrayLength());
        var unchanged = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/assets/catalogue?tenantId={tenant.Id}"));
        Assert.Equal(4, unchanged.RootElement.GetProperty("revision").GetInt64());

        var missingCollections = await _client.PostAsJsonAsync("/api/v1/assets/imports/preview", new
        {
            tenantId = tenant.Id,
            schemaVersion = "1.0",
            nodes = (object?)null,
            placements = (object?)null,
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingCollections.StatusCode);
        Assert.Equal(
            "assets.import_collections_required",
            JsonDocument.Parse(await missingCollections.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        var preview = await _client.PostAsJsonAsync("/api/v1/assets/imports/preview", new
        {
            tenantId = tenant.Id,
            schemaVersion = "1.0",
            nodes = new object[]
            {
                new { kind = "Rack", code = "RACK-B01", name = "B01 机柜", parentCode = "ROOM-201", description = (string?)null, rackUnits = (int?)42 },
                new { kind = "Room", code = "ROOM-201", name = "201 机房", parentCode = "SITE-B", description = (string?)null, rackUnits = (int?)null },
                new { kind = "Site", code = "SITE-B", name = "B 园区", parentCode = (string?)null, description = (string?)null, rackUnits = (int?)null },
            },
            placements = new[]
            {
                new { deviceExternalId = secondDevice.ExternalId, nodeCode = "RACK-B01", startUnit = (int?)1, unitHeight = (int?)2 },
            },
        });
        preview.EnsureSuccessStatusCode();
        var plan = JsonDocument.Parse(await preview.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(3, plan.GetProperty("createNodeCount").GetInt32());
        Assert.Equal(1, plan.GetProperty("createPlacementCount").GetInt32());

        var commit = await _client.PostAsync(
            $"/api/v1/assets/imports/{plan.GetProperty("id").GetGuid()}/commit?tenantId={tenant.Id}", null);
        commit.EnsureSuccessStatusCode();
        var catalogue = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/assets/catalogue?tenantId={tenant.Id}"));
        Assert.Equal(5, catalogue.RootElement.GetProperty("revision").GetInt64());
        Assert.Equal(6, catalogue.RootElement.GetProperty("nodes").GetArrayLength());
        Assert.Equal(2, catalogue.RootElement.GetProperty("placements").GetArrayLength());
    }

    [Fact]
    public async Task Idc_solution_can_be_previewed_installed_and_replayed_without_duplicate_resources()
    {
        var tenant = await CreateTenantAsync();

        var packages = await _client.GetFromJsonAsync<SolutionPackageSummaryResponse[]>(
            $"/api/v1/solutions/packages?tenantId={tenant.Id}");
        var package = Assert.Single(packages ?? [], item => item.PackageId == "idc-essentials");
        Assert.Contains(packages ?? [], item => item.PackageId == "agriculture-monitoring");
        Assert.Contains(packages ?? [], item => item.PackageId == "community-facilities");
        Assert.Equal("idc-essentials", package.PackageId);
        Assert.Equal("1.1.0", package.Version);
        Assert.Null(package.InstallationStatus);

        var plan = await _client.GetFromJsonAsync<SolutionPackagePlanResponse>(
            $"/api/v1/solutions/packages/idc-essentials/plan?tenantId={tenant.Id}");
        Assert.NotNull(plan);
        Assert.True(plan.Installable);
        Assert.False(plan.PreservesExistingDashboard);
        Assert.Equal(13, plan.Resources.Count);
        Assert.Equal(5, plan.Drivers.Count);
        Assert.All(plan.Resources, item => Assert.Equal("Create", item.Operation));

        var firstResponse = await _client.PostAsync(
            $"/api/v1/solutions/packages/idc-essentials/install?tenantId={tenant.Id}",
            null);
        firstResponse.EnsureSuccessStatusCode();
        var first = await firstResponse.Content.ReadFromJsonAsync<SolutionInstallationResponse>();
        Assert.NotNull(first);
        Assert.Equal("Completed", first.Status);
        Assert.Equal(13, first.Resources.Count);
        Assert.Equal(7, first.Resources.Count(item => item.ResourceType == "product-profile"));
        Assert.Equal(5, first.Resources.Count(item => item.ResourceType == "device-group"));
        Assert.Single(first.Resources, item => item.ResourceType == "dashboard");

        var replayResponse = await _client.PostAsync(
            $"/api/v1/solutions/packages/idc-essentials/install?tenantId={tenant.Id}",
            null);
        replayResponse.EnsureSuccessStatusCode();
        var replay = await replayResponse.Content.ReadFromJsonAsync<SolutionInstallationResponse>();
        Assert.NotNull(replay);
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(first.Revision, replay.Revision);
        Assert.Equal(
            first.Resources.Select(item => item.ResourceId).Order().ToArray(),
            replay.Resources.Select(item => item.ResourceId).Order().ToArray());

        var products = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/products/?tenantId={tenant.Id}&limit=100"));
        Assert.Equal(7, products.RootElement.GetProperty("items").GetArrayLength());
        var groups = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/fleet/groups?tenantId={tenant.Id}"));
        Assert.Equal(5, groups.RootElement.GetArrayLength());
        var dashboard = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/dashboard/?tenantId={tenant.Id}"));
        Assert.Equal(
            "IDC 运行概览",
            dashboard.RootElement.GetProperty("dashboard").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Idc_solution_preserves_an_existing_dashboard()
    {
        var tenant = await CreateTenantAsync();
        var widget = new DashboardWidgetRequest(
            "custom", "device-metric", "自定义设备卡片", 0, 0, 4, 2,
            JsonSerializer.SerializeToElement(new { }));
        var saveResponse = await _client.PutAsJsonAsync(
            "/api/v1/dashboard/",
            new SaveDashboardRequest(tenant.Id, "客户现有看板", 0, [widget]));
        saveResponse.EnsureSuccessStatusCode();
        var saved = JsonDocument.Parse(await saveResponse.Content.ReadAsStringAsync());
        var dashboardId = saved.RootElement.GetProperty("id").GetGuid();

        var plan = await _client.GetFromJsonAsync<SolutionPackagePlanResponse>(
            $"/api/v1/solutions/packages/idc-essentials/plan?tenantId={tenant.Id}");
        Assert.NotNull(plan);
        Assert.True(plan.PreservesExistingDashboard);
        Assert.Equal("Preserve", Assert.Single(plan.Resources, item => item.ResourceType == "dashboard").Operation);

        var installResponse = await _client.PostAsync(
            $"/api/v1/solutions/packages/idc-essentials/install?tenantId={tenant.Id}",
            null);
        installResponse.EnsureSuccessStatusCode();
        var installation = await installResponse.Content.ReadFromJsonAsync<SolutionInstallationResponse>();
        Assert.NotNull(installation);
        Assert.Equal(dashboardId, Assert.Single(installation.Resources, item => item.ResourceType == "dashboard").ResourceId);

        var loaded = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/dashboard/?tenantId={tenant.Id}"));
        Assert.Equal(
            "客户现有看板",
            loaded.RootElement.GetProperty("dashboard").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Solution_upgrade_preserves_existing_resources_and_customer_overlay_roundtrips()
    {
        var tenant = await CreateTenantAsync();
        var firstResponse = await _client.PostAsync(
            $"/api/v1/solutions/packages/idc-essentials/install?tenantId={tenant.Id}&version=1.0.0",
            null);
        firstResponse.EnsureSuccessStatusCode();
        var first = await firstResponse.Content.ReadFromJsonAsync<SolutionInstallationResponse>();
        Assert.NotNull(first);
        Assert.Equal(10, first.Resources.Count);

        var plan = await _client.GetFromJsonAsync<SolutionPackagePlanResponse>(
            $"/api/v1/solutions/packages/idc-essentials/plan?tenantId={tenant.Id}&version=1.1.0");
        Assert.NotNull(plan);
        Assert.True(plan.IsUpgrade);
        Assert.Equal("1.0.0", plan.UpgradeFromVersion);
        Assert.Equal(10, plan.Resources.Count(item => item.Operation == "Preserve"));
        Assert.Equal(3, plan.Resources.Count(item => item.Operation == "Create"));

        var upgradeResponse = await _client.PostAsync(
            $"/api/v1/solutions/packages/idc-essentials/install?tenantId={tenant.Id}&version=1.1.0",
            null);
        upgradeResponse.EnsureSuccessStatusCode();
        var upgraded = await upgradeResponse.Content.ReadFromJsonAsync<SolutionInstallationResponse>();
        Assert.NotNull(upgraded);
        Assert.Equal("1.0.0", upgraded.UpgradedFromVersion);
        Assert.Equal(13, upgraded.Resources.Count);
        Assert.All(first.Resources, previous =>
            Assert.Contains(upgraded.Resources, current =>
                current.StepId == previous.StepId && current.ResourceId == previous.ResourceId));

        var overlayResponse = await _client.PostAsJsonAsync(
            "/api/v1/solutions/packages/idc-essentials/overlays",
            new
            {
                tenantId = tenant.Id,
                baseVersion = "1.1.0",
                packageId = "customer-a-idc",
                version = "1.0.0",
                name = "客户 A 机房监控",
                category = "IDC 与数据中心",
                description = "客户 A 的可移植差异包",
                dashboardName = "客户 A 运维总览",
                products = Array.Empty<object>(),
                groups = Array.Empty<object>(),
            });
        overlayResponse.EnsureSuccessStatusCode();
        var artifact = await overlayResponse.Content.ReadFromJsonAsync<SolutionPackageArtifact>();
        Assert.NotNull(artifact);
        Assert.Equal("CustomerOverlay", artifact.Kind);
        Assert.Equal("idc-essentials", artifact.BasePackageId);

        var export = await _client.GetFromJsonAsync<SolutionPackageArtifact>(
            $"/api/v1/solutions/packages/customer-a-idc/export?tenantId={tenant.Id}&version=1.0.0");
        Assert.NotNull(export);
        Assert.Equal(artifact.DigestSha256, export.DigestSha256);

        var secondTenant = await CreateTenantAsync();
        var importResponse = await _client.PostAsJsonAsync(
            "/api/v1/solutions/packages/import",
            new { tenantId = secondTenant.Id, artifact = export });
        importResponse.EnsureSuccessStatusCode();
        var importedPackages = await _client.GetFromJsonAsync<SolutionPackageSummaryResponse[]>(
            $"/api/v1/solutions/packages?tenantId={secondTenant.Id}");
        Assert.Contains(importedPackages ?? [], item =>
            item.PackageId == "customer-a-idc" && item.Kind == "CustomerOverlay");

        var tamperedResponse = await _client.PostAsJsonAsync(
            "/api/v1/solutions/packages/import",
            new
            {
                tenantId = secondTenant.Id,
                artifact = export with { Name = "摘要之外的修改" },
            });
        Assert.Equal(HttpStatusCode.BadRequest, tamperedResponse.StatusCode);
        var problem = JsonDocument.Parse(await tamperedResponse.Content.ReadAsStringAsync());
        Assert.Equal("solution.artifact_digest_mismatch", problem.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Driver_managed_device_activation_requires_a_live_matching_gateway_driver()
    {
        var tenant = await CreateTenantAsync();
        var driverId = $"test.real-driver.{Guid.NewGuid():N}";
        var productResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id,
                "Real protocol controller",
                "Test vendor",
                "TCP-1",
                DriverId: driverId,
                DriverVersionRange: "1.x"));
        productResponse.EnsureSuccessStatusCode();
        var product = await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>()
            ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/products/{product.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(product.Revision))).EnsureSuccessStatusCode();
        var deviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(
                tenant.Id,
                product.Id,
                null,
                "TCP controller",
                $"tcp-{Guid.NewGuid():N}",
                ConnectionMode: "DriverManaged"));
        deviceResponse.EnsureSuccessStatusCode();
        var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceResponse>()
            ?? throw new InvalidOperationException();

        var unavailableReadiness = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/devices/{device.Id}/readiness?tenantId={tenant.Id}"));
        Assert.False(unavailableReadiness.RootElement.GetProperty("ready").GetBoolean());
        var unavailableDriverCheck = Assert.Single(
            unavailableReadiness.RootElement.GetProperty("checks").EnumerateArray(),
            item => item.GetProperty("key").GetString() == "driver");
        Assert.Equal("Failed", unavailableDriverCheck.GetProperty("status").GetString());
        Assert.Equal("start-gateway", unavailableDriverCheck.GetProperty("action").GetString());

        var unavailable = await _client.PostAsJsonAsync(
            $"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}",
            new DeviceRevisionRequest(device.Revision));
        var problem = JsonDocument.Parse(await unavailable.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, unavailable.StatusCode);
        Assert.Equal("device.driver_unavailable", problem.RootElement.GetProperty("errorCode").GetString());

        var now = DateTimeOffset.UtcNow;
        await _factory.Services.GetRequiredService<IGatewayRuntimeStore>().UpsertAsync(
            new GatewayRuntimeReport(
                $"api-test-{Guid.NewGuid():N}",
                now,
                now,
                [new GatewayDriverManifestReport(
                    driverId,
                    "1.2.0",
                    "TCP fixture",
                    "Test",
                    ["poll"],
                    ["tcp"],
                    Models: ["Fixture controller"],
                    PlatformContractRange: "1.x",
                    TransportConfigSchema: "{\"type\":\"object\",\"required\":[\"host\"]}",
                    DeviceConfigSchema: "{\"type\":\"object\"}",
                    IsolationMode: "Process",
                    ResourceLimits: new GatewayDriverResourceLimitsReport(100, 4, 10_000, 128),
                    License: "Apache-2.0",
                    Support: "Test support",
                    Certification: new GatewayDriverCertificationReport(
                        "protocol-fixture",
                        now,
                        "tests/fixture.cs",
                        ["authenticated poll"],
                        ["hardware model"]))],
                [new GatewayDriverInstanceReport(
                    Guid.NewGuid(),
                    device.Id,
                    driverId,
                    "1.2.0",
                    "Running",
                    18,
                    2,
                    1,
                    3,
                    0,
                    now.AddMinutes(-2),
                    "fixture timeout")]));

        var inventory = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/operations/drivers?tenantId={tenant.Id}"));
        var catalogEntry = Assert.Single(
            inventory.RootElement.GetProperty("catalog").EnumerateArray(),
            item => item.GetProperty("driverId").GetString() == driverId);
        Assert.Equal("Fixture controller", catalogEntry.GetProperty("models")[0].GetString());
        Assert.Equal("1.x", catalogEntry.GetProperty("platformContractRange").GetString());
        Assert.Equal("Process", catalogEntry.GetProperty("isolationMode").GetString());
        Assert.Equal(4, catalogEntry.GetProperty("resourceLimits").GetProperty("maxConcurrentOperations").GetInt32());
        Assert.Equal("Apache-2.0", catalogEntry.GetProperty("license").GetString());
        var certification = catalogEntry.GetProperty("certification");
        Assert.Equal("protocol-fixture", certification.GetProperty("level").GetString());
        Assert.Equal("authenticated poll", certification.GetProperty("verifiedScenarios")[0].GetString());
        Assert.Equal("hardware model", certification.GetProperty("pendingScenarios")[0].GetString());
        var runtimeDriver = Assert.Single(
            inventory.RootElement.GetProperty("drivers").EnumerateArray(),
            item => item.GetProperty("driverId").GetString() == driverId);
        var runtimeInstance = Assert.Single(runtimeDriver.GetProperty("instances").EnumerateArray());
        Assert.Equal(device.Id, runtimeInstance.GetProperty("deviceId").GetGuid());
        Assert.Equal("TCP controller", runtimeInstance.GetProperty("deviceName").GetString());
        Assert.Equal(18, runtimeInstance.GetProperty("operations").GetInt64());
        Assert.Equal(2, runtimeInstance.GetProperty("failures").GetInt64());
        Assert.Equal(1, runtimeInstance.GetProperty("timeouts").GetInt64());
        Assert.Equal(3, runtimeInstance.GetProperty("droppedPushMessages").GetInt64());
        Assert.Equal("fixture timeout", runtimeInstance.GetProperty("lastError").GetString());

        var availableReadiness = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/devices/{device.Id}/readiness?tenantId={tenant.Id}"));
        Assert.True(availableReadiness.RootElement.GetProperty("ready").GetBoolean());
        Assert.DoesNotContain(
            availableReadiness.RootElement.GetProperty("checks").EnumerateArray(),
            item => item.GetProperty("status").GetString() == "Failed");

        var activated = await _client.PostAsJsonAsync(
            $"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}",
            new DeviceRevisionRequest(device.Revision));
        activated.EnsureSuccessStatusCode();
        Assert.Equal(
            "Active",
            (await activated.Content.ReadFromJsonAsync<DeviceResponse>())?.LifecycleStatus);
    }

    [Fact]
    public async Task Product_listing_uses_bounded_opaque_cursor_pagination()
    {
        var tenant = await CreateTenantAsync();
        foreach (var name in new[] { "Profile C", "Profile A", "Profile B" })
        {
            var created = await _client.PostAsJsonAsync(
                "/api/v1/products/",
                new CreateProductProfileRequest(tenant.Id, name, "Vendor", $"model-{Guid.NewGuid():N}"));
            created.EnsureSuccessStatusCode();
        }

        var first = JsonDocument.Parse(await _client.GetStringAsync($"/api/v1/products/?tenantId={tenant.Id}&limit=2"));
        Assert.Equal(2, first.RootElement.GetProperty("items").GetArrayLength());
        Assert.True(first.RootElement.GetProperty("hasMore").GetBoolean());
        var cursor = Uri.EscapeDataString(first.RootElement.GetProperty("nextCursor").GetString()!);

        var second = JsonDocument.Parse(await _client.GetStringAsync($"/api/v1/products/?tenantId={tenant.Id}&limit=2&cursor={cursor}"));
        Assert.Equal(1, second.RootElement.GetProperty("items").GetArrayLength());
        Assert.False(second.RootElement.GetProperty("hasMore").GetBoolean());

        var invalid = await _client.GetAsync($"/api/v1/products/?tenantId={tenant.Id}&cursor=not-base64");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
        Assert.Equal("pagination.cursor_invalid", problem.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Invalid_domain_input_returns_stable_problem_details()
    {
        var tenant = await CreateTenantAsync();
        var response = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(tenant.Id, " ", "示例厂商", "Model-A"));
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("product.name_required", document.RootElement.GetProperty("errorCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Development_host_exposes_an_openapi_document()
    {
        var response = await _client.GetAsync("/openapi/v1.json");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/api/v1/products", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/devices", body, StringComparison.Ordinal);
        Assert.Contains("/api/v1/tenants", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tenant_membership_is_enforced_across_api_boundaries_and_denials_are_audited()
    {
        var tenantA = await CreateTenantAsync();
        var tenantB = await CreateTenantAsync();
        const string subject = "casdoor-user-isolation-test";
        await ObserveIdentityAsync(subject);

        var membershipResponse = await _client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantA.Id}/members/{subject}",
            new UpsertTenantMembershipRequest("Viewer"));
        membershipResponse.EnsureSuccessStatusCode();

        using var allowedRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/products/?tenantId={tenantA.Id}");
        allowedRequest.Headers.Add("X-Actor-Id", subject);
        var allowed = await _client.SendAsync(allowedRequest);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        using var deniedRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/products/?tenantId={tenantB.Id}");
        deniedRequest.Headers.Add("X-Actor-Id", subject);
        var denied = await _client.SendAsync(deniedRequest);
        var deniedProblem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(
            "access.tenant_denied",
            deniedProblem.RootElement.GetProperty("errorCode").GetString());

        var audit = await _client.GetFromJsonAsync<AuditEventResponse[]>(
            $"/api/v1/tenants/{tenantB.Id}/audit?limit=100");
        Assert.NotNull(audit);
        Assert.Contains(audit, entry =>
            entry.ActorSubjectId == subject
            && entry.Outcome == "Denied"
            && entry.Action == "products.read");
    }

    [Fact]
    public async Task Tenant_members_and_resource_grants_can_be_operated_through_management_api()
    {
        var tenant = await CreateTenantAsync();
        const string subject = "casdoor-user-access-management";
        await ObserveIdentityAsync(subject);

        var membership = await _client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/members/{subject}",
            new UpsertTenantMembershipRequest("Operator"));
        membership.EnsureSuccessStatusCode();

        var grantResponse = await _client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/grants",
            new CreateResourceGrantRequest(
                subject,
                "device",
                null,
                "devices.read",
                "Allow"));
        grantResponse.EnsureSuccessStatusCode();
        var grant = await grantResponse.Content.ReadFromJsonAsync<ResourceGrantResponse>();
        Assert.NotNull(grant);

        var members = await _client.GetFromJsonAsync<TenantMembershipResponse[]>(
            $"/api/v1/tenants/{tenant.Id}/members");
        var grants = await _client.GetFromJsonAsync<ResourceGrantResponse[]>(
            $"/api/v1/tenants/{tenant.Id}/grants");
        Assert.Contains(members!, item => item.SubjectId == subject && item.Role == "Operator" && item.Active);
        Assert.Contains(grants!, item => item.Id == grant.Id && item.SubjectId == subject);

        var removed = await _client.DeleteAsync($"/api/v1/tenants/{tenant.Id}/grants/{grant.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        grants = await _client.GetFromJsonAsync<ResourceGrantResponse[]>(
            $"/api/v1/tenants/{tenant.Id}/grants");
        Assert.DoesNotContain(grants!, item => item.Id == grant.Id);
    }

    [Fact]
    public async Task Access_catalog_uses_observed_identities_and_rejects_unknown_or_cross_tenant_resources()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        const string subject = "casdoor-user-catalog";
        await ObserveIdentityAsync(subject);

        var identities = await _client.GetFromJsonAsync<IdentityDirectoryEntryResponse[]>(
            $"/api/v1/tenants/{tenant.Id}/identity-directory?search=catalog");
        Assert.Contains(identities!, item => item.SubjectId == subject && item.DisplayName == subject);

        (await _client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/members/{subject}",
            new UpsertTenantMembershipRequest("Viewer"))).EnsureSuccessStatusCode();

        var productResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                otherTenant.Id,
                "Other tenant profile",
                "Test",
                "Other",
                DriverId: "simulator"));
        productResponse.EnsureSuccessStatusCode();
        var otherProduct = await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>()
            ?? throw new InvalidOperationException();

        var catalog = await _client.GetFromJsonAsync<AccessCatalogResponse>(
            $"/api/v1/tenants/{tenant.Id}/access-catalog");
        Assert.NotNull(catalog);
        Assert.Contains(catalog.Actions, item => item.Action == "devices.read" && item.Name == "查看设备");
        Assert.Contains(
            catalog.ResourceTypes,
            item => item.ResourceType == "device" && item.SupportsSpecificResources);

        var unknownAction = await _client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/grants",
            new CreateResourceGrantRequest(subject, "device", null, "system.root", "Allow"));
        Assert.Equal(HttpStatusCode.BadRequest, unknownAction.StatusCode);
        Assert.Equal(
            "grant.action_invalid",
            JsonDocument.Parse(await unknownAction.Content.ReadAsStringAsync())
                .RootElement.GetProperty("errorCode").GetString());

        var crossTenant = await _client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/grants",
            new CreateResourceGrantRequest(
                subject,
                "product-profile",
                otherProduct.Id,
                "products.read",
                "Allow"));
        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
    }

    [Fact]
    public async Task Tenant_must_keep_at_least_one_active_owner()
    {
        var tenant = await CreateTenantAsync();

        var removeLastOwner = await _client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/members/development-admin",
            new UpsertTenantMembershipRequest("Viewer", Active: false));
        var problem = JsonDocument.Parse(await removeLastOwner.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, removeLastOwner.StatusCode);
        Assert.Equal(
            "membership.last_owner_required",
            problem.RootElement.GetProperty("errorCode").GetString());

        await ObserveIdentityAsync("backup-owner");
        var secondOwner = await _client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/members/backup-owner",
            new UpsertTenantMembershipRequest("Owner"));
        secondOwner.EnsureSuccessStatusCode();

        var transfer = await _client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenant.Id}/members/development-admin",
            new UpsertTenantMembershipRequest("Viewer", Active: false));
        transfer.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Device_groups_support_revisioned_membership_and_deletion()
    {
        var tenant = await CreateTenantAsync();
        var create = await _client.PostAsJsonAsync("/api/v1/fleet/groups", new
        {
            tenantId = tenant.Id,
            name = "核心机房",
            description = "一级设备范围"
        });
        create.EnsureSuccessStatusCode();
        var group = JsonDocument.Parse(await create.Content.ReadAsStringAsync()).RootElement;
        var groupId = group.GetProperty("id").GetGuid();
        var revision = group.GetProperty("revision").GetInt64();

        var update = await _client.PutAsJsonAsync(
            $"/api/v1/fleet/groups/{groupId}/members?tenantId={tenant.Id}",
            new { expectedRevision = revision, deviceIds = Array.Empty<Guid>() });
        update.EnsureSuccessStatusCode();
        var updated = JsonDocument.Parse(await update.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(revision + 1, updated.GetProperty("revision").GetInt64());
        Assert.Equal(0, updated.GetProperty("memberCount").GetInt32());

        var groups = JsonDocument.Parse(await _client.GetStringAsync($"/api/v1/fleet/groups?tenantId={tenant.Id}")).RootElement;
        Assert.Contains(groups.EnumerateArray(), item => item.GetProperty("id").GetGuid() == groupId);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/v1/fleet/groups/{groupId}?tenantId={tenant.Id}")).StatusCode);
    }

    [Fact]
    public async Task Device_groups_expose_multi_level_device_scope()
    {
        var tenant = await CreateTenantAsync();
        var parentResponse = await _client.PostAsJsonAsync("/api/v1/fleet/groups", new
        {
            tenantId = tenant.Id,
            parentGroupId = (Guid?)null,
            name = "华东区域",
            description = "一级范围"
        });
        parentResponse.EnsureSuccessStatusCode();
        var parent = JsonDocument.Parse(await parentResponse.Content.ReadAsStringAsync()).RootElement;
        var parentId = parent.GetProperty("id").GetGuid();

        var childResponse = await _client.PostAsJsonAsync("/api/v1/fleet/groups", new
        {
            tenantId = tenant.Id,
            parentGroupId = parentId,
            name = "上海现场",
            description = "二级范围"
        });
        childResponse.EnsureSuccessStatusCode();
        var child = JsonDocument.Parse(await childResponse.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(parentId, child.GetProperty("parentGroupId").GetGuid());

        var scope = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/fleet/groups/{parentId}/devices?tenantId={tenant.Id}&includeDescendants=true")).RootElement;
        Assert.True(scope.GetProperty("includeDescendants").GetBoolean());
        Assert.Equal(0, scope.GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.DeleteAsync(
            $"/api/v1/fleet/groups/{parentId}?tenantId={tenant.Id}")).StatusCode);
    }

    [Fact]
    public async Task Operations_summary_and_driver_inventory_report_real_empty_workspace_state()
    {
        await using var isolatedFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Testing"));
        using var client = isolatedFactory.CreateClient();
        var tenantResponse = await client.PostAsJsonAsync(
            "/api/v1/tenants/",
            new CreateTenantRequest($"Operations {Guid.NewGuid():N}", null));
        tenantResponse.EnsureSuccessStatusCode();
        var tenant = await tenantResponse.Content.ReadFromJsonAsync<TenantResponse>()
            ?? throw new InvalidOperationException("Tenant response was empty.");
        var summary = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/operations/summary?tenantId={tenant.Id}")).RootElement;
        var drivers = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/operations/drivers?tenantId={tenant.Id}")).RootElement;

        Assert.Equal(0, summary.GetProperty("resources").GetProperty("devices").GetInt32());
        Assert.Equal("Healthy", summary.GetProperty("readiness").GetString());
        Assert.Equal("InMemory", summary.GetProperty("persistence").GetProperty("active").GetProperty("id").GetString());
        Assert.Equal("DevelopmentOnly", summary.GetProperty("persistence").GetProperty("active").GetProperty("certification").GetString());
        Assert.Contains(
            summary.GetProperty("persistence").GetProperty("providers").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "Dameng" && !item.GetProperty("selectable").GetBoolean());
        Assert.Empty(drivers.GetProperty("drivers").EnumerateArray());
        Assert.Empty(drivers.GetProperty("catalog").EnumerateArray());
        Assert.False(drivers.GetProperty("gatewayReporting").GetBoolean());
    }

    [Fact]
    public async Task Missing_required_query_parameter_returns_problem_details_400()
    {
        var response = await _client.GetAsync("/api/v1/products/templates");
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("request.invalid", problem.GetProperty("errorCode").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Casdoor_mode_challenges_an_api_request_without_a_bearer_token()
    {
        await using var casdoorFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Identity:Provider", "Casdoor");
                builder.UseSetting("Identity:Authority", "https://identity.example.test");
                builder.UseSetting("Identity:Audience", "iot-platform-tests");
                builder.UseSetting("Identity:RequireHttpsMetadata", "true");
            });
        using var client = casdoorFactory.CreateClient();

        var health = await client.GetAsync("/health");
        var publicConfiguration = JsonDocument.Parse(await client.GetStringAsync("/api/v1/configuration/public"));
        var protectedApi = await client.GetAsync($"/api/v1/products/?tenantId={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Casdoor", publicConfiguration.RootElement.GetProperty("identityProvider").GetString());
        Assert.Equal("https://identity.example.test", publicConfiguration.RootElement.GetProperty("authority").GetString());
        Assert.Equal("iot-platform-tests", publicConfiguration.RootElement.GetProperty("clientId").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, protectedApi.StatusCode);
    }

    [Fact]
    public async Task Published_profile_and_device_credential_lifecycle_are_enforced_by_api()
    {
        var tenant = await CreateTenantAsync();
        var ingressDriverId = $"test.normalized-ingress.{Guid.NewGuid():N}";
        var profileResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id,
                "门禁控制器",
                "Simulator",
                $"Door-{Guid.NewGuid():N}",
                DriverId: ingressDriverId,
                Properties:
                [
                    new PointDefinitionDto(
                        "door.open",
                        "Door open",
                        "Boolean",
                        "Read",
                        SamplingMode: "Push"),
                ],
                Functions:
                [
                    new FunctionDefinitionDto(
                        "door.open",
                        "Open door",
                        "{}",
                        "High",
                        "device",
                        5_000,
                        "Reject",
                        true,
                        true,
                        "StateConfirmed",
                        "door.open == true"),
                ]));
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>();
        Assert.NotNull(profile);

        var publishResponse = await _client.PostAsJsonAsync(
            $"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(profile.Revision));
        publishResponse.EnsureSuccessStatusCode();

        var deviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(
                tenant.Id,
                profile.Id,
                null,
                "Door controller",
                $"door-{Guid.NewGuid():N}",
                Kind: "Gateway"));
        deviceResponse.EnsureSuccessStatusCode();
        var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceResponse>();
        Assert.NotNull(device);

        var activationWithoutCredential = await _client.PostAsJsonAsync(
            $"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}",
            new DeviceRevisionRequest(device.Revision));
        var activationProblem = JsonDocument.Parse(
            await activationWithoutCredential.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, activationWithoutCredential.StatusCode);
        Assert.Equal(
            "device.credential_required",
            activationProblem.RootElement.GetProperty("errorCode").GetString());

        var credentialResponse = await _client.PostAsJsonAsync(
            $"/api/v1/devices/{device.Id}/credentials?tenantId={tenant.Id}",
            new IssueDeviceCredentialRequest("ApiToken", "primary", DateTimeOffset.UtcNow.AddDays(30)));
        credentialResponse.EnsureSuccessStatusCode();
        var credential = await credentialResponse.Content.ReadFromJsonAsync<IssuedDeviceCredentialResponse>();
        Assert.NotNull(credential);
        Assert.StartsWith("iot_", credential.Secret, StringComparison.Ordinal);

        var activationResponse = await _client.PostAsJsonAsync(
            $"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}",
            new DeviceRevisionRequest(device.Revision));
        activationResponse.EnsureSuccessStatusCode();
        var activeDevice = await activationResponse.Content.ReadFromJsonAsync<DeviceResponse>();
        Assert.NotNull(activeDevice);
        Assert.Equal("Active", activeDevice.LifecycleStatus);

        var invalidMaintenanceTask = await _client.PostAsJsonAsync(
            "/api/v1/maintenance/tasks/remote-configuration",
            new
            {
                tenantId = tenant.Id,
                name = "Invalid remote configuration",
                deviceIds = new[] { activeDevice.Id },
                commandType = "door.open",
                parameters = new { },
                maxConcurrency = 1,
            });
        Assert.Equal(HttpStatusCode.BadRequest, invalidMaintenanceTask.StatusCode);
        Assert.Equal(
            "maintenance.configuration_command_invalid",
            JsonDocument.Parse(await invalidMaintenanceTask.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString());

        var drivers = JsonDocument.Parse(
            await _client.GetStringAsync($"/api/v1/operations/drivers?tenantId={tenant.Id}"));
        var ingressDriver = Assert.Single(
            drivers.RootElement.GetProperty("drivers").EnumerateArray(),
            item => item.GetProperty("driverId").GetString() == ingressDriverId);
        Assert.Equal("IngressManaged", ingressDriver.GetProperty("runtimeStatus").GetString());
        Assert.Equal(1, ingressDriver.GetProperty("ingressManagedDeviceCount").GetInt32());
        Assert.Equal(0, ingressDriver.GetProperty("runtimeRequiredDeviceCount").GetInt32());

        var commandRequest = new SubmitDeviceCommandRequest(
            tenant.Id,
            activeDevice.Id,
            "door.open",
            JsonDocument.Parse("{}").RootElement.Clone());
        using var unconfirmed = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commands/") { Content = JsonContent.Create(commandRequest) };
        unconfirmed.Headers.Add("Idempotency-Key", $"door-{Guid.NewGuid():N}");
        var unconfirmedResponse = await _client.SendAsync(unconfirmed);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmedResponse.StatusCode);

        var idempotencyKey = $"door-{Guid.NewGuid():N}";
        using var submit = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commands/") { Content = JsonContent.Create(commandRequest) };
        submit.Headers.Add("Idempotency-Key", idempotencyKey);
        submit.Headers.Add("X-Control-Confirmation", "door.open");
        var submitResponse = await _client.SendAsync(submit);
        Assert.Equal(HttpStatusCode.Accepted, submitResponse.StatusCode);
        var acceptedCommand = await submitResponse.Content.ReadFromJsonAsync<DeviceCommandResponse>();
        Assert.NotNull(acceptedCommand);
        Assert.Equal("Accepted", acceptedCommand.Status);

        DeviceCommandResponse? completedCommand = null;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            await Task.Delay(100);
            completedCommand = await _client.GetFromJsonAsync<DeviceCommandResponse>(
                $"/api/v1/commands/{acceptedCommand.Id}?tenantId={tenant.Id}");
            if (completedCommand?.Status == "Succeeded") break;
        }
        Assert.NotNull(completedCommand);
        Assert.Equal("Succeeded", completedCommand.Status);
        Assert.Equal("open", completedCommand.Output["reportedState"].GetString());

        var secondDeviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(tenant.Id, profile.Id, null, "Door controller 2", $"door-{Guid.NewGuid():N}", Kind: "Gateway"));
        secondDeviceResponse.EnsureSuccessStatusCode();
        var secondDevice = await secondDeviceResponse.Content.ReadFromJsonAsync<DeviceResponse>() ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/devices/{secondDevice.Id}/credentials?tenantId={tenant.Id}",
            new IssueDeviceCredentialRequest("ApiToken", "primary", DateTimeOffset.UtcNow.AddDays(30)))).EnsureSuccessStatusCode();
        var secondActive = await (await _client.PostAsJsonAsync(
            $"/api/v1/devices/{secondDevice.Id}/activate?tenantId={tenant.Id}",
            new DeviceRevisionRequest(secondDevice.Revision))).Content.ReadFromJsonAsync<DeviceResponse>() ?? throw new InvalidOperationException();

        var batchRequest = new SubmitBatchCommandRequest(
            tenant.Id, [activeDevice.Id, secondActive.Id], "door.open",
            JsonDocument.Parse("{}").RootElement.Clone(), MaxConcurrency: 1);
        var batchKey = $"door-batch-{Guid.NewGuid():N}";
        async Task<BatchCommandResponse> SubmitBatch()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/command-batches/") { Content = JsonContent.Create(batchRequest) };
            request.Headers.Add("Idempotency-Key", batchKey);
            request.Headers.Add("X-Control-Confirmation", "door.open");
            var response = await _client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<BatchCommandResponse>() ?? throw new InvalidOperationException();
        }
        var acceptedBatch = await SubmitBatch();
        var replayedBatch = await SubmitBatch();
        Assert.Equal(acceptedBatch.Id, replayedBatch.Id);

        BatchCommandResponse? completedBatch = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(100);
            completedBatch = await _client.GetFromJsonAsync<BatchCommandResponse>(
                $"/api/v1/command-batches/{acceptedBatch.Id}?tenantId={tenant.Id}");
            if (completedBatch?.Status is "Completed" or "CompletedWithFailures") break;
        }
        Assert.NotNull(completedBatch);
        Assert.Equal("Completed", completedBatch.Status);
        Assert.Equal(2, completedBatch.Succeeded);

        using var historyScope = _factory.Services.CreateScope();
        var commands = historyScope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Commands.ICommandStore>();
        var batches = historyScope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Commands.IBatchCommandStore>();
        var original = (await commands.FindAsync(tenant.Id, completedBatch.Items[0].Id))!;
        var originalBatch = (await batches.FindAsync(tenant.Id, completedBatch.Id))!;
        for (var i = 1; i <= 301; i++)
        {
            var newer = original with { Id = Guid.NewGuid(), CreatedAt = original.CreatedAt.AddDays(1), IdempotencyKey = $"history-{i}" };
            await commands.AddAsync(newer);
            if (i <= 101)
                await batches.AddAsync(originalBatch with { Id = Guid.NewGuid(), CommandIds = [newer.Id],
                    CreatedAt = newer.CreatedAt, IdempotencyKey = $"batch-history-{i}" });
        }
        var historyUrl = $"/api/v1/commands/history?tenantId={tenant.Id}&deviceId={original.DeviceId}&pageSize=1";
        var oldCommand = await _client.GetFromJsonAsync<JsonElement>($"{historyUrl}&status=Succeeded&search={original.Id}");
        Assert.Equal(original.Id, Assert.Single(oldCommand.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var lastBatch = await _client.GetFromJsonAsync<JsonElement>($"{historyUrl}&batches=true&status=Completed&page=102");
        Assert.Equal(102, lastBatch.GetProperty("total").GetInt32());
        Assert.Equal(originalBatch.Id, Assert.Single(lastBatch.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Authenticated_http_ingress_returns_results_and_supports_latest_history_and_deduplication()
    {
        var tenant = await CreateTenantAsync();
        var profileCreate = await _client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(
            tenant.Id, "Temperature", "Simulator", $"Sensor-{Guid.NewGuid():N}", DriverId: "core.simulator",
            Properties:
            [
                new PointDefinitionDto("temperature", "Temperature", "Decimal", "Read", "°C", Minimum: -50, Maximum: 100, SamplingMode: "Push")
            ]));
        profileCreate.EnsureSuccessStatusCode();
        var profile = await profileCreate.Content.ReadFromJsonAsync<ProfileVersionResponse>() ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync($"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}", new PublishProfileRequest(profile.Revision))).EnsureSuccessStatusCode();
        var deviceCreate = await _client.PostAsJsonAsync("/api/v1/devices/", new CreateDeviceRequest(tenant.Id, profile.Id, null, "Sensor", $"sensor-{Guid.NewGuid():N}"));
        deviceCreate.EnsureSuccessStatusCode();
        var device = await deviceCreate.Content.ReadFromJsonAsync<DeviceResponse>() ?? throw new InvalidOperationException();
        var credentialCreate = await _client.PostAsJsonAsync($"/api/v1/devices/{device.Id}/credentials?tenantId={tenant.Id}", new IssueDeviceCredentialRequest("ApiToken", "ingress", DateTimeOffset.UtcNow.AddDays(1)));
        credentialCreate.EnsureSuccessStatusCode();
        var credential = await credentialCreate.Content.ReadFromJsonAsync<IssuedDeviceCredentialResponse>() ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync($"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}", new DeviceRevisionRequest(device.Revision))).EnsureSuccessStatusCode();

        var realtimeMessage = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var realtime = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/platform", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Headers["X-Actor-Id"] = "development-admin";
            })
            .Build();
        realtime.On<JsonElement>("platformEvent", message => realtimeMessage.TrySetResult(message.Clone()));
        await realtime.StartAsync();
        await realtime.InvokeAsync("JoinTenant", tenant.Id);

        var messageId = $"http-{Guid.NewGuid():N}";
        var observedAt = DateTimeOffset.UtcNow;
        var request = new IngestDeviceMessageRequest(
            "1.0", messageId, tenant.Id, device.Id, null, profile.Id, profile.Version,
            "Telemetry", "Device", observedAt, 1, "Good", null,
            new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(23.75) });
        using var firstMessage = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingress/http") { Content = JsonContent.Create(request) };
        firstMessage.Headers.Add("X-Device-Key-Id", "ingress");
        firstMessage.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Device", credential.Secret);
        var firstResponse = await _client.SendAsync(firstMessage);
        Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);

        var realtimeEvent = await realtimeMessage.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("telemetry.updated", realtimeEvent.GetProperty("eventType").GetString());
        Assert.Equal("device", realtimeEvent.GetProperty("resourceType").GetString());
        Assert.Equal(device.Id, realtimeEvent.GetProperty("resourceId").GetGuid());
        var realtimePayload = realtimeEvent.GetProperty("payload");
        Assert.Equal(device.Id, realtimePayload.GetProperty("deviceId").GetGuid());
        Assert.Equal(23.75, realtimePayload.GetProperty("payload").GetProperty("temperature").GetDouble());

        using var duplicateMessage = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingress/http") { Content = JsonContent.Create(request) };
        duplicateMessage.Headers.Add("X-Device-Key-Id", "ingress");
        duplicateMessage.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Device", credential.Secret);
        var duplicateResponse = await _client.SendAsync(duplicateMessage);
        var duplicate = await duplicateResponse.Content.ReadFromJsonAsync<IngestionReceiptResponse>();
        Assert.NotNull(duplicate);
        Assert.True(duplicate.Duplicate);

        var latest = await _client.GetFromJsonAsync<LatestPointValueResponse[]>($"/api/v1/devices/{device.Id}/state?tenantId={tenant.Id}");
        Assert.NotNull(latest);
        Assert.Equal(23.75, Assert.Single(latest).Value.GetDouble());
        var history = await _client.GetStringAsync($"/api/v1/devices/{device.Id}/telemetry?tenantId={tenant.Id}&from={Uri.EscapeDataString(observedAt.AddMinutes(-1).ToString("O"))}&to={Uri.EscapeDataString(observedAt.AddMinutes(1).ToString("O"))}&pointId=temperature");
        Assert.Contains(messageId, history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Third_party_client_credentials_enforce_scopes_and_issue_opaque_bearer_tokens()
    {
        var tenant = await CreateTenantAsync();
        var create = await _client.PostAsJsonAsync("/api/v1/integrations/clients", new
        {
            tenantId = tenant.Id,
            name = "External BMS",
            scopes = new[] { "telemetry.read" }
        });
        create.EnsureSuccessStatusCode();
        var client = JsonDocument.Parse(await create.Content.ReadAsStringAsync()).RootElement;
        var clientId = client.GetProperty("id").GetGuid();
        var clientSecret = client.GetProperty("secret").GetString();
        Assert.False(string.IsNullOrWhiteSpace(clientSecret));

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId.ToString(),
                ["client_secret"] = clientSecret!,
                ["scope"] = "telemetry.read"
            })
        };
        var tokenResponse = await _client.SendAsync(tokenRequest);
        tokenResponse.EnsureSuccessStatusCode();
        var token = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("access_token").GetString();
        Assert.StartsWith("iota_", token, StringComparison.Ordinal);

        using var authorized = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/integration/devices/{Guid.NewGuid()}/state");
        authorized.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(authorized)).StatusCode);

        using var scopeDenied = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/integration/devices/{Guid.NewGuid()}/commands/door.open")
        {
            Content = JsonContent.Create(new { parameters = new { } })
        };
        scopeDenied.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(scopeDenied)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync($"/api/v1/integration/devices/{Guid.NewGuid()}/state")).StatusCode);
    }

    [Fact]
    public async Task Data_sink_management_encrypts_configuration_and_exposes_delivery_safe_metadata()
    {
        var tenant = await CreateTenantAsync();
        var configuration = JsonSerializer.SerializeToElement(new
        {
            host = "mqtt.example.test",
            port = 8883,
            tls = true,
            topic = "iot/events/{eventType}",
            username = "writer",
            password = "sensitive-password",
            qos = 1
        });
        var response = await _client.PostAsJsonAsync(
            "/api/v1/integrations/data-sinks",
            new CreateDataSinkRequest(
                tenant.Id,
                "MQTT analytics",
                "Mqtt",
                ["telemetry.updated", "device.event.received"],
                configuration));
        response.EnsureSuccessStatusCode();
        var createdBody = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sensitive-password", createdBody, StringComparison.Ordinal);

        var listedBody = await _client.GetStringAsync($"/api/v1/integrations/data-sinks?tenantId={tenant.Id}");
        Assert.Contains("MQTT analytics", listedBody, StringComparison.Ordinal);
        Assert.Contains("Mqtt", listedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("sensitive-password", listedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Authenticated_signalr_connection_can_join_only_an_authorized_tenant()
    {
        var tenant = await CreateTenantAsync();
        await using var connection = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/platform", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Headers["X-Actor-Id"] = "development-admin";
            })
            .Build();
        await connection.StartAsync();
        await connection.InvokeAsync("JoinTenant", tenant.Id);
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("JoinTenant", Guid.NewGuid()));
    }

    [Fact]
    public async Task Device_diagnostic_session_has_bounded_trace_stop_export_and_audit_flow()
    {
        var tenant = await CreateTenantAsync();
        var productResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id, "诊断设备", "Test", $"Diag-{Guid.NewGuid():N}", DriverId: "simulator"));
        productResponse.EnsureSuccessStatusCode();
        var product = await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>()
            ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/products/{product.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(product.Revision))).EnsureSuccessStatusCode();
        var deviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(
                tenant.Id, product.Id, null, "A01 UPS", $"ups-{Guid.NewGuid():N}",
                ConnectionMode: "DriverManaged"));
        deviceResponse.EnsureSuccessStatusCode();
        var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceResponse>()
            ?? throw new InvalidOperationException();

        var now = DateTimeOffset.UtcNow;
        await using (var gatewayScope = _factory.Services.CreateAsyncScope())
        {
            var gatewayStore = gatewayScope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>();
            var manifest = new GatewayDriverManifestReport(
                "simulator", "1.0.0", "fixture", "test", ["poll"], ["virtual"]);
            await gatewayStore.UpsertAsync(new GatewayRuntimeReport(
                "diagnostic-test-gateway", now, now, [manifest], []));
        }
        var activatedResponse = await _client.PostAsJsonAsync(
            $"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}",
            new DeviceRevisionRequest(device.Revision));
        activatedResponse.EnsureSuccessStatusCode();
        var activated = await activatedResponse.Content.ReadFromJsonAsync<DeviceResponse>()
            ?? throw new InvalidOperationException();
        Assert.Equal("Active", activated.LifecycleStatus);
        await using (var gatewayScope = _factory.Services.CreateAsyncScope())
        {
            var gatewayStore = gatewayScope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>();
            var manifest = new GatewayDriverManifestReport(
                "simulator", "1.0.0", "fixture", "test", ["poll"], ["virtual"]);
            var instance = new GatewayDriverInstanceReport(
                device.Id, device.Id, "simulator", "1.0.0", "Running",
                0, 0, 0, 0, 0, now, null);
            await gatewayStore.UpsertAsync(new GatewayRuntimeReport(
                "diagnostic-test-gateway", now, DateTimeOffset.UtcNow, [manifest], [instance]));
        }

        var startedResponse = await _client.PostAsJsonAsync(
            "/api/v1/device-diagnostics/sessions",
            new { tenantId = tenant.Id, deviceId = device.Id, durationSeconds = 60, maxEntries = 10 });
        Assert.Equal(HttpStatusCode.Created, startedResponse.StatusCode);
        var started = JsonDocument.Parse(await startedResponse.Content.ReadAsStringAsync()).RootElement;
        var sessionId = started.GetProperty("id").GetGuid();
        Assert.Equal("Running", started.GetProperty("status").GetString());

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IDeviceDiagnosticStore>();
            var capture = new DeviceDiagnosticCaptureService(
                store,
                scope.ServiceProvider.GetRequiredService<IIdGenerator>(),
                scope.ServiceProvider.GetRequiredService<TimeProvider>());
            Assert.Equal(DiagnosticAppendOutcome.Appended, await capture.RecordAsync(
                tenant.Id, device.Id, DeviceDiagnosticOperationKind.Poll, "poll-001", ["input.voltage"],
                System.Text.Encoding.UTF8.GetBytes("community=private"),
                System.Text.Encoding.UTF8.GetBytes("value=220.5"),
                new { password = "must-not-leak", value = 220.5 }, new { value = 220.5 },
                8.4, true, null, null));
        }

        var detailText = await _client.GetStringAsync(
            $"/api/v1/device-diagnostics/sessions/{sessionId}?tenantId={tenant.Id}");
        Assert.Contains("poll-001", detailText, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", detailText, StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-leak", detailText, StringComparison.Ordinal);
        var detail = JsonDocument.Parse(detailText).RootElement;
        Assert.Single(detail.GetProperty("traces").EnumerateArray());
        Assert.Equal(4096, detail.GetProperty("policy").GetProperty("frameBytes").GetInt32());

        var export = await _client.GetAsync(
            $"/api/v1/device-diagnostics/sessions/{sessionId}/export?tenantId={tenant.Id}");
        export.EnsureSuccessStatusCode();
        Assert.Equal("application/json", export.Content.Headers.ContentType?.MediaType);
        Assert.Contains(sessionId.ToString("N"), export.Content.Headers.ContentDisposition?.FileName ?? string.Empty, StringComparison.Ordinal);

        var stopped = await _client.PostAsync(
            $"/api/v1/device-diagnostics/sessions/{sessionId}/stop?tenantId={tenant.Id}", null);
        stopped.EnsureSuccessStatusCode();
        Assert.Equal("Stopped", JsonDocument.Parse(await stopped.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());

        var audit = await _client.GetStringAsync($"/api/v1/tenants/{tenant.Id}/audit?limit=100");
        Assert.Contains("diagnostics.capture", audit, StringComparison.Ordinal);
        Assert.Contains("device diagnostic exported", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Device_commissioning_run_validates_profile_gateway_and_supports_cancellation()
    {
        var tenant = await CreateTenantAsync();
        var productResponse = await _client.PostAsJsonAsync(
            "/api/v1/products/",
            new CreateProductProfileRequest(
                tenant.Id, "现场调试设备", "Test", $"Commission-{Guid.NewGuid():N}",
                DriverId: "simulator",
                Properties:
                [
                    new PointDefinitionDto(
                        "input.voltage", "输入电压", "Decimal", "Read", "V",
                        SamplingMode: "Poll", SamplingIntervalMilliseconds: 5_000, Address: "holding:1"),
                ]));
        productResponse.EnsureSuccessStatusCode();
        var product = await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>()
            ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync(
            $"/api/v1/products/{product.Id}/publish?tenantId={tenant.Id}",
            new PublishProfileRequest(product.Revision))).EnsureSuccessStatusCode();
        var deviceResponse = await _client.PostAsJsonAsync(
            "/api/v1/devices/",
            new CreateDeviceRequest(
                tenant.Id, product.Id, null, "待接入 UPS", $"commission-{Guid.NewGuid():N}",
                ConnectionMode: "DriverManaged"));
        deviceResponse.EnsureSuccessStatusCode();
        var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceResponse>()
            ?? throw new InvalidOperationException();
        var now = DateTimeOffset.UtcNow;
        await using (var gatewayScope = _factory.Services.CreateAsyncScope())
        {
            await gatewayScope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>().UpsertAsync(
                new GatewayRuntimeReport(
                    "commissioning-api-gateway", now, now,
                    [new GatewayDriverManifestReport("simulator", "1.0.0", "fixture", "test", ["poll"], ["virtual"])],
                    []));
        }

        var startedResponse = await _client.PostAsJsonAsync(
            "/api/v1/device-commissioning/runs",
            new
            {
                tenantId = tenant.Id,
                deviceId = device.Id,
                pointIds = new[] { "input.voltage" },
                timeoutSeconds = 60,
            });
        Assert.Equal(HttpStatusCode.Accepted, startedResponse.StatusCode);
        var started = JsonDocument.Parse(await startedResponse.Content.ReadAsStringAsync()).RootElement;
        var runId = started.GetProperty("id").GetGuid();
        Assert.Equal("Queued", started.GetProperty("status").GetString());
        Assert.Equal(6, started.GetProperty("stages").GetArrayLength());
        Assert.Equal("Discovery", started.GetProperty("stages")[3].GetProperty("kind").GetString());
        Assert.Equal("Skipped", started.GetProperty("stages")[5].GetProperty("status").GetString());

        var detail = JsonDocument.Parse(await _client.GetStringAsync(
            $"/api/v1/device-commissioning/runs/{runId}?tenantId={tenant.Id}")).RootElement;
        Assert.Equal(20, detail.GetProperty("policy").GetProperty("maximumReadPoints").GetInt32());
        var cancelled = await _client.PostAsync(
            $"/api/v1/device-commissioning/runs/{runId}/cancel?tenantId={tenant.Id}", null);
        cancelled.EnsureSuccessStatusCode();
        Assert.Equal("Cancelled", JsonDocument.Parse(await cancelled.Content.ReadAsStringAsync())
            .RootElement.GetProperty("status").GetString());

        var audit = await _client.GetStringAsync($"/api/v1/tenants/{tenant.Id}/audit?limit=100");
        Assert.Contains("commissioning queued", audit, StringComparison.Ordinal);
        Assert.Contains("commissioning cancellation requested", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Video_api_provisions_a_real_node_contract_redacts_source_and_enforces_short_lived_grants()
    {
        await using var videoFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Video:Nodes:0:Id"] = "media-test",
                        ["Video:Nodes:0:Name"] = "测试媒体节点",
                        ["Video:Nodes:0:ManagementBaseUri"] = "http://media.test:9997/",
                        ["Video:Nodes:0:PlaybackBaseUri"] = "http://media.test:9996/",
                        ["Video:Nodes:0:PublicHlsBaseUri"] = "http://media.test:8888/",
                        ["Video:Nodes:0:PublicWebRtcBaseUri"] = "http://media.test:8889/",
                        ["Video:Nodes:0:PublicPlaybackBaseUri"] = "http://media.test:9996/",
                        ["Video:Nodes:0:ApiToken"] = "test-media-node-token-000001",
                        ["Video:Nodes:0:Enabled"] = "true",
                        ["Video:Nodes:0:Capabilities:0"] = "rtsp-pull",
                        ["Video:Nodes:0:Capabilities:1"] = "hls",
                        ["Video:Nodes:0:Capabilities:2"] = "webrtc",
                        ["Video:Nodes:0:Capabilities:3"] = "recording",
                    }));
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IMediaNodeClient>();
                    services.AddSingleton<IMediaNodeClient, TestMediaNodeClient>();
                });
            });
        using var client = videoFactory.CreateClient();
        var tenantResponse = await client.PostAsJsonAsync(
            "/api/v1/tenants/",
            new CreateTenantRequest($"Video {Guid.NewGuid():N}", null));
        tenantResponse.EnsureSuccessStatusCode();
        var tenant = await tenantResponse.Content.ReadFromJsonAsync<TenantResponse>()
            ?? throw new InvalidOperationException();

        var resourceResponse = await client.PostAsJsonAsync("/api/v1/video/resources", new
        {
            tenantId = tenant.Id,
            name = "北门摄像头",
            kind = "Camera",
            vendor = "Test",
            model = "IPC-01",
        });
        resourceResponse.EnsureSuccessStatusCode();
        var resource = JsonDocument.Parse(await resourceResponse.Content.ReadAsStringAsync()).RootElement;

        var channelResponse = await client.PostAsJsonAsync("/api/v1/video/channels", new
        {
            tenantId = tenant.Id,
            resourceId = resource.GetProperty("id").GetGuid(),
            name = "主码流",
            channelCode = "CH-01",
            sourceUri = "rtsp://operator:sensitive-password@camera.test/live?token=hidden",
            recordingEnabled = true,
        });
        channelResponse.EnsureSuccessStatusCode();
        var channelText = await channelResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sensitive-password", channelText, StringComparison.Ordinal);
        Assert.DoesNotContain("operator", channelText, StringComparison.Ordinal);
        Assert.DoesNotContain("protectedSourceUri", channelText, StringComparison.OrdinalIgnoreCase);
        var channel = JsonDocument.Parse(channelText).RootElement;
        Assert.Equal("Ready", channel.GetProperty("status").GetString());

        var grantResponse = await client.PostAsJsonAsync(
            $"/api/v1/video/channels/{channel.GetProperty("id").GetGuid()}/playback-grants",
            new { tenantId = tenant.Id, protocol = "Hls", lifetimeSeconds = 60 });
        grantResponse.EnsureSuccessStatusCode();
        var grant = JsonDocument.Parse(await grantResponse.Content.ReadAsStringAsync()).RootElement;
        var token = grant.GetProperty("token").GetString();
        Assert.NotNull(token);
        Assert.DoesNotContain(token, grant.GetProperty("playbackUrl").GetString(), StringComparison.Ordinal);

        var authorized = await client.PostAsJsonAsync("/api/v1/video/media-authorize", new
        {
            token,
            action = "read",
            path = channel.GetProperty("streamPath").GetString(),
            protocol = "hls",
        });
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        var denied = await client.PostAsJsonAsync("/api/v1/video/media-authorize", new
        {
            token,
            action = "read",
            path = "another-channel",
            protocol = "hls",
        });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var disableResponse = await client.PostAsJsonAsync(
            $"/api/v1/video/channels/{channel.GetProperty("id").GetGuid()}/disable",
            new { tenantId = tenant.Id, expectedRevision = channel.GetProperty("revision").GetInt64() });
        disableResponse.EnsureSuccessStatusCode();
        var deniedAfterDisable = await client.PostAsJsonAsync("/api/v1/video/media-authorize", new
        {
            token,
            action = "read",
            path = channel.GetProperty("streamPath").GetString(),
            protocol = "hls",
        });
        Assert.Equal(HttpStatusCode.Unauthorized, deniedAfterDisable.StatusCode);

        var catalogue = await client.GetStringAsync($"/api/v1/video/catalogue?tenantId={tenant.Id}");
        Assert.DoesNotContain("sensitive-password", catalogue, StringComparison.Ordinal);
        var audit = await client.GetStringAsync($"/api/v1/tenants/{tenant.Id}/audit?limit=100");
        Assert.Contains("video.manage", audit, StringComparison.Ordinal);
        Assert.Contains("video.play", audit, StringComparison.Ordinal);
    }

    private async Task<TenantResponse> CreateTenantAsync()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/v1/tenants/",
            new CreateTenantRequest($"Test {Guid.NewGuid():N}", null));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TenantResponse>()
            ?? throw new InvalidOperationException("Tenant response was empty.");
    }

    private sealed class TestMediaNodeClient : IMediaNodeClient
    {
        public ValueTask<MediaNodeHealth> CheckAsync(MediaNodeDescriptor node, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new MediaNodeHealth(true, "test", null));
        public ValueTask ProvisionAsync(MediaNodeDescriptor node, MediaPathConfiguration path, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
        public ValueTask RemoveAsync(MediaNodeDescriptor node, string streamPath, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
        public ValueTask<IReadOnlyList<MediaRecordingSpan>> ListRecordingsAsync(
            MediaNodeDescriptor node,
            string streamPath,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<MediaRecordingSpan>>([]);
    }

    private async Task ObserveIdentityAsync(string subjectId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/tenants/");
        request.Headers.Add("X-Actor-Id", subjectId);
        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}
