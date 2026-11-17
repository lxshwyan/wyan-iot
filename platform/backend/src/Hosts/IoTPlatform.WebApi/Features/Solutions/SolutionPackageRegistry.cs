using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed record ResolvedSolutionPackage(
    SolutionPackageDefinition Definition,
    string Source,
    SolutionPackageKind Kind,
    string? BasePackageId,
    string? BasePackageVersion,
    string DigestSha256);

internal sealed record SolutionProductTextOverride(
    string StepId,
    string Name,
    string Manufacturer,
    string Model);

internal sealed record SolutionGroupTextOverride(
    string StepId,
    string Name,
    string Description);

internal sealed record CreateSolutionOverlayRequest(
    Guid TenantId,
    string BaseVersion,
    string PackageId,
    string Version,
    string Name,
    string Category,
    string Description,
    string DashboardName,
    IReadOnlyList<SolutionProductTextOverride>? Products,
    IReadOnlyList<SolutionGroupTextOverride>? Groups);

internal sealed record ImportSolutionPackageRequest(
    Guid TenantId,
    SolutionPackageArtifact Artifact);

internal sealed class SolutionPackageRegistry(
    SolutionPackageRegistrationService registrations)
{
    public async ValueTask<IReadOnlyList<ResolvedSolutionPackage>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var imported = await registrations.ListAsync(tenantId, cancellationToken);
        return SolutionPackageCatalog.List()
            .Select(ToBuiltIn)
            .Concat(imported.Select(ToImported))
            .OrderBy(item => item.Definition.PackageId, StringComparer.Ordinal)
            .ThenByDescending(item => item.Definition.Version, SemanticVersionComparer.Instance)
            .ToArray();
    }

    public async ValueTask<ResolvedSolutionPackage> GetRequiredAsync(
        Guid tenantId,
        string packageId,
        string? packageVersion,
        CancellationToken cancellationToken = default)
    {
        var candidates = (await ListAsync(tenantId, cancellationToken))
            .Where(item => string.Equals(item.Definition.PackageId, packageId, StringComparison.Ordinal))
            .ToArray();
        var result = string.IsNullOrWhiteSpace(packageVersion)
            ? candidates.OrderByDescending(item => item.Definition.Version, SemanticVersionComparer.Instance).FirstOrDefault()
            : candidates.FirstOrDefault(item => string.Equals(item.Definition.Version, packageVersion, StringComparison.Ordinal));
        return result ?? throw new ResourceNotFoundException(
            "solution.package_not_found",
            "应用模板或指定版本不存在。");
    }

    public async ValueTask<SolutionPackageArtifact> ExportAsync(
        Guid tenantId,
        string packageId,
        string? packageVersion,
        CancellationToken cancellationToken = default)
    {
        var package = await GetRequiredAsync(tenantId, packageId, packageVersion, cancellationToken);
        return SolutionPackageArtifacts.Create(
            package.Definition,
            package.Kind,
            package.BasePackageId,
            package.BasePackageVersion);
    }

    public async ValueTask<ResolvedSolutionPackage> ImportAsync(
        Guid tenantId,
        SolutionPackageArtifact artifact,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(artifact).Length
            > SolutionPackageArtifacts.MaximumArtifactBytes)
        {
            throw new DomainRuleException("solution.artifact_too_large", "应用模板文件不能超过 512 KiB。");
        }

        var validated = SolutionPackageArtifacts.Validate(artifact);
        if (SolutionPackageCatalog.List().Any(item =>
                item.PackageId == validated.Definition.PackageId
                && item.Version == validated.Definition.Version))
        {
            throw new DomainRuleException(
                "solution.package_builtin_conflict",
                "内置模板版本不能由导入文件覆盖，请使用新的模板标识或版本。");
        }

        ValidateReferences(validated.Definition);
        if (validated.Kind == SolutionPackageKind.CustomerOverlay)
        {
            var baseline = await GetRequiredAsync(
                tenantId,
                artifact.BasePackageId!,
                artifact.BasePackageVersion,
                cancellationToken);
            if (baseline.Kind == SolutionPackageKind.CustomerOverlay)
                throw new DomainRuleException("solution.overlay_chain_invalid", "客户差异包不能继续叠加另一份差异包。");
            SolutionPackageArtifacts.ValidateCustomerOverlay(baseline.Definition, validated.Definition);
        }

        var stored = await registrations.ImportAsync(tenantId, artifact, actor, cancellationToken);
        return ToImported(stored);
    }

    public async ValueTask<ResolvedSolutionPackage> CreateOverlayAsync(
        Guid tenantId,
        string basePackageId,
        CreateSolutionOverlayRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var baseline = await GetRequiredAsync(tenantId, basePackageId, request.BaseVersion, cancellationToken);
        if (baseline.Kind == SolutionPackageKind.CustomerOverlay)
            throw new DomainRuleException("solution.overlay_chain_invalid", "客户差异包不能继续叠加另一份差异包。");

        var productOverrides = (request.Products ?? [])
            .ToDictionary(item => item.StepId, StringComparer.Ordinal);
        var groupOverrides = (request.Groups ?? [])
            .ToDictionary(item => item.StepId, StringComparer.Ordinal);
        if (productOverrides.Keys.Except(baseline.Definition.Products.Select(item => item.StepId), StringComparer.Ordinal).Any()
            || groupOverrides.Keys.Except(baseline.Definition.Groups.Select(item => item.StepId), StringComparer.Ordinal).Any())
        {
            throw new DomainRuleException("solution.overlay_step_unknown", "客户差异包包含基础模板中不存在的资源步骤。");
        }

        var definition = baseline.Definition with
        {
            PackageId = request.PackageId,
            Version = request.Version,
            Name = request.Name,
            Category = request.Category,
            Description = request.Description,
            DashboardName = request.DashboardName,
            Products = baseline.Definition.Products.Select(item =>
                productOverrides.TryGetValue(item.StepId, out var value)
                    ? item with { Name = value.Name, Manufacturer = value.Manufacturer, Model = value.Model }
                    : item).ToArray(),
            Groups = baseline.Definition.Groups.Select(item =>
                groupOverrides.TryGetValue(item.StepId, out var value)
                    ? item with { Name = value.Name, Description = value.Description }
                    : item).ToArray(),
        };
        SolutionPackageArtifacts.ValidateCustomerOverlay(baseline.Definition, definition);
        ValidateReferences(definition);
        var artifact = SolutionPackageArtifacts.Create(
            definition,
            SolutionPackageKind.CustomerOverlay,
            baseline.Definition.PackageId,
            baseline.Definition.Version);
        var stored = await registrations.ImportAsync(tenantId, artifact, actor, cancellationToken);
        return ToImported(stored);
    }

    private static void ValidateReferences(SolutionPackageDefinition definition)
    {
        var templates = ProductProfileTemplates.List()
            .Select(item => item.TemplateId)
            .ToHashSet(StringComparer.Ordinal);
        var missingTemplate = definition.Products.FirstOrDefault(item => !templates.Contains(item.TemplateId));
        if (missingTemplate is not null)
        {
            throw new DomainRuleException(
                "solution.product_template_missing",
                $"产品步骤 {missingTemplate.StepId} 引用的平台模板不存在。");
        }

        var unsupportedWidget = definition.DashboardWidgets
            .FirstOrDefault(item => !TenantDashboard.SupportedWidgetTypes.Contains(item.Type));
        if (unsupportedWidget is not null)
        {
            throw new DomainRuleException(
                "solution.widget_type_unsupported",
                $"看板组件类型 {unsupportedWidget.Type} 不受当前平台支持。");
        }
    }

    private static ResolvedSolutionPackage ToBuiltIn(SolutionPackageDefinition definition)
    {
        var artifact = SolutionPackageArtifacts.Create(definition);
        return new ResolvedSolutionPackage(
            definition,
            "BuiltIn",
            SolutionPackageKind.Standard,
            null,
            null,
            artifact.DigestSha256);
    }

    private static ResolvedSolutionPackage ToImported(SolutionPackageRegistration value) => new(
        value.Definition,
        "Imported",
        value.Kind,
        value.BasePackageId,
        value.BasePackageVersion,
        value.DigestSha256);

    private sealed class SemanticVersionComparer : IComparer<string>
    {
        public static readonly SemanticVersionComparer Instance = new();
        public int Compare(string? left, string? right) =>
            SolutionPackageArtifacts.CompareVersions(left ?? "0.0.0", right ?? "0.0.0");
    }
}
