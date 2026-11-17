using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Maintenance;

public sealed record FirmwarePackage(
    Guid Id,
    Guid TenantId,
    Guid ProductProfileId,
    string Name,
    string Version,
    Uri DownloadUri,
    string Sha256,
    long SizeBytes,
    DateTimeOffset CreatedAt)
{
    public static FirmwarePackage Create(
        Guid id, Guid tenantId, Guid productProfileId, string name, string version,
        Uri downloadUri, string sha256, long sizeBytes, DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || productProfileId == Guid.Empty)
            throw new DomainRuleException("maintenance.firmware_identifier_required", "固件包、租户和产品标识不能为空。");
        if (!downloadUri.IsAbsoluteUri || downloadUri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(downloadUri.UserInfo))
            throw new DomainRuleException("maintenance.firmware_uri_invalid", "固件下载地址必须是无内嵌凭证的 HTTPS 地址。");
        var normalizedChecksum = sha256.Trim().ToLowerInvariant();
        if (normalizedChecksum.Length != 64 || normalizedChecksum.Any(character => !Uri.IsHexDigit(character)))
            throw new DomainRuleException("maintenance.firmware_checksum_invalid", "固件 SHA-256 必须是 64 位十六进制字符串。");
        if (sizeBytes is < 1 or > 10_737_418_240)
            throw new DomainRuleException("maintenance.firmware_size_invalid", "固件大小必须在 1 字节到 10 GiB 之间。");
        return new FirmwarePackage(
            id, tenantId, productProfileId, Normalize(name, 128, "maintenance.firmware_name_invalid"),
            Normalize(version, 64, "maintenance.firmware_version_invalid"), downloadUri,
            normalizedChecksum, sizeBytes, now);
    }

    private static string Normalize(string value, int maximum, string code)
    {
        var normalized = value.Trim();
        return normalized.Length is > 0 && normalized.Length <= maximum
            ? normalized
            : throw new DomainRuleException(code, "固件文本字段为空或过长。");
    }
}

public enum MaintenanceTaskKind { Ota = 1, RemoteConfiguration = 2 }
public enum MaintenanceTaskStatus { Draft = 1, Submitted = 2, CancellationRequested = 3 }

public sealed record MaintenanceTask(
    Guid Id,
    Guid TenantId,
    MaintenanceTaskKind Kind,
    string Name,
    Guid? FirmwarePackageId,
    IReadOnlyList<Guid> DeviceIds,
    string CommandType,
    JsonElement Parameters,
    int MaxConcurrency,
    string IdempotencyKey,
    Guid? CommandBatchId,
    MaintenanceTaskStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SubmittedAt,
    long Revision)
{
    public static MaintenanceTask Create(
        Guid id, Guid tenantId, MaintenanceTaskKind kind, string name, Guid? firmwarePackageId,
        IEnumerable<Guid> deviceIds, string commandType, JsonElement parameters, int maxConcurrency,
        DateTimeOffset now)
    {
        var targets = deviceIds.Distinct().ToArray();
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new DomainRuleException("maintenance.task_identifier_required", "运维任务和租户标识不能为空。");
        if (!Enum.IsDefined(kind) || (kind == MaintenanceTaskKind.Ota && firmwarePackageId is null))
            throw new DomainRuleException("maintenance.task_kind_invalid", "运维任务类型或固件引用无效。");
        if (targets.Length is < 1 or > 10_000 || targets.Contains(Guid.Empty))
            throw new DomainRuleException("maintenance.task_targets_invalid", "运维任务必须包含 1 到 10,000 个有效设备。");
        var normalizedName = name.Trim();
        var normalizedCommand = commandType.Trim();
        if (normalizedName.Length is < 1 or > 128 || normalizedCommand.Length is < 1 or > 128)
            throw new DomainRuleException("maintenance.task_text_invalid", "任务名称或命令类型为空或过长。");
        if (parameters.ValueKind != JsonValueKind.Object)
            throw new DomainRuleException("maintenance.parameters_invalid", "运维参数必须是 JSON 对象。");
        return new MaintenanceTask(
            id, tenantId, kind, normalizedName, firmwarePackageId, targets, normalizedCommand,
            parameters.Clone(), Math.Clamp(maxConcurrency, 1, 128), $"maintenance:{id:N}", null,
            MaintenanceTaskStatus.Draft, now, null, 1);
    }

    public MaintenanceTask Submit(Guid commandBatchId, DateTimeOffset now)
    {
        if (Status != MaintenanceTaskStatus.Draft || commandBatchId == Guid.Empty)
            throw new DomainRuleException("maintenance.task_not_startable", "只有草稿运维任务可以提交。");
        return this with { CommandBatchId = commandBatchId, Status = MaintenanceTaskStatus.Submitted, SubmittedAt = now, Revision = Revision + 1 };
    }

    public MaintenanceTask RequestCancellation()
    {
        if (Status == MaintenanceTaskStatus.CancellationRequested) return this;
        return this with { Status = MaintenanceTaskStatus.CancellationRequested, Revision = Revision + 1 };
    }
}
