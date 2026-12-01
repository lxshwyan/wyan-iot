using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.WebApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class DeliverableWorkflowTests
{
    [Fact]
    public async Task Notification_credentials_are_not_returned_and_a_scene_waits_for_actual_provider_acceptance()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient();
        var tenant = await TenantAsync(client);
        var channel = await ChannelAsync(client, tenant);
        var channels = await client.GetStringAsync($"/api/v1/notifications/channels?tenantId={tenant}");
        Assert.DoesNotContain("test-only-private-token", channels); Assert.DoesNotContain("protectedSecrets", channels);
        var definition = new
        {
            name = "发送通知",
            trigger = "Manual",
            conditions = Array.Empty<object>(),
            matchMode = "All",
            actions = new[] { new { actionId = "notify", kind = "Notification", name = "发送渠道消息", channelId = channel, message = "测试场景真实队列" } }
        };
        var saved = await client.PostAsJsonAsync("/api/v1/scenes/", new { tenantId = tenant, definition, enabled = true, expectedRevision = 0 });
        saved.EnsureSuccessStatusCode(); var scene = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var requestId = Guid.NewGuid();
        var execute = await client.PostAsJsonAsync($"/api/v1/scenes/{scene}/run", new { tenantId = tenant, requestId });
        execute.EnsureSuccessStatusCode(); var runId = (await execute.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/v1/scenes/{scene}/run", new { tenantId = tenant, requestId })).EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope(); var scenes = scope.ServiceProvider.GetRequiredService<SceneService>();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>(); var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
        await scenes.ProcessExecutionsAsync(default);
        Assert.Equal("Waiting", (await store.FindAsync(tenant, SceneService.Executions, runId))!.State);
        Assert.Equal(0, factory.Transport.Sends);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => notifications.ProcessDueAsync(default).AsTask()));
        Assert.Equal(1, factory.Transport.Sends);
        factory.Clock.Advance(TimeSpan.FromSeconds(3)); await scenes.ProcessExecutionsAsync(default);
        var completed = (await store.FindAsync(tenant, SceneService.Executions, runId))!;
        Assert.Equal("Succeeded", completed.State);
        Assert.Equal("ProviderAccepted", Assert.Single(completed.Read<SceneExecution>().Actions).Status);
        Assert.Equal(1, (await store.QueryAsync(tenant, SceneService.Executions, new(ParentId: scene))).Total);
        Assert.Equal(0, (await store.QueryAsync(Guid.NewGuid(), SceneService.Executions, new())).Total);
    }

    [Fact]
    public async Task A_scheduled_occurrence_is_queued_once_even_when_dispatchers_race_and_missed_runs_are_recorded()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client); var channel = await ChannelAsync(client, tenant);
        var at = factory.Clock.GetUtcNow().AddMinutes(1);
        var definition = new
        {
            name = "定时通知",
            trigger = "Schedule",
            schedule = new { kind = "Once", timeZone = "Asia/Shanghai", at, misfirePolicy = "Skip" },
            conditions = Array.Empty<object>(),
            matchMode = "All",
            actions = new[] { new { actionId = "notify", kind = "Notification", name = "通知", channelId = channel } }
        };
        var saved = await client.PostAsJsonAsync("/api/v1/scenes/", new { tenantId = tenant, definition, enabled = true, expectedRevision = 0 });
        saved.EnsureSuccessStatusCode(); var scene = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        factory.Clock.Advance(TimeSpan.FromMinutes(3));
        using var scope = factory.Services.CreateScope(); var service = scope.ServiceProvider.GetRequiredService<SceneService>();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => service.ProcessScenesAsync(default).AsTask()));
        var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
        var runs = await store.QueryAsync(tenant, SceneService.Executions, new(ParentId: scene));
        Assert.Equal(1, runs.Total); Assert.Equal("Skipped", Assert.Single(runs.Items).State);
        Assert.Equal(0, factory.Transport.Sends);
        Assert.False((await store.FindAsync(tenant, SceneService.Scenes, scene))!.Read<SceneState>().Enabled);
    }

    [Fact]
    public async Task An_interrupted_notification_is_unknown_and_is_not_automatically_resent()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client); var channel = await ChannelAsync(client, tenant);
        using var scope = factory.Services.CreateScope(); var service = scope.ServiceProvider.GetRequiredService<NotificationService>();
        var row = await service.EnqueueAsync(tenant, channel, "中断验收", "结果未知", "development-admin", "Test", null, "interrupted", default);
        var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
        Assert.True(await store.TrySaveAsync(row with { State = "Sending", DueAt = factory.Clock.GetUtcNow().AddSeconds(-1), Revision = 2 }, 1));
        await service.ProcessDueAsync(default);
        row = (await store.FindAsync(tenant, NotificationService.Deliveries, row.Id))!;
        Assert.Equal("Unknown", row.State); Assert.Equal(0, factory.Transport.Sends); Assert.Null(row.DueAt);
        var retry = await client.PostAsJsonAsync($"/api/v1/notifications/deliveries/{row.Id}/retry?tenantId={tenant}&expectedRevision={row.Revision}", new { });
        retry.EnsureSuccessStatusCode(); await service.ProcessDueAsync(default);
        Assert.Equal("ProviderAccepted", (await store.FindAsync(tenant, NotificationService.Deliveries, row.Id))!.State);
        Assert.Equal(1, factory.Transport.Sends);
    }

    [Fact]
    public async Task Missing_telemetry_creates_a_real_alarm_and_a_new_authenticated_report_recovers_it()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var profileResponse = await client.PostAsJsonAsync("/api/v1/products/", new
        {
            tenantId = tenant,
            name = "传感器",
            manufacturer = "Fixture",
            model = Guid.NewGuid().ToString(),
            driverId = "mqtt.normalized",
            properties = new[] { new { pointId = "temperature", name = "温度", dataType = "Decimal", accessMode = "Read", unit = "℃", samplingMode = "Push" } }
        });
        profileResponse.EnsureSuccessStatusCode(); var profile = await profileResponse.Content.ReadFromJsonAsync<JsonElement>();
        var profileId = profile.GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/v1/products/{profileId}/publish?tenantId={tenant}", new { expectedRevision = profile.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        var deviceResponse = await client.PostAsJsonAsync("/api/v1/devices/", new { tenantId = tenant, productProfileId = profileId, name = "无数据验收设备", externalId = Guid.NewGuid().ToString() });
        deviceResponse.EnsureSuccessStatusCode(); var device = await deviceResponse.Content.ReadFromJsonAsync<JsonElement>(); var deviceId = device.GetProperty("id").GetGuid();
        var credentialResponse = await client.PostAsJsonAsync($"/api/v1/devices/{deviceId}/credentials?tenantId={tenant}", new { type = "ApiToken", keyId = "fixture", expiresAt = factory.Clock.GetUtcNow().AddDays(1) });
        credentialResponse.EnsureSuccessStatusCode(); var credential = await credentialResponse.Content.ReadFromJsonAsync<JsonElement>();
        (await client.PostAsJsonAsync($"/api/v1/devices/{deviceId}/activate?tenantId={tenant}", new { expectedRevision = device.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        var sceneResponse = await client.PostAsJsonAsync("/api/v1/scenes/", new
        {
            tenantId = tenant,
            enabled = true,
            expectedRevision = 0,
            definition = new
            {
                name = "温度数据中断",
                trigger = "Condition",
                conditions = new[] { new { deviceId, kind = "NoData", pointId = "temperature", maximumAgeSeconds = 30 } },
                matchMode = "All",
                actions = new[] { new { actionId = "alarm", kind = "Alarm", name = "创建数据中断告警", deviceId, message = "温度超过30秒未上报" } }
            }
        });
        sceneResponse.EnsureSuccessStatusCode(); var sceneId = (await sceneResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = factory.Services.CreateScope(); var service = scope.ServiceProvider.GetRequiredService<SceneService>(); var alarms = scope.ServiceProvider.GetRequiredService<IAlarmStore>();
        await service.ProcessScenesAsync(default); Assert.Null(await alarms.FindOpenAsync(tenant, sceneId, deviceId));
        factory.Clock.Advance(TimeSpan.FromSeconds(31)); await service.ProcessScenesAsync(default); await service.ProcessExecutionsAsync(default);
        var alarm = await alarms.FindOpenAsync(tenant, sceneId, deviceId); Assert.NotNull(alarm); Assert.Equal(sceneId, alarm.SceneId);
        using (var bad = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingress/http") { Content = JsonContent.Create(new { schemaVersion = "1.0", messageId = Guid.NewGuid().ToString(), tenantId = tenant, deviceId, profileId, profileVersion = 1, kind = "Telemetry", source = "Device", observedAt = factory.Clock.GetUtcNow(), sequence = 1, quality = "Bad", payload = new { temperature = 0 } }) })
        {
            bad.Headers.Add("X-Device-Key-Id", "fixture"); bad.Headers.Authorization = new("Device", credential.GetProperty("secret").GetString());
            (await client.SendAsync(bad)).EnsureSuccessStatusCode();
        }
        factory.Clock.Advance(TimeSpan.FromSeconds(6)); await service.ProcessScenesAsync(default);
        Assert.Equal(AlarmStatus.Active, (await alarms.FindAsync(tenant, alarm.Id))!.Status);
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingress/http")
        {
            Content = JsonContent.Create(new
            {
                schemaVersion = "1.0",
                messageId = Guid.NewGuid().ToString(),
                tenantId = tenant,
                deviceId,
                profileId,
                profileVersion = 1,
                kind = "Telemetry",
                source = "Device",
                observedAt = factory.Clock.GetUtcNow(),
                sequence = 2,
                quality = "Good",
                payload = new { temperature = 24.5 }
            })
        };
        message.Headers.Add("X-Device-Key-Id", "fixture"); message.Headers.Authorization = new("Device", credential.GetProperty("secret").GetString());
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(message)).StatusCode);
        factory.Clock.Advance(TimeSpan.FromSeconds(6)); await service.ProcessScenesAsync(default);
        Assert.Equal(AlarmStatus.Recovered, (await alarms.FindAsync(tenant, alarm.Id))!.Status);
        Assert.Null(await alarms.FindOpenAsync(tenant, sceneId, deviceId));
    }

    [Fact]
    public async Task Smtp_channel_sends_a_real_message_to_an_isolated_smtp_receiver()
    {
        await using var smtp = new SmtpReceiver();
        await using var factory = new DeliveryFactory(true); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/notifications/channels", new
        {
            tenantId = tenant,
            name = "本机SMTP夹具",
            provider = "Smtp",
            enabled = true,
            settings = new { host = "127.0.0.1", port = smtp.Port, security = "None", from = "iot@example.invalid", recipients = "receiver@example.invalid" },
            secrets = new { },
            expectedRevision = 0
        });
        response.EnsureSuccessStatusCode(); var channel = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var sent = await client.PostAsJsonAsync($"/api/v1/notifications/channels/{channel}/test", new { tenantId = tenant, requestId = Guid.NewGuid(), title = "闭环邮件验收", message = "真实SMTP协议接收内容" });
        sent.EnsureSuccessStatusCode(); var id = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<NotificationService>().ProcessDueAsync(default);
        var row = await scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>().FindAsync(tenant, NotificationService.Deliveries, id);
        Assert.Equal("ProviderAccepted", row!.State);
        var raw = await smtp.Message.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(raw)); var parsed = await MimeKit.MimeMessage.LoadAsync(bytes);
        Assert.Equal("闭环邮件验收", parsed.Subject); Assert.Contains("真实SMTP协议接收内容", parsed.TextBody);
    }

    [Fact]
    public async Task Invalid_configuration_fails_before_a_channel_is_saved()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/notifications/channels", new
        {
            tenantId = tenant,
            name = "错误渠道",
            provider = "Webhook",
            enabled = true,
            settings = new { url = "https://receiver.example.test", password = "must-not-be-public" },
            secrets = new { },
            expectedRevision = 0
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(0, (await scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>().QueryAsync(tenant, NotificationService.Channels, new())).Total);
    }

    [Fact]
    public async Task Device_file_preflight_creates_nothing_then_imports_once_and_exports_credentials_once()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/products/", new
        {
            tenantId = tenant,
            name = "批量传感器",
            manufacturer = "Fixture",
            model = Guid.NewGuid().ToString(),
            driverId = "mqtt.normalized",
            properties = new[] { new { pointId = "temperature", name = "温度", dataType = "Decimal", accessMode = "Read", samplingMode = "Push" } }
        });
        response.EnsureSuccessStatusCode(); var profile = await response.Content.ReadFromJsonAsync<JsonElement>(); var profileId = profile.GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/v1/products/{profileId}/publish?tenantId={tenant}", new { expectedRevision = profile.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        var requestId = Guid.NewGuid();
        var body = new
        {
            tenantId = tenant,
            requestId,
            fileName = "devices.csv",
            productProfileId = profileId,
            prepareAccess = true,
            rows = new[] { new { name = "传感器A", externalId = "import-a" }, new { name = "", externalId = "invalid" } }
        };
        response = await client.PostAsJsonAsync("/api/v1/fleet/imports/preview", body); response.EnsureSuccessStatusCode();
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>(); var id = preview.GetProperty("id").GetGuid();
        Assert.Equal(1, preview.GetProperty("summary").GetProperty("ready").GetInt32()); Assert.Equal(1, preview.GetProperty("summary").GetProperty("invalid").GetInt32());
        using var scope = factory.Services.CreateScope(); var devices = scope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Devices.DeviceService>();
        Assert.Empty(await devices.ListAsync(tenant));
        response = await client.PostAsJsonAsync("/api/v1/fleet/imports/preview", body); response.EnsureSuccessStatusCode();
        Assert.Equal(id, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        (await client.PostAsync($"/api/v1/fleet/imports/{id}/confirm?tenantId={tenant}&expectedRevision=1", null)).EnsureSuccessStatusCode();
        var imports = scope.ServiceProvider.GetRequiredService<DeviceImportService>(); await imports.ProcessDueAsync(default);
        var device = Assert.Single(await devices.ListAsync(tenant)); Assert.Equal(IoTPlatform.Modules.Devices.DeviceLifecycleStatus.Active, device.LifecycleStatus);
        var details = await client.GetFromJsonAsync<JsonElement>($"/api/v1/fleet/imports/{id}?tenantId={tenant}");
        var reportingUrl = $"/api/v1/fleet/imports/{id}?tenantId={tenant}&includeReporting=true";
        var waiting = (await client.GetFromJsonAsync<JsonElement>(reportingUrl)).GetProperty("rows");
        Assert.False(waiting[0].GetProperty("hasReported").GetBoolean());
        Assert.Equal(JsonValueKind.Null, waiting[1].GetProperty("hasReported").ValueKind);
        var states = scope.ServiceProvider.GetRequiredService<ILatestDeviceStateStore>();
        var now = DateTimeOffset.UtcNow;
        var point = new LatestPointValue(tenant, device.Id, "derived", JsonSerializer.SerializeToElement(20),
            now, now, null, TelemetryQuality.Good, DeviceMessageSource.Calculation, "calculated");
        await states.ApplyAsync(point);
        Assert.False((await client.GetFromJsonAsync<JsonElement>(reportingUrl)).GetProperty("rows")[0].GetProperty("hasReported").GetBoolean());
        await states.ApplyAsync(point with { PointId = "temperature", Source = DeviceMessageSource.Device, MessageId = "reported" });
        Assert.True((await client.GetFromJsonAsync<JsonElement>(reportingUrl)).GetProperty("rows")[0].GetProperty("hasReported").GetBoolean());
        Assert.DoesNotContain("protectedCredential", details.GetRawText()); Assert.True(details.GetProperty("rows")[0].GetProperty("credentialAvailable").GetBoolean());
        response = await client.PostAsync($"/api/v1/fleet/imports/{id}/credentials?tenantId={tenant}", null); response.EnsureSuccessStatusCode();
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString()); var credentials = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, credentials.GetProperty("credentials").GetArrayLength()); Assert.False(string.IsNullOrEmpty(credentials.GetProperty("credentials")[0].GetProperty("secret").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/v1/fleet/imports/{id}/credentials?tenantId={tenant}", null)).StatusCode);
        details = await client.GetFromJsonAsync<JsonElement>($"/api/v1/fleet/imports/{id}?tenantId={tenant}");
        response = await client.PutAsJsonAsync($"/api/v1/fleet/imports/{id}/rows/2?tenantId={tenant}", new { expectedRevision = details.GetProperty("revision").GetInt64(), input = new { name = "传感器B", externalId = "import-b", productProfileId = profileId } });
        response.EnsureSuccessStatusCode(); var corrected = await response.Content.ReadFromJsonAsync<JsonElement>();
        (await client.PostAsync($"/api/v1/fleet/imports/{id}/confirm?tenantId={tenant}&expectedRevision={corrected.GetProperty("revision").GetInt64()}", null)).EnsureSuccessStatusCode();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => imports.ProcessDueAsync(default).AsTask()));
        Assert.Equal(2, (await devices.ListAsync(tenant)).Count);
        response = await client.PostAsJsonAsync("/api/v1/fleet/imports/preview", new
        {
            tenantId = tenant,
            requestId = Guid.NewGuid(),
            fileName = "gateway-and-child.json",
            productProfileId = profileId,
            prepareAccess = true,
            rows = new[] { new { name = "子设备先列出", externalId = "import-child", parentExternalId = (string?)"import-gateway", kind = "Child" }, new { name = "父网关", externalId = "import-gateway", parentExternalId = (string?)null, kind = "Gateway" } }
        });
        response.EnsureSuccessStatusCode(); var nested = await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(2, nested.GetProperty("summary").GetProperty("ready").GetInt32());
        var nestedId = nested.GetProperty("id").GetGuid(); (await client.PostAsync($"/api/v1/fleet/imports/{nestedId}/confirm?tenantId={tenant}&expectedRevision=1", null)).EnsureSuccessStatusCode();
        await imports.ProcessDueAsync(default); var registered = await devices.ListAsync(tenant);
        Assert.Equal(4, registered.Count); var child = Assert.Single(registered, device => device.ExternalId == "import-child");
        Assert.Equal(IoTPlatform.Modules.Devices.DeviceLifecycleStatus.Active, child.LifecycleStatus);
        Assert.Equal(Assert.Single(registered, device => device.ExternalId == "import-gateway").Id, child.ParentDeviceId);
        var list = await client.GetStringAsync($"/api/v1/fleet/imports/?tenantId={tenant}"); Assert.DoesNotContain("secret", list); Assert.DoesNotContain("rows", list);
    }

    [Fact]
    public async Task Position_reports_form_real_history_geofence_alarms_recover_and_saved_comparisons_read_actual_samples()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/products/", new
        {
            tenantId = tenant,
            name = "定位温度传感器",
            manufacturer = "Fixture",
            model = Guid.NewGuid().ToString(),
            driverId = "mqtt.normalized",
            properties = new[] { "temperature", "longitude", "latitude" }.Select(pointId => new { pointId, name = pointId, dataType = "Decimal", accessMode = "Read", samplingMode = "Push" }).ToArray()
        });
        response.EnsureSuccessStatusCode(); var profile = await response.Content.ReadFromJsonAsync<JsonElement>(); var profileId = profile.GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/v1/products/{profileId}/publish?tenantId={tenant}", new { expectedRevision = profile.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        response = await client.PostAsJsonAsync("/api/v1/devices/", new { tenantId = tenant, productProfileId = profileId, name = "定位设备", externalId = "gps-fixture" }); response.EnsureSuccessStatusCode();
        var device = await response.Content.ReadFromJsonAsync<JsonElement>(); var deviceId = device.GetProperty("id").GetGuid();
        response = await client.PostAsJsonAsync($"/api/v1/devices/{deviceId}/credentials?tenantId={tenant}", new { type = "ApiToken", keyId = "geo", expiresAt = factory.Clock.GetUtcNow().AddDays(1) }); response.EnsureSuccessStatusCode();
        var credential = await response.Content.ReadFromJsonAsync<JsonElement>();
        (await client.PostAsJsonAsync($"/api/v1/devices/{deviceId}/activate?tenantId={tenant}", new { expectedRevision = device.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync($"/api/v1/map/devices/{deviceId}?tenantId={tenant}", new { source = "Telemetry", longitudePointId = "longitude", latitudePointId = "latitude", maximumAgeSeconds = 300, expectedRevision = 0 })).EnsureSuccessStatusCode();
        response = await client.PostAsJsonAsync("/api/v1/map/geofences", new { tenantId = tenant, definition = new { name = "农场", longitude = 113.3, latitude = 23.1, radiusMeters = 100 } }); response.EnsureSuccessStatusCode();
        var fenceId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        response = await client.PostAsJsonAsync("/api/v1/scenes/", new { tenantId = tenant, enabled = true, definition = new { name = "越界告警", trigger = "Condition", conditions = new[] { new { deviceId, kind = "Geofence", geofenceId = fenceId, @operator = "Outside" } }, matchMode = "All", actions = new[] { new { actionId = "alarm", kind = "Alarm", name = "越界告警", deviceId } } } }); response.EnsureSuccessStatusCode();
        var sceneId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = factory.Services.CreateScope(); var scenes = scope.ServiceProvider.GetRequiredService<SceneService>(); var alarms = scope.ServiceProvider.GetRequiredService<IAlarmStore>();
        async Task ReportAsync(double longitude, double latitude, int sequence)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingress/http") { Content = JsonContent.Create(new { schemaVersion = "1.0", messageId = $"gps-{sequence}", tenantId = tenant, deviceId, profileId, profileVersion = 1, kind = "Telemetry", source = "Device", observedAt = factory.Clock.GetUtcNow(), sequence, quality = "Good", payload = new { longitude, latitude, temperature = 20 + sequence } }) };
            request.Headers.Add("X-Device-Key-Id", "geo"); request.Headers.Authorization = new("Device", credential.GetProperty("secret").GetString());
            (await client.SendAsync(request)).EnsureSuccessStatusCode();
        }
        await scenes.ProcessScenesAsync(default); Assert.Null(await alarms.FindOpenAsync(tenant, sceneId, deviceId));
        await ReportAsync(113.31, 23.11, 1); factory.Clock.Advance(TimeSpan.FromSeconds(6)); await scenes.ProcessScenesAsync(default); await scenes.ProcessExecutionsAsync(default);
        var alarm = await alarms.FindOpenAsync(tenant, sceneId, deviceId); Assert.NotNull(alarm);
        await ReportAsync(113.3, 23.1, 2); factory.Clock.Advance(TimeSpan.FromSeconds(6)); await scenes.ProcessScenesAsync(default);
        Assert.Equal(AlarmStatus.Recovered, (await alarms.FindAsync(tenant, alarm.Id))!.Status);
        var history = await client.GetFromJsonAsync<JsonElement>($"/api/v1/map/devices/{deviceId}/history?tenantId={tenant}&from={Uri.EscapeDataString(factory.Clock.GetUtcNow().AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(factory.Clock.GetUtcNow().ToString("O"))}");
        Assert.Equal(2, history.GetProperty("total").GetInt32());
        response = await client.PostAsJsonAsync("/api/v1/telemetry-queries/", new { tenantId = tenant, definition = new { name = "温度实测", series = new[] { new { deviceId, pointId = "temperature" } }, rangeHours = 1, bucketSeconds = 60 } }); response.EnsureSuccessStatusCode();
        var queryId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var comparison = await client.GetFromJsonAsync<JsonElement>($"/api/v1/telemetry-queries/{queryId}/data?tenantId={tenant}");
        var samples = comparison.GetProperty("series")[0].GetProperty("samples"); Assert.Equal(2, samples.EnumerateArray().Sum(sample => sample.GetProperty("count").GetInt32()));
        Assert.Equal(21.5, samples[0].GetProperty("value").GetDouble());
        response = await client.PostAsJsonAsync("/api/v1/visualizations/", new
        {
            tenantId = tenant,
            name = "已保存曲线看板",
            style = "Operations",
            widgets = new[] {
            new { widgetId = "comparison", type = "telemetry-comparison", title = "温度趋势", x = 0, y = 0, width = 12, height = 6, configuration = new { queryId } } }
        });
        response.EnsureSuccessStatusCode(); var boardId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var board = await client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{boardId}/data?tenantId={tenant}");
        Assert.Equal(0, board.GetProperty("invalidWidgetIds").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/v1/telemetry-queries/{queryId}?tenantId={tenant}&expectedRevision=1")).StatusCode);
        (await client.DeleteAsync($"/api/v1/visualizations/{boardId}?tenantId={tenant}&expectedRevision=1")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/v1/telemetry-queries/{queryId}?tenantId={tenant}&expectedRevision=1")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/v1/map/geofences/{fenceId}?tenantId={tenant}&expectedRevision=1")).StatusCode);
    }

    [Fact]
    public async Task Phased_ota_waits_for_actual_version_telemetry_pauses_after_canary_and_stops_after_failure()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/products/", new
        {
            tenantId = tenant,
            name = "可升级设备",
            manufacturer = "Fixture",
            model = Guid.NewGuid().ToString(),
            driverId = "mqtt.normalized",
            properties = new[] { new { pointId = "firmware_version", name = "固件版本", dataType = "String", accessMode = "Read", samplingMode = "Push" } },
            functions = new[] { new { functionId = "firmware.update", name = "更新固件", inputSchema = "{\"type\":\"object\"}", riskLevel = "High", mutualExclusionScope = "device", timeoutMilliseconds = 120000, offlinePolicy = "Reject", idempotent = false, retryable = false, successCriterion = "DeviceAcknowledged" } }
        });
        response.EnsureSuccessStatusCode(); var profile = await response.Content.ReadFromJsonAsync<JsonElement>(); var profileId = profile.GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/v1/products/{profileId}/publish?tenantId={tenant}", new { expectedRevision = profile.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        var ids = new List<Guid>(); var secrets = new Dictionary<Guid, string>();
        for (var index = 0; index < 3; index++)
        {
            response = await client.PostAsJsonAsync("/api/v1/devices/", new { tenantId = tenant, productProfileId = profileId, name = "升级设备" + index, externalId = "ota-" + index }); response.EnsureSuccessStatusCode();
            var device = await response.Content.ReadFromJsonAsync<JsonElement>(); var id = device.GetProperty("id").GetGuid(); ids.Add(id);
            response = await client.PostAsJsonAsync($"/api/v1/devices/{id}/credentials?tenantId={tenant}", new { type = "ApiToken", keyId = "ota", expiresAt = factory.Clock.GetUtcNow().AddDays(1) }); response.EnsureSuccessStatusCode(); secrets[id] = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
            (await client.PostAsJsonAsync($"/api/v1/devices/{id}/activate?tenantId={tenant}", new { expectedRevision = device.GetProperty("revision").GetInt64() })).EnsureSuccessStatusCode();
        }
        response = await client.PostAsJsonAsync("/api/v1/maintenance/firmware", new { tenantId = tenant, productProfileId = profileId, name = "固件2", version = "2.0.0", downloadUri = "https://artifacts.example.test/firmware.bin", sha256 = new string('0', 64), sizeBytes = 5 }); response.EnsureSuccessStatusCode(); var firmwareId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        response = await client.PostAsJsonAsync("/api/v1/maintenance/tasks/ota", new { tenantId = tenant, name = "分批验收", firmwarePackageId = firmwareId, deviceIds = ids }); response.EnsureSuccessStatusCode(); var taskId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using (var start = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/maintenance/tasks/{taskId}/rollout/?tenantId={tenant}") { Content = JsonContent.Create(new { versionPointId = "firmware_version", waveSize = 1, canarySize = 1, pauseAfterCanary = true, stopAfterFailures = 1 }) })
        { start.Headers.Add("X-Control-Confirmation", "firmware.update"); (await client.SendAsync(start)).EnsureSuccessStatusCode(); }
        using var scope = factory.Services.CreateScope(); var rollouts = scope.ServiceProvider.GetRequiredService<MaintenanceRolloutService>(); var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
        var commandStore = scope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Commands.ICommandStore>(); var committer = scope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Commands.ICommandStateCommitter>();
        await rollouts.ProcessDueAsync(default); var row = (await store.FindAsync(tenant, MaintenanceRolloutService.Kind, taskId))!; var data = row.Read<IoTPlatform.Modules.Maintenance.MaintenanceRollout>();
        var canary = Assert.Single(data.Targets, target => target.CommandId is not null); var command = (await commandStore.FindAsync(tenant, canary.CommandId!.Value))!;
        var dispatching = command.BeginDispatch(factory.Clock.GetUtcNow()); Assert.True(await commandStore.TryUpdateAsync(dispatching, command.Revision));
        Assert.True(await committer.TryCommitAsync(dispatching.ApplyResult(new(true, true, false, new Dictionary<string, JsonElement>()), factory.Clock.GetUtcNow()), dispatching.Revision));
        factory.Clock.Advance(TimeSpan.FromSeconds(4)); await rollouts.ProcessDueAsync(default); row = (await store.FindAsync(tenant, MaintenanceRolloutService.Kind, taskId))!;
        Assert.Equal("Verifying", row.Read<IoTPlatform.Modules.Maintenance.MaintenanceRollout>().Targets[0].Status); Assert.Equal("Running", row.State);
        using (var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ingress/http") { Content = JsonContent.Create(new { schemaVersion = "1.0", messageId = "ota-version", tenantId = tenant, deviceId = canary.DeviceId, profileId, profileVersion = 1, kind = "Telemetry", source = "Device", observedAt = factory.Clock.GetUtcNow(), sequence = 1, quality = "Good", payload = new { firmware_version = "2.0.0" } }) })
        { message.Headers.Add("X-Device-Key-Id", "ota"); message.Headers.Authorization = new("Device", secrets[canary.DeviceId]); (await client.SendAsync(message)).EnsureSuccessStatusCode(); }
        factory.Clock.Advance(TimeSpan.FromSeconds(4)); await rollouts.ProcessDueAsync(default); row = (await store.FindAsync(tenant, MaintenanceRolloutService.Kind, taskId))!;
        Assert.Equal("Paused", row.State); Assert.Equal("Confirmed", row.Read<IoTPlatform.Modules.Maintenance.MaintenanceRollout>().Targets[0].Status);
        (await client.PostAsJsonAsync($"/api/v1/maintenance/tasks/{taskId}/rollout/resume?tenantId={tenant}", new { expectedRevision = row.Revision })).EnsureSuccessStatusCode();
        await rollouts.ProcessDueAsync(default); row = (await store.FindAsync(tenant, MaintenanceRolloutService.Kind, taskId))!; var second = row.Read<IoTPlatform.Modules.Maintenance.MaintenanceRollout>().Targets[1];
        var rejected = (await commandStore.FindAsync(tenant, second.CommandId!.Value))!; var sending = rejected.BeginDispatch(factory.Clock.GetUtcNow()); Assert.True(await commandStore.TryUpdateAsync(sending, rejected.Revision));
        Assert.True(await committer.TryCommitAsync(sending.ApplyResult(new(false, false, false, new Dictionary<string, JsonElement>(), "fixture.rejected", "设备拒绝此固件"), factory.Clock.GetUtcNow()), sending.Revision));
        factory.Clock.Advance(TimeSpan.FromSeconds(4)); await rollouts.ProcessDueAsync(default); row = (await store.FindAsync(tenant, MaintenanceRolloutService.Kind, taskId))!;
        Assert.Equal("Paused", row.State); Assert.Null(row.Read<IoTPlatform.Modules.Maintenance.MaintenanceRollout>().Targets[2].CommandId);
        (await client.PostAsJsonAsync($"/api/v1/maintenance/tasks/{taskId}/rollout/cancel?tenantId={tenant}", new { expectedRevision = row.Revision })).EnsureSuccessStatusCode();
        await rollouts.ProcessDueAsync(default); Assert.Equal("Cancelled", (await store.FindAsync(tenant, MaintenanceRolloutService.Kind, taskId))!.State);
        var task = await scope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Maintenance.MaintenanceService>().GetRequiredTaskAsync(tenant, taskId);
        response = await client.PostAsJsonAsync("/api/v1/scenes/", new
        {
            tenantId = tenant,
            enabled = true,
            definition = new
            {
                name = "手动设备动作",
                trigger = "Manual",
                conditions = Array.Empty<object>(),
                matchMode = "All",
                actions = new[] { new { actionId = "command", kind = "Command", name = "设备命令", deviceId = ids[0], functionId = "firmware.update", parameters = task.Parameters, allowHighRisk = true } }
            }
        });
        response.EnsureSuccessStatusCode(); var sceneId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        response = await client.PostAsJsonAsync($"/api/v1/scenes/{sceneId}/run", new { tenantId = tenant, requestId = Guid.NewGuid() }); response.EnsureSuccessStatusCode(); var executionId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var sceneService = scope.ServiceProvider.GetRequiredService<SceneService>(); await sceneService.ProcessExecutionsAsync(default);
        var execution = (await store.FindAsync(tenant, SceneService.Executions, executionId))!;
        Assert.Equal("Waiting", execution.State); var actionCommand = (await commandStore.FindAsync(tenant, execution.Read<SceneExecution>().Actions[0].ReferenceId!.Value))!;
        Assert.True(actionCommand.Deadline <= factory.Clock.GetUtcNow().AddMinutes(2));
        var sendingAction = actionCommand.BeginDispatch(factory.Clock.GetUtcNow()); Assert.True(await commandStore.TryUpdateAsync(sendingAction, actionCommand.Revision));
        Assert.True(await committer.TryCommitAsync(sendingAction.ApplyResult(new(true, true, false, new Dictionary<string, JsonElement>()), factory.Clock.GetUtcNow()), sendingAction.Revision));
        factory.Clock.Advance(TimeSpan.FromSeconds(3)); await sceneService.ProcessExecutionsAsync(default);
        Assert.Equal("Succeeded", (await store.FindAsync(tenant, SceneService.Executions, executionId))!.State);

    }

    [Fact]
    public async Task Partial_sms_retries_only_unaccepted_targets_and_expired_work_does_not_send()
    {
        await using var factory = new DeliveryFactory(); using var client = factory.CreateClient(); var tenant = await TenantAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/notifications/channels", new
        {
            tenantId = tenant,
            name = "短信夹具",
            provider = "TencentSms",
            enabled = true,
            settings = new { appId = "fixture", signName = "fixture", templateId = "fixture", region = "ap-guangzhou", phoneNumbers = "+8613800000000,+8613800000001" },
            secrets = new { secretId = "fixture", secretKey = "fixture" },
            expectedRevision = 0
        });
        response.EnsureSuccessStatusCode(); var channel = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = factory.Services.CreateScope(); var service = scope.ServiceProvider.GetRequiredService<NotificationService>(); var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
        var receipt = JsonSerializer.Serialize(new[] { new { phoneNumber = "+8613800000000", code = "Ok" }, new { phoneNumber = "+8613800000001", code = "LimitExceeded" } });
        factory.Transport.NextResult = new(false, "one accepted", receipt, false, "PartiallyAccepted");
        var row = await service.EnqueueAsync(tenant, channel, "部分受理", "测试", "development-admin", "Test", null, "partial", default);
        await service.ProcessDueAsync(default); row = (await store.FindAsync(tenant, NotificationService.Deliveries, row.Id))!; Assert.Equal("PartiallyAccepted", row.State);
        (await client.PostAsync($"/api/v1/notifications/deliveries/{row.Id}/retry?tenantId={tenant}&expectedRevision={row.Revision}", null)).EnsureSuccessStatusCode();
        await service.ProcessDueAsync(default); Assert.Equal(new[] { "+8613800000001" }, factory.Transport.LastDelivery!.Targets);
        Assert.Equal("ProviderAccepted", (await store.FindAsync(tenant, NotificationService.Deliveries, row.Id))!.State);
        var sends = factory.Transport.Sends;
        var expired = await service.EnqueueAsync(tenant, channel, "过期", "不发送", "development-admin", "Test", null, "expired", default, factory.Clock.GetUtcNow().AddSeconds(1));
        factory.Clock.Advance(TimeSpan.FromSeconds(2)); await service.ProcessDueAsync(default);
        Assert.Equal("Expired", (await store.FindAsync(tenant, NotificationService.Deliveries, expired.Id))!.State); Assert.Equal(sends, factory.Transport.Sends);
    }

    private static async Task<Guid> TenantAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/tenants/", new { name = Guid.NewGuid().ToString(), description = (string?)null });
        response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
    private static async Task<Guid> ChannelAsync(HttpClient client, Guid tenant)
    {
        var response = await client.PostAsJsonAsync("/api/v1/notifications/channels", new
        {
            tenantId = tenant,
            name = "测试渠道",
            provider = "Webhook",
            enabled = true,
            settings = new { url = "https://receiver.example.test/notify" },
            secrets = new { token = "test-only-private-token" },
            expectedRevision = 0
        });
        response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed class DeliveryFactory(bool realSmtp = false) : WebApplicationFactory<Program>
    {
        public ManualClock Clock { get; } = new();
        public CapturingTransport Transport { get; } = new();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Workers:Enabled", "false");
            builder.UseSetting("Notifications:AllowPrivateNetwork", realSmtp.ToString());
            builder.UseSetting("Notifications:AllowInsecureSmtp", realSmtp.ToString());
            builder.ConfigureServices(services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(Clock); if (!realSmtp) { services.RemoveAll<INotificationTransport>(); services.AddSingleton<INotificationTransport>(Transport); } });
        }
    }
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.Parse("2026-11-03T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }
    private sealed class CapturingTransport : INotificationTransport
    {
        public int Sends;
        public NotificationSendResult? NextResult { get; set; }
        public NotificationDelivery? LastDelivery { get; private set; }
        public ValueTask<NotificationSendResult> SendAsync(Guid deliveryId, NotificationChannel channel, JsonElement secrets, NotificationDelivery delivery, CancellationToken cancellationToken = default)
        { Interlocked.Increment(ref Sends); LastDelivery = delivery; var result = NextResult ?? new NotificationSendResult(true, "local fixture accepted", deliveryId.ToString()); NextResult = null; return ValueTask.FromResult(result); }
    }

    private sealed class SmtpReceiver : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public TaskCompletionSource<string> Message { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SmtpReceiver() { _listener.Start(); _loop = ServeAsync(); }
        private async Task ServeAsync()
        {
            using var socket = await _listener.AcceptTcpClientAsync(_stop.Token);
            await using var stream = socket.GetStream(); using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 fixture.local SMTP");
            while (!_stop.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(_stop.Token); if (line is null) break;
                if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("354 Continue"); var body = new StringBuilder();
                    while ((line = await reader.ReadLineAsync(_stop.Token)) is not null && line != ".") body.Append(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line).Append("\r\n");
                    Message.TrySetResult(body.ToString()); await writer.WriteLineAsync("250 2.0.0 queued");
                }
                else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase)) { await writer.WriteLineAsync("221 Bye"); break; }
                else await writer.WriteLineAsync("250 fixture.local");
            }
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel(); _listener.Stop();
            try { await _loop; } catch (Exception e) when (e is OperationCanceledException or SocketException or IOException) { }
            _stop.Dispose();
        }
    }
}
