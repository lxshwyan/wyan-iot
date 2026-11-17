using IoTPlatform.BuildingBlocks.Contracts.Solutions;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class SolutionPackageInstaller(
    SolutionInstallationService installations,
    IProductProfileStore productStore,
    ProductProfileService products,
    IFleetStore fleetStore,
    FleetService fleet,
    TenantDashboardService dashboards,
    IGatewayRuntimeStore gatewayRuntime,
    SolutionPackageRegistry registry,
    TimeProvider timeProvider)
{
    public async ValueTask<IReadOnlyList<SolutionPackageSummaryResponse>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var installed = await installations.ListAsync(tenantId, cancellationToken);
        var available = await registry.ListAsync(tenantId, cancellationToken);
        return available
            .GroupBy(item => item.Definition.PackageId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(
                item => item.Definition.Version,
                SemanticVersionComparer.Instance).First())
            .Select(resolved =>
        {
            var package = resolved.Definition;
            var packageVersions = available
                .Where(item => item.Definition.PackageId == package.PackageId)
                .Select(item => item.Definition.Version)
                .OrderByDescending(item => item, SemanticVersionComparer.Instance)
                .ToArray();
            var packageInstallations = installed
                .Where(item => item.PackageId == package.PackageId)
                .OrderByDescending(item => item.PackageVersion, SemanticVersionComparer.Instance)
                .ToArray();
            var installation = packageInstallations.FirstOrDefault(item => item.PackageVersion == package.Version)
                ?? packageInstallations.FirstOrDefault();
            var installedVersions = packageInstallations
                .Where(item => item.Status == SolutionInstallationStatus.Completed)
                .Select(item => item.PackageVersion)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(item => item, SemanticVersionComparer.Instance)
                .ToArray();
            var installedVersion = installedVersions.FirstOrDefault();
            return new SolutionPackageSummaryResponse(
                package.PackageId,
                package.Version,
                package.Name,
                package.Category,
                package.Description,
                package.Products.Count,
                package.Groups.Count,
                installation?.Status.ToString(),
                installation?.CompletedAt,
                resolved.Source,
                resolved.Kind.ToString(),
                packageVersions,
                installedVersions,
                installedVersion is not null
                    && SolutionPackageArtifacts.CompareVersions(package.Version, installedVersion) > 0,
                installedVersion);
        }).ToArray();
    }

    public async ValueTask<SolutionPackagePlanResponse> BuildPlanAsync(
        Guid tenantId,
        string packageId,
        string? packageVersion = null,
        CancellationToken cancellationToken = default)
    {
        var resolved = await registry.GetRequiredAsync(tenantId, packageId, packageVersion, cancellationToken);
        var package = resolved.Definition;
        var installation = await installations.FindAsync(
            tenantId,
            package.PackageId,
            package.Version,
            cancellationToken);
        var priorInstallation = (await installations.ListAsync(tenantId, cancellationToken))
            .Where(item => item.PackageId == package.PackageId
                && item.Status == SolutionInstallationStatus.Completed
                && SolutionPackageArtifacts.CompareVersions(item.PackageVersion, package.Version) < 0)
            .OrderByDescending(item => item.PackageVersion, SemanticVersionComparer.Instance)
            .FirstOrDefault();
        var dashboard = await dashboards.FindAsync(tenantId, cancellationToken);
        var reports = await gatewayRuntime.ListActiveAsync(
            timeProvider.GetUtcNow().AddSeconds(-15),
            cancellationToken);
        var manifests = reports.SelectMany(item => item.Manifests).ToArray();
        var drivers = package.RequiredDriverIds.Select(driverId =>
        {
            var versions = manifests
                .Where(item => string.Equals(item.DriverId, driverId, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Version)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            return new SolutionDriverCheckResponse(
                driverId,
                versions.Length > 0 ? "Available" : "Missing",
                versions);
        }).ToArray();
        var completedSteps = installation?.Resources
            .Select(item => item.StepId)
            .ToHashSet(StringComparer.Ordinal) ?? [];
        var priorSteps = priorInstallation?.Resources
            .ToDictionary(item => item.StepId, StringComparer.Ordinal) ?? [];
        var resources = package.Products.Select(item => new SolutionPlanResourceResponse(
                item.StepId,
                "product-profile",
                item.Name,
                completedSteps.Contains(item.StepId) ? "Existing" : priorSteps.ContainsKey(item.StepId) ? "Preserve" : "Create",
                completedSteps.Contains(item.StepId)
                    ? "目标版本已经记录此资源。"
                    : priorSteps.ContainsKey(item.StepId) ? "沿用已安装资源，不覆盖现场修改。" : "新版本新增资源。"))
            .Concat(package.Groups.Select(item => new SolutionPlanResourceResponse(
                item.StepId,
                "device-group",
                item.Name,
                completedSteps.Contains(item.StepId) ? "Existing" : priorSteps.ContainsKey(item.StepId) ? "Preserve" : "Create",
                completedSteps.Contains(item.StepId)
                    ? "目标版本已经记录此资源。"
                    : priorSteps.ContainsKey(item.StepId) ? "沿用已安装分组，不覆盖成员和现场调整。" : "新版本新增分组。")))
            .Append(new SolutionPlanResourceResponse(
                "dashboard.default",
                "dashboard",
                dashboard?.Name ?? package.DashboardName,
                completedSteps.Contains("dashboard.default")
                    ? "Existing"
                    : dashboard is null && !priorSteps.ContainsKey("dashboard.default") ? "Create" : "Preserve",
                completedSteps.Contains("dashboard.default")
                    ? "目标版本已经记录此看板。"
                    : dashboard is null && !priorSteps.ContainsKey("dashboard.default")
                        ? "当前租户没有看板，将创建安全默认看板。"
                        : "保留当前租户看板，不覆盖布局。"))
            .Concat((priorInstallation?.Resources ?? [])
                .Where(item => !package.Products.Any(value => value.StepId == item.StepId)
                    && !package.Groups.Any(value => value.StepId == item.StepId)
                    && item.StepId != "dashboard.default")
                .Select(item => new SolutionPlanResourceResponse(
                    item.StepId,
                    item.ResourceType,
                    item.Name,
                    "Retain",
                    "新版本不再声明此步骤；现有资源保留，不自动删除。")))
            .ToArray();
        return new SolutionPackagePlanResponse(
            package.PackageId,
            package.Version,
            package.Name,
            package.Description,
            installation?.Status.ToString(),
            installation?.Status is not SolutionInstallationStatus.Completed,
            dashboard is not null,
            priorInstallation is not null,
            priorInstallation?.PackageVersion,
            resolved.Source,
            resolved.Kind.ToString(),
            drivers,
            resources,
            package.NextTasks.Select(ToResponse).ToArray());
    }

    public async ValueTask<SolutionInstallation> InstallAsync(
        Guid tenantId,
        string packageId,
        string? packageVersion = null,
        CancellationToken cancellationToken = default)
    {
        var resolved = await registry.GetRequiredAsync(tenantId, packageId, packageVersion, cancellationToken);
        var package = resolved.Definition;
        var priorInstallation = (await installations.ListAsync(tenantId, cancellationToken))
            .Where(item => item.PackageId == package.PackageId
                && item.Status == SolutionInstallationStatus.Completed
                && SolutionPackageArtifacts.CompareVersions(item.PackageVersion, package.Version) < 0)
            .OrderByDescending(item => item.PackageVersion, SemanticVersionComparer.Instance)
            .FirstOrDefault();
        var installation = await installations.StartOrResumeAsync(
            tenantId,
            package,
            priorInstallation?.PackageVersion,
            cancellationToken);
        if (installation.Status == SolutionInstallationStatus.Completed)
        {
            return installation;
        }

        try
        {
            if (installation.Resources.Count == 0 && priorInstallation is not null)
            {
                foreach (var resource in priorInstallation.Resources)
                {
                    installation = await installations.RecordResourceAsync(
                        installation,
                        resource.StepId,
                        resource.ResourceType,
                        resource.ResourceId,
                        resource.Name,
                        cancellationToken);
                }
            }

            foreach (var blueprint in package.Products)
            {
                if (HasStep(installation, blueprint.StepId))
                {
                    continue;
                }

                var id = SolutionResourceId.Create(installation.Id, blueprint.StepId);
                var profile = await productStore.FindAsync(tenantId, id, cancellationToken);
                if (profile is null)
                {
                    var template = ProductProfileTemplates.GetRequired(blueprint.TemplateId);
                    profile = await products.CreateAsync(
                        new CreateProductProfileCommand(
                            tenantId,
                            blueprint.Name,
                            blueprint.Manufacturer,
                            blueprint.Model,
                            template.DriverId,
                            template.DriverVersionRange,
                            template.TransportConfigSchema,
                            template.DeviceConfigSchema,
                            template.Properties,
                            template.Functions,
                            template.Events,
                            template.WidgetHints,
                            template.PlatformContractRange,
                            id),
                        cancellationToken);
                }

                installation = await installations.RecordResourceAsync(
                    installation,
                    blueprint.StepId,
                    "product-profile",
                    profile.Id,
                    profile.Name,
                    cancellationToken);
            }

            foreach (var blueprint in package.Groups)
            {
                if (HasStep(installation, blueprint.StepId))
                {
                    continue;
                }

                var id = SolutionResourceId.Create(installation.Id, blueprint.StepId);
                var group = await fleetStore.FindGroupAsync(tenantId, id, cancellationToken)
                    ?? await fleet.CreateGroupAsync(
                        tenantId,
                        null,
                        blueprint.Name,
                        blueprint.Description,
                        id,
                        cancellationToken);
                installation = await installations.RecordResourceAsync(
                    installation,
                    blueprint.StepId,
                    "device-group",
                    group.Id,
                    group.Name,
                    cancellationToken);
            }

            if (!HasStep(installation, "dashboard.default"))
            {
                var dashboard = await dashboards.FindAsync(tenantId, cancellationToken);
                if (dashboard is null)
                {
                    var id = SolutionResourceId.Create(installation.Id, "dashboard.default");
                    dashboard = await dashboards.SaveAsync(
                        tenantId,
                        package.DashboardName,
                        package.DashboardWidgets.Select(item => new DashboardWidget(
                            item.WidgetId,
                            item.Type,
                            item.Title,
                            item.X,
                            item.Y,
                            item.Width,
                            item.Height,
                            item.Configuration)).ToArray(),
                        0,
                        id,
                        cancellationToken);
                }

                installation = await installations.RecordResourceAsync(
                    installation,
                    "dashboard.default",
                    "dashboard",
                    dashboard.Id,
                    dashboard.Name,
                    cancellationToken);
            }

            return await installations.CompleteAsync(installation, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var message = exception is DomainRuleException or ResourceNotFoundException
                ? exception.Message
                : "安装步骤失败，可在问题处理后重新执行。";
            try
            {
                await installations.FailAsync(
                    installation,
                    message.Length > 500 ? message[..500] : message,
                    cancellationToken);
            }
            catch (DomainRuleException)
            {
                // Preserve the original failure when another installer updated the same record.
            }

            throw;
        }
    }

    private static bool HasStep(SolutionInstallation installation, string stepId) =>
        installation.Resources.Any(item => string.Equals(item.StepId, stepId, StringComparison.Ordinal));

    internal static SolutionTaskResponse ToResponse(SolutionTaskBlueprint task) =>
        new(task.TaskId, task.Title, task.Description, task.Route);

    private sealed class SemanticVersionComparer : IComparer<string>
    {
        public static readonly SemanticVersionComparer Instance = new();
        public int Compare(string? left, string? right) =>
            SolutionPackageArtifacts.CompareVersions(left ?? "0.0.0", right ?? "0.0.0");
    }
}
