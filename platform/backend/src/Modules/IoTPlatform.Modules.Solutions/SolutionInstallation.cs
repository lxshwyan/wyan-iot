using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Solutions;

public enum SolutionInstallationStatus
{
    Installing = 1,
    Completed = 2,
    Failed = 3,
}

public sealed record SolutionInstalledResource(
    string StepId,
    string ResourceType,
    Guid ResourceId,
    string Name);

public sealed record SolutionInstallation(
    Guid Id,
    Guid TenantId,
    string PackageId,
    string PackageVersion,
    string PackageName,
    string? UpgradedFromVersion,
    SolutionInstallationStatus Status,
    IReadOnlyList<SolutionInstalledResource> Resources,
    string? LastError,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt)
{
    public static SolutionInstallation Create(
        Guid id,
        Guid tenantId,
        SolutionPackageDefinition package,
        DateTimeOffset now,
        string? upgradedFromVersion = null)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new DomainRuleException("solution.installation_identifier_invalid", "安装记录和租户标识不能为空。");
        }

        return new SolutionInstallation(
            id,
            tenantId,
            package.PackageId,
            package.Version,
            package.Name,
            string.IsNullOrWhiteSpace(upgradedFromVersion) ? null : upgradedFromVersion.Trim(),
            SolutionInstallationStatus.Installing,
            [],
            null,
            1,
            now,
            now,
            null);
    }

    public SolutionInstallation Resume(DateTimeOffset now) =>
        Status == SolutionInstallationStatus.Completed
            ? this
            : this with
            {
                Status = SolutionInstallationStatus.Installing,
                LastError = null,
                Revision = Revision + 1,
                UpdatedAt = now,
            };

    public SolutionInstallation RecordResource(
        string stepId,
        string resourceType,
        Guid resourceId,
        string name,
        DateTimeOffset now)
    {
        if (Resources.Any(item => string.Equals(item.StepId, stepId, StringComparison.Ordinal)))
        {
            return this;
        }

        if (resourceId == Guid.Empty)
        {
            throw new DomainRuleException("solution.resource_id_invalid", "已安装资源标识不能为空。");
        }

        return this with
        {
            Resources = [.. Resources, new SolutionInstalledResource(
                Normalize(stepId, 100, "solution.step_id_invalid"),
                Normalize(resourceType, 100, "solution.resource_type_invalid"),
                resourceId,
                Normalize(name, 200, "solution.resource_name_invalid"))],
            Revision = Revision + 1,
            UpdatedAt = now,
        };
    }

    public SolutionInstallation Complete(DateTimeOffset now) => this with
    {
        Status = SolutionInstallationStatus.Completed,
        LastError = null,
        Revision = Revision + 1,
        UpdatedAt = now,
        CompletedAt = now,
    };

    public SolutionInstallation Fail(string error, DateTimeOffset now) => this with
    {
        Status = SolutionInstallationStatus.Failed,
        LastError = Normalize(error, 500, "solution.error_invalid"),
        Revision = Revision + 1,
        UpdatedAt = now,
    };

    private static string Normalize(string value, int maximumLength, string code)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 || normalized.Length > maximumLength)
        {
            throw new DomainRuleException(code, "应用模板安装字段无效。");
        }

        return normalized;
    }
}

public interface ISolutionInstallationStore
{
    ValueTask<SolutionInstallation> GetOrCreateAsync(
        SolutionInstallation candidate,
        CancellationToken cancellationToken = default);

    ValueTask<SolutionInstallation?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SolutionInstallation>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<bool> TryUpdateAsync(
        SolutionInstallation installation,
        long expectedRevision,
        CancellationToken cancellationToken = default);
}

public sealed class SolutionInstallationService(
    ISolutionInstallationStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public ValueTask<IReadOnlyList<SolutionInstallation>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, cancellationToken);

    public ValueTask<SolutionInstallation?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default) =>
        store.FindAsync(tenantId, packageId, packageVersion, cancellationToken);

    public async ValueTask<SolutionInstallation> StartOrResumeAsync(
        Guid tenantId,
        SolutionPackageDefinition package,
        string? upgradedFromVersion = null,
        CancellationToken cancellationToken = default)
    {
        var current = await store.GetOrCreateAsync(
            SolutionInstallation.Create(ids.NewGuid(), tenantId, package, timeProvider.GetUtcNow(), upgradedFromVersion),
            cancellationToken);
        if (current.Status is not SolutionInstallationStatus.Failed)
        {
            return current;
        }

        return await UpdateAsync(current.Resume(timeProvider.GetUtcNow()), current.Revision, cancellationToken);
    }

    public async ValueTask<SolutionInstallation> RecordResourceAsync(
        SolutionInstallation installation,
        string stepId,
        string resourceType,
        Guid resourceId,
        string name,
        CancellationToken cancellationToken = default)
    {
        var updated = installation.RecordResource(
            stepId,
            resourceType,
            resourceId,
            name,
            timeProvider.GetUtcNow());
        return ReferenceEquals(updated, installation)
            ? installation
            : await UpdateAsync(updated, installation.Revision, cancellationToken);
    }

    public ValueTask<SolutionInstallation> CompleteAsync(
        SolutionInstallation installation,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(installation.Complete(timeProvider.GetUtcNow()), installation.Revision, cancellationToken);

    public ValueTask<SolutionInstallation> FailAsync(
        SolutionInstallation installation,
        string error,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(installation.Fail(error, timeProvider.GetUtcNow()), installation.Revision, cancellationToken);

    private async ValueTask<SolutionInstallation> UpdateAsync(
        SolutionInstallation updated,
        long expectedRevision,
        CancellationToken cancellationToken)
    {
        if (!await store.TryUpdateAsync(updated, expectedRevision, cancellationToken))
        {
            throw new DomainRuleException(
                "solution.installation_conflict",
                "应用模板正在由另一个请求安装，请刷新后重试。");
        }

        return updated;
    }
}
