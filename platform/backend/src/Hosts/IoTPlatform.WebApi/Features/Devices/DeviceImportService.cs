using System.Security.Cryptography;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class DeviceImportService(IPlatformDocumentStore store, IDeviceStore deviceStore, DeviceService devices,
    ProductProfileService profiles, TenantAccessService access, BackgroundActorResolver actors, IIntegrationSecretProtector protector,
    IGatewayRuntimeStore gateways, TimeProvider time)
{
    internal const string Kind = "device-import";

    public async ValueTask<PlatformDocument> PreviewAsync(Guid tenantId, Guid requestId, string fileName, Guid defaultProfile,
        bool prepareAccess, IReadOnlyList<DeviceImportInput> inputs, ActorPrincipal actor, CancellationToken ct)
    {
        if (requestId == Guid.Empty || inputs is null || inputs.Count is < 1 or > 1000 || string.IsNullOrWhiteSpace(fileName) || fileName.Length > 200)
            throw new DomainRuleException("import.file_invalid", "请上传1到1000行设备数据，文件名不超过200字。");
        inputs = inputs.Select(input => Normalize(input ?? new("", ""), defaultProfile)).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { defaultProfile, prepareAccess, inputs }, DocumentData.Options)));
        var id = DocumentData.StableId($"import:{tenantId}:{requestId}");
        var existing = await store.FindAsync(tenantId, Kind, id, ct);
        if (existing is not null)
        {
            if (existing.Read<DeviceImportBatch>().RequestHash != hash) throw new DomainRuleException("import.request_mismatch", "预检请求已用于其他文件，请重新选择文件。");
            return existing;
        }
        var duplicates = inputs.Where(i => i is not null && !string.IsNullOrWhiteSpace(i.ExternalId)).GroupBy(i => i.ExternalId.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var planned = inputs.Select((input, index) => (Input: input, Index: index)).Where(item => !duplicates.Contains(item.Input.ExternalId))
            .GroupBy(item => item.Input.ExternalId, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var validated = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
        async ValueTask<Device?> ResolveParentAsync(string external, HashSet<string> chain)
        {
            if (await deviceStore.FindByExternalIdAsync(tenantId, external, ct) is { } existingParent) return existingParent;
            if (validated.TryGetValue(external, out var cached)) return cached;
            if (!planned.TryGetValue(external, out var candidate)) return null;
            if (!chain.Add(external) || chain.Count > DeviceService.MaximumTopologyDepth)
                throw new DomainRuleException("import.parent_cycle", "父设备关系存在循环或超过16层。");
            try
            {
                var parent = await ValidateAsync(tenantId, candidate.Input, actor, DocumentData.StableId($"import-device:{tenantId}:{id}:{candidate.Index}"), ct,
                    next => ResolveParentAsync(next, chain));
                validated[external] = parent; return parent;
            }
            finally { chain.Remove(external); }
        }
        var rows = new List<DeviceImportItem>();
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index]; var deviceId = DocumentData.StableId($"import-device:{tenantId}:{id}:{index}");
            try
            {
                if (input is null) throw new DomainRuleException("import.row_invalid", "设备数据不能为空。");
                input = Normalize(input, defaultProfile);
                if (duplicates.Contains(input.ExternalId)) throw new DomainRuleException("import.duplicate_in_file", "文件中的设备编号重复。");
                await ValidateAsync(tenantId, input, actor, deviceId, ct, external => ResolveParentAsync(external, new(StringComparer.OrdinalIgnoreCase) { input.ExternalId }));
                rows.Add(new(index + 1, input, "Ready", deviceId));
            }
            catch (Exception e) when (e is DomainRuleException or ResourceNotFoundException or AccessDeniedException)
            { rows.Add(new(index + 1, Normalize(input ?? new("", ""), defaultProfile), "Invalid", deviceId, e is DomainRuleException d ? d.ErrorCode : "import.reference_invalid", e.Message)); }
        }
        var data = new DeviceImportBatch(Path.GetFileName(fileName), actor.SubjectId, hash, defaultProfile, prepareAccess, rows, time.GetUtcNow(), new(0, 0, 0, 0, 0, 0, 0)).Recount();
        var row = new PlatformDocument(id, tenantId, Kind, data.FileName, data.Summary.Ready > 0 ? "Prepared" : "Invalid", null, DocumentData.Write(data), 1, time.GetUtcNow());
        if (!await store.TrySaveAsync(row, 0, ct)) return (await store.FindAsync(tenantId, Kind, id, ct))!;
        return row;
    }

    private static DeviceImportInput Normalize(DeviceImportInput input, Guid defaultProfile) => input with
    {
        Kind = !string.IsNullOrWhiteSpace(input.ParentExternalId) && input.Kind == "Device" ? "Child" : input.Kind,
        Name = input.Name?.Trim() ?? "",
        ExternalId = input.ExternalId?.Trim() ?? "",
        ProductProfileId = input.ProductProfileId ?? defaultProfile,
        ParentExternalId = string.IsNullOrWhiteSpace(input.ParentExternalId) ? null : input.ParentExternalId.Trim(),
        TransportConfig = input.TransportConfig is null or { ValueKind: JsonValueKind.Undefined } ? DocumentData.Write(new { }) : input.TransportConfig!.Value.Clone(),
        DeviceConfig = input.DeviceConfig is null or { ValueKind: JsonValueKind.Undefined } ? DocumentData.Write(new { }) : input.DeviceConfig!.Value.Clone()
    };

    private async ValueTask<Device> ValidateAsync(Guid tenantId, DeviceImportInput input, ActorPrincipal actor, Guid deviceId, CancellationToken ct, Func<string, ValueTask<Device?>>? plannedParent = null)
    {
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesWrite, "device", deviceId, ct);
        if (input.ProductProfileId is not { } profileId || profileId == Guid.Empty) throw new DomainRuleException("import.product_required", "请选择已发布产品。");
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.ProductsRead, "product-profile", profileId, ct);
        var profile = await profiles.GetRequiredAsync(tenantId, profileId, ct);
        if (profile.Status != ProfileStatus.Published) throw new DomainRuleException("import.product_unpublished", "设备只能使用已发布产品版本。");
        var connectionMode = input.ConnectionMode == "Auto" ? profile.DriverId == "mqtt.normalized" ? "PlatformAuthenticated" : "DriverManaged" : input.ConnectionMode;
        if (!Enum.TryParse<DeviceKind>(input.Kind, out var kind) || !Enum.IsDefined(kind) || !Enum.TryParse<DeviceConnectionMode>(connectionMode, out var mode) || !Enum.IsDefined(mode))
            throw new DomainRuleException("import.kind_invalid", "设备类型或接入方式无效。");
        ProfileSchemaValidator.EnsureValidInstance(profile.TransportConfigSchema, input.TransportConfig!.Value.GetRawText(), "import.transport_invalid");
        ProfileSchemaValidator.EnsureValidInstance(profile.DeviceConfigSchema, input.DeviceConfig!.Value.GetRawText(), "import.configuration_invalid");
        DriverMappingValidator.Validate(profile, input.DeviceConfig.Value.GetRawText());
        var parent = input.ParentExternalId is { } external ? await deviceStore.FindByExternalIdAsync(tenantId, external, ct)
            ?? (plannedParent is null ? null : await plannedParent(external))
            ?? throw new DomainRuleException("import.parent_missing", "父设备不存在，请把父设备加入本文件或先行建档。") : null;
        if (parent?.LifecycleStatus == DeviceLifecycleStatus.Decommissioned) throw new DomainRuleException("import.parent_retired", "父设备已经退役，请选择在用设备。");
        if (parent is not null) await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", parent.Id, ct);
        var existing = await deviceStore.FindByExternalIdAsync(tenantId, input.ExternalId, ct);
        if (existing is not null && existing.Id != deviceId) throw new DomainRuleException("import.external_id_exists", "设备编号已经存在，请勿重复导入。");
        return Device.Register(deviceId, tenantId, profileId, parent?.Id, input.Name, input.ExternalId, kind,
            input.TransportConfig!.Value.GetRawText(), input.DeviceConfig!.Value.GetRawText(), time.GetUtcNow(), parent?.ConnectionMode ?? mode);
    }

    public async ValueTask<PlatformDocument> QueueAsync(PlatformDocument row, long expectedRevision, ActorPrincipal actor, CancellationToken ct)
    {
        if (row.State is not ("Prepared" or "CompletedWithFailures" or "Failed")) throw new DomainRuleException("import.state_invalid", "此批次不能重复提交。运行中请查看逐行结果。");
        var data = row.Read<DeviceImportBatch>();
        data = data with { OwnerSubject = actor.SubjectId, Rows = data.Rows.Select(item => item.Status is "Failed" or "NeedsAttention" ? item with { Status = "Ready", ErrorCode = null, Message = null } : item).ToArray() };
        if (!data.Rows.Any(item => item.Status == "Ready")) throw new DomainRuleException("import.no_ready_rows", "没有可导入或重试的设备行。");
        var next = row with { State = "Pending", DueAt = time.GetUtcNow(), Data = DocumentData.Write(data.Recount()), Revision = expectedRevision + 1, UpdatedAt = time.GetUtcNow() };
        if (!await store.TrySaveAsync(next, expectedRevision, ct)) throw Conflict();
        return next;
    }

    public async ValueTask<PlatformDocument> CorrectAsync(PlatformDocument row, long expectedRevision, int rowNumber,
        DeviceImportInput input, ActorPrincipal actor, CancellationToken ct)
    {
        if (row.State is "Running" or "Pending") throw new DomainRuleException("import.still_running", "运行中的批次不能修改。");
        var data = row.Read<DeviceImportBatch>(); var index = rowNumber - 1;
        if (index < 0 || index >= data.Rows.Count) throw new DomainRuleException("import.row_not_found", "设备行不存在。");
        var old = data.Rows[index];
        if (old.Status is "Created" or "Active" || await deviceStore.FindAsync(row.TenantId, old.DeviceId, ct) is not null)
            throw new DomainRuleException("import.device_exists", "此行已建档，请从设备详情编辑配置，修复后重试批次激活。");
        input = Normalize(input, data.DefaultProductProfileId);
        if (data.Rows.Any(other => other.RowNumber != rowNumber && string.Equals(other.Input.ExternalId, input.ExternalId, StringComparison.OrdinalIgnoreCase)))
            throw new DomainRuleException("import.duplicate_in_file", "文件中的设备编号重复。");
        async ValueTask<Device?> ResolvePlannedAsync(string external, HashSet<string> seen)
        {
            if (await deviceStore.FindByExternalIdAsync(row.TenantId, external, ct) is { } existingParent) return existingParent;
            if (!seen.Add(external) || seen.Count > DeviceService.MaximumTopologyDepth) throw new DomainRuleException("import.parent_cycle", "父设备关系存在循环或超过16层。");
            try
            {
                var parent = data.Rows.FirstOrDefault(item => string.Equals(item.Input.ExternalId, external, StringComparison.OrdinalIgnoreCase));
                return parent is null ? null : await ValidateAsync(row.TenantId, parent.Input, actor, parent.DeviceId, ct, next => ResolvePlannedAsync(next, seen));
            }
            finally { seen.Remove(external); }
        }
        await ValidateAsync(row.TenantId, input, actor, old.DeviceId, ct, external => ResolvePlannedAsync(external, new(StringComparer.OrdinalIgnoreCase) { input.ExternalId }));
        data = (data with { Rows = data.Rows.Select(item => item.RowNumber == rowNumber ? item with { Input = input, Status = "Ready", ErrorCode = null, Message = null } : item).ToArray() }).Recount();
        var next = row with { State = "Prepared", Data = DocumentData.Write(data), Revision = expectedRevision + 1, UpdatedAt = time.GetUtcNow() };
        if (!await store.TrySaveAsync(next, expectedRevision, ct)) throw Conflict();
        return next;
    }

    public async ValueTask ProcessDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var candidate in (await store.QueryAsync(null, Kind, new(1, 10, DueBefore: now), ct)).Items)
        {
            var row = candidate with { State = "Running", DueAt = now.AddMinutes(2), Revision = candidate.Revision + 1, UpdatedAt = now };
            if (!await store.TrySaveAsync(row, candidate.Revision, ct)) continue;
            var data = row.Read<DeviceImportBatch>(); var items = data.Rows.ToArray(); var actor = actors.Resolve(data.OwnerSubject);
            int Depth(DeviceImportItem item, HashSet<string> seen)
            {
                if (item.Input.ParentExternalId is not { } parent) return 0;
                if (!seen.Add(parent)) return 100;
                var parentItem = items.FirstOrDefault(candidate => string.Equals(candidate.Input.ExternalId, parent, StringComparison.OrdinalIgnoreCase));
                return parentItem is null ? 0 : 1 + Depth(parentItem, seen);
            }
            foreach (var index in Enumerable.Range(0, items.Length).OrderBy(index => Depth(items[index], new(StringComparer.OrdinalIgnoreCase))))
            {
                if (items[index].Status is not ("Ready" or "CreatingCredential")) continue;
                var item = items[index] with { Attempt = items[index].Attempt + 1 };
                try
                {
                    await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.DevicesWrite, "fleet-import", row.Id, ct);
                    var previous = await deviceStore.FindAsync(row.TenantId, item.DeviceId, ct);
                    if (previous is not null) item = item with { Input = item.Input with { Name = previous.Name, TransportConfig = DocumentData.Write(System.Text.Json.JsonSerializer.Deserialize<object>(previous.TransportConfig)), DeviceConfig = DocumentData.Write(System.Text.Json.JsonSerializer.Deserialize<object>(previous.DeviceConfig)) } };
                    var validation = await ValidateAsync(row.TenantId, item.Input, actor, item.DeviceId, ct);
                    var input = item.Input;
                    var parent = input.ParentExternalId is { } external ? await deviceStore.FindByExternalIdAsync(row.TenantId, external, ct) : null;
                    var device = await devices.CreateAsync(new(row.TenantId, input.ProductProfileId!.Value, parent?.Id, input.Name, input.ExternalId,
                        Enum.Parse<DeviceKind>(input.Kind), input.TransportConfig!.Value.GetRawText(), input.DeviceConfig!.Value.GetRawText(), validation.ConnectionMode, item.DeviceId), ct);
                    if (data.PrepareAccess && device.LifecycleStatus != DeviceLifecycleStatus.Active)
                    {
                        var credentials = await devices.ListCredentialsAsync(row.TenantId, device.Id, ct);
                        var keyPrefix = $"import-{row.Id:N}-{item.RowNumber}-";
                        if (items[index].Status == "CreatingCredential" && item.ProtectedCredential is null && !item.CredentialExported)
                        {
                            // A crash after issuance can leave an unrecoverable one-time secret. Revoke only this import's unexported credential.
                            foreach (var orphan in credentials.Where(credential => credential.IsActive(time.GetUtcNow()) && credential.KeyId.StartsWith(keyPrefix, StringComparison.Ordinal)))
                                await devices.RevokeCredentialAsync(row.TenantId, device.Id, orphan.Id, ct);
                            credentials = await devices.ListCredentialsAsync(row.TenantId, device.Id, ct);
                        }
                        if (device.ConnectionMode == DeviceConnectionMode.PlatformAuthenticated && device.ParentDeviceId is null
                            && !credentials.Any(credential => credential.IsActive(time.GetUtcNow())))
                        {
                            items[index] = item with { Status = "CreatingCredential" };
                            var before = data with { Rows = items.ToArray() };
                            var checkpoint = row with { Data = DocumentData.Write(before.Recount()), DueAt = time.GetUtcNow().AddMinutes(2), Revision = row.Revision + 1 };
                            if (!await store.TrySaveAsync(checkpoint, row.Revision, ct)) break;
                            row = checkpoint;
                            var issued = await devices.IssueCredentialAsync(row.TenantId, device.Id, DeviceCredentialType.ApiToken,
                                $"{keyPrefix}{Guid.NewGuid():N}", null, ct);
                            item = item with { ProtectedCredential = protector.Protect(JsonSerializer.Serialize(new { deviceId = device.Id, device.Name, device.ExternalId, keyId = issued.Credential.KeyId, secret = issued.Secret })), CredentialExported = false };
                            items[index] = item;
                            var credentialSaved = row with { Data = DocumentData.Write((data with { Rows = items.ToArray() }).Recount()), DueAt = time.GetUtcNow().AddMinutes(2), Revision = row.Revision + 1 };
                            if (!await store.TrySaveAsync(credentialSaved, row.Revision, ct)) break;
                            row = credentialSaved;
                        }
                        var readiness = await DeviceEndpoints.BuildActivationReadinessAsync(device, devices, profiles, gateways, time, ct);
                        if (readiness.Ready) device = await devices.ActivateAsync(row.TenantId, device.Id, device.Revision, ct);
                        else item = item with { Status = "NeedsAttention", ErrorCode = "import.readiness_failed", Message = string.Join("；", readiness.Checks.Where(check => check.Status == "Failed").Select(check => check.Message)) };
                    }
                    if (item.Status != "NeedsAttention") item = item with { Status = device.LifecycleStatus == DeviceLifecycleStatus.Active ? "Active" : "Created", Message = device.LifecycleStatus == DeviceLifecycleStatus.Active ? "已激活，等待设备真实上报。" : "已建档，可继续配置和激活。", ErrorCode = null };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is DomainRuleException or ResourceNotFoundException or AccessDeniedException)
                { item = item with { Status = await deviceStore.FindAsync(row.TenantId, item.DeviceId, ct) is null ? "Failed" : "NeedsAttention", ErrorCode = error is DomainRuleException domain ? domain.ErrorCode : "import.access_or_reference", Message = error.Message }; }
                catch (Exception) { item = item with { Status = "Failed", ErrorCode = "import.processing_failed", Message = "处理失败，请检查配置后重试本批次。" }; }
                items[index] = item; data = (data with { Rows = items.ToArray() }).Recount();
                var saved = row with { Data = DocumentData.Write(data), DueAt = time.GetUtcNow().AddMinutes(2), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() };
                if (!await store.TrySaveAsync(saved, row.Revision, ct)) break;
                row = saved;
            }
            data = (data with { Rows = items.ToArray() }).Recount();
            var state = data.Summary.Failed + data.Summary.Invalid + data.Summary.NeedsAttention > 0 ? "CompletedWithFailures" : "Completed";
            await store.TrySaveAsync(row with { State = state, DueAt = null, Data = DocumentData.Write(data), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() }, row.Revision, ct);
        }
    }

    public static object PublicRow(DeviceImportItem row, bool? hasReported = null) => new
    {
        hasReported,
        row.RowNumber,
        row.Input,
        row.Status,
        row.DeviceId,
        row.ErrorCode,
        row.Message,
        row.CredentialExported,
        credentialAvailable = !string.IsNullOrEmpty(row.ProtectedCredential) && !row.CredentialExported,
        row.Attempt
    };
    public static object PublicBatch(PlatformDocument row, IReadOnlySet<Guid>? visible = null, IReadOnlySet<Guid>? reported = null)
    {
        var data = row.Read<DeviceImportBatch>();
        return new
        {
            row.Id,
            row.TenantId,
            row.State,
            row.Revision,
            row.UpdatedAt,
            data.FileName,
            data.PrepareAccess,
            data.Summary,
            data.CreatedAt,
            rows = data.Rows.Select(item => PublicRow(item, visible?.Contains(item.DeviceId) == true && reported is not null ? reported.Contains(item.DeviceId) : null))
        };
    }

    public async ValueTask<IReadOnlyList<JsonElement>> ExportCredentialsAsync(PlatformDocument row, ActorPrincipal actor, CancellationToken ct)
    {
        if (row.State is "Pending" or "Running") throw new DomainRuleException("import.still_running", "请等待批次处理结束后下载接入凭据。");
        var data = row.Read<DeviceImportBatch>(); var credentials = new List<JsonElement>(); var rows = data.Rows.ToArray();
        for (var index = 0; index < rows.Length; index++)
        {
            var item = rows[index]; if (item.CredentialExported || string.IsNullOrEmpty(item.ProtectedCredential)) continue;
            await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.DevicesWrite, "device", item.DeviceId, ct);
            using var document = JsonDocument.Parse(protector.Unprotect(item.ProtectedCredential)); credentials.Add(document.RootElement.Clone());
            rows[index] = item with { CredentialExported = true, ProtectedCredential = null };
        }
        if (credentials.Count == 0) throw new DomainRuleException("import.no_credentials", "没有尚未下载的接入凭据；可在设备详情重新签发。");
        var next = row with { Data = DocumentData.Write(data with { Rows = rows }), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() };
        if (!await store.TrySaveAsync(next, row.Revision, ct)) throw Conflict();
        return credentials;
    }

    internal static DomainRuleException Conflict() => new("import.revision_conflict", "导入批次已改变，请刷新后重试。");
}
