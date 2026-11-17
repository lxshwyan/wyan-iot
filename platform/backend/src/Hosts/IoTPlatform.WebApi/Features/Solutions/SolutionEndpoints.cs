using IoTPlatform.BuildingBlocks.Contracts.Solutions;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class SolutionEndpoints
{
    public static IEndpointRouteBuilder MapSolutionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/solutions").WithTags("Solutions");

        group.MapGet("/packages", async (
            Guid tenantId,
            HttpContext context,
            SolutionPackageInstaller installer,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "solution-package",
                cancellationToken: cancellationToken);
            return Results.Ok(await installer.ListAsync(tenantId, cancellationToken));
        }).WithName("ListSolutionPackages");

        group.MapGet("/packages/{packageId}/plan", async (
            Guid tenantId,
            string packageId,
            string? version,
            HttpContext context,
            SolutionPackageInstaller installer,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "solution-package",
                cancellationToken: cancellationToken);
            return Results.Ok(await installer.BuildPlanAsync(tenantId, packageId, version, cancellationToken));
        }).WithName("PreviewSolutionPackage");

        group.MapPost("/packages/{packageId}/install", async (
            Guid tenantId,
            string packageId,
            string? version,
            HttpContext context,
            SolutionPackageInstaller installer,
            SolutionPackageRegistry registry,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsWrite,
                "solution-package",
                cancellationToken: cancellationToken);
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DevicesWrite,
                "device-group",
                cancellationToken: cancellationToken);
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.DashboardWrite,
                "dashboard",
                cancellationToken: cancellationToken);
            var package = await registry.GetRequiredAsync(tenantId, packageId, version, cancellationToken);
            var installation = await installer.InstallAsync(tenantId, packageId, version, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.ProductsWrite,
                "solution-installation",
                installation.Id,
                $"solution {package.Definition.PackageId}@{package.Definition.Version} installed with {installation.Resources.Count} resources",
                cancellationToken);
            return Results.Ok(ToResponse(installation, package.Definition));
        }).WithName("InstallSolutionPackage");

        group.MapGet("/packages/{packageId}/export", async (
            Guid tenantId,
            string packageId,
            string? version,
            HttpContext context,
            SolutionPackageRegistry registry,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "solution-package",
                cancellationToken: cancellationToken);
            return Results.Ok(await registry.ExportAsync(tenantId, packageId, version, cancellationToken));
        }).WithName("ExportSolutionPackage");

        group.MapPost("/packages/import", async (
            ImportSolutionPackageRequest request,
            HttpContext context,
            SolutionPackageRegistry registry,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "solution-package",
                cancellationToken: cancellationToken);
            var imported = await registry.ImportAsync(
                request.TenantId,
                request.Artifact,
                actor.SubjectId,
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "solution-package",
                null,
                $"solution {imported.Definition.PackageId}@{imported.Definition.Version} imported ({imported.DigestSha256})",
                cancellationToken);
            return Results.Ok(new
            {
                imported.Definition.PackageId,
                imported.Definition.Version,
                imported.Definition.Name,
                source = imported.Source,
                kind = imported.Kind.ToString(),
                imported.DigestSha256,
            });
        }).WithName("ImportSolutionPackage");

        group.MapPost("/packages/{basePackageId}/overlays", async (
            string basePackageId,
            CreateSolutionOverlayRequest request,
            HttpContext context,
            SolutionPackageRegistry registry,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "solution-package",
                cancellationToken: cancellationToken);
            var overlay = await registry.CreateOverlayAsync(
                request.TenantId,
                basePackageId,
                request,
                actor.SubjectId,
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "solution-package",
                null,
                $"customer overlay {overlay.Definition.PackageId}@{overlay.Definition.Version} created from {basePackageId}@{request.BaseVersion}",
                cancellationToken);
            return Results.Ok(await registry.ExportAsync(
                request.TenantId,
                overlay.Definition.PackageId,
                overlay.Definition.Version,
                cancellationToken));
        }).WithName("CreateSolutionOverlay");

        return endpoints;
    }

    private static SolutionInstallationResponse ToResponse(
        SolutionInstallation installation,
        SolutionPackageDefinition package) =>
        new(
            installation.Id,
            installation.TenantId,
            installation.PackageId,
            installation.PackageVersion,
            installation.PackageName,
            installation.UpgradedFromVersion,
            installation.Status.ToString(),
            installation.Resources.Select(item => new SolutionInstalledResourceResponse(
                item.StepId,
                item.ResourceType,
                item.ResourceId,
                item.Name)).ToArray(),
            installation.LastError,
            installation.Revision,
            installation.CreatedAt,
            installation.UpdatedAt,
            installation.CompletedAt,
            package.NextTasks.Select(SolutionPackageInstaller.ToResponse).ToArray());
}
