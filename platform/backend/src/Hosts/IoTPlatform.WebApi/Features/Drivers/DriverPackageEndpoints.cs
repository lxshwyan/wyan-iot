using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class DriverPackageEndpoints
{
    public const string Packages = "driver-package";
    public const string Chunks = "driver-artifact-chunk";
    public const string Deployments = "driver-deployment";
    public static IEndpointRouteBuilder MapDriverPackageEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/driver-packages").WithTags("Signed driver packages");
        group.MapGet("/", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await AuthorizeAsync(context, tenantId, security, ct); var query = PlatformDocumentQueryParser.Read(context);
            var page = await store.QueryAsync(tenantId, Packages, query, ct); return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/trust", async (Guid tenantId, HttpContext context, IConfiguration config, RequestSecurityService security, CancellationToken ct) =>
        {
            await AuthorizeAsync(context, tenantId, security, ct);
            return Results.Ok(new { keyIds = config.GetSection("Drivers:TrustedKeys").GetChildren().Select(key => key.Key), format = "iot.driver-package.v1", signature = "RSA-PSS-SHA256", maximumBytes = SignedDriverPackage.MaximumCompressedBytes });
        });
        group.MapPost("/", async (UploadDriverPackage request, HttpContext context, IPlatformDocumentStore store,
            IConfiguration config, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await AuthorizeAsync(context, request.TenantId, security, ct);
            if (request.Manifest is null || string.IsNullOrWhiteSpace(request.Base64)) throw new DomainRuleException("driver.file_invalid", "驱动签名清单和文件不能为空。");
            byte[] bytes;
            try { if (request.Base64.Length > SignedDriverPackage.MaximumCompressedBytes * 4 / 3 + 4) throw new FormatException(); bytes = Convert.FromBase64String(request.Base64); }
            catch (FormatException) { throw new DomainRuleException("driver.file_invalid", "请上传不超过16MB的签名驱动包。"); }
            try { SignedDriverPackage.Verify(request.Manifest, bytes, config.GetSection("Drivers:TrustedKeys").GetChildren().ToDictionary(key => key.Key, key => key.Value ?? "")); }
            catch (DriverContractException error) { throw new DomainRuleException(error.Code, error.Message); }
            catch (InvalidDataException) { throw new DomainRuleException("driver.archive_invalid", "驱动压缩包损坏或无法解压。"); }
            var id = DocumentData.StableId($"driver-package:{request.TenantId}:{request.Manifest.DriverId}:{request.Manifest.Version}:{request.Manifest.Sha256}");
            var existing = await store.FindAsync(request.TenantId, Packages, id, ct);
            if (existing?.State == "Ready") return Results.Ok(existing);
            var data = new DriverPackageRecord(request.Manifest, (bytes.Length + SignedDriverPackage.ChunkBytes - 1) / SignedDriverPackage.ChunkBytes, time.GetUtcNow(), actor.SubjectId);
            for (var index = 0; index < data.ChunkCount; index++)
            {
                var offset = index * SignedDriverPackage.ChunkBytes; var encoded = Convert.ToBase64String(bytes, offset, Math.Min(SignedDriverPackage.ChunkBytes, bytes.Length - offset));
                await store.TrySaveAsync(new(DocumentData.StableId($"driver-chunk:{id}:{index}"), request.TenantId, Chunks, index.ToString("D4"), "Stored", null, DocumentData.Write(new { base64 = encoded }), 1, time.GetUtcNow(), id), 0, ct);
            }
            var row = new PlatformDocument(id, request.TenantId, Packages, $"{request.Manifest.DriverId} {request.Manifest.Version}", "Ready", null, DocumentData.Write(data), 1, time.GetUtcNow());
            await store.TrySaveAsync(row, 0, ct);
            await security.RecordSucceededAsync(context, actor, request.TenantId, "runtime.manage", Packages, id, "signed driver artifact verified and registered", ct);
            return Results.Ok(row);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(24 * 1024 * 1024));
        group.MapGet("/deployments", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await AuthorizeAsync(context, tenantId, security, ct); var query = PlatformDocumentQueryParser.Read(context);
            var page = await store.QueryAsync(tenantId, Deployments, query, ct); return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapPost("/{packageId:guid}/deploy", async (Guid packageId, DeployDriverPackage request, HttpContext context, IPlatformDocumentStore store,
            IGatewayRuntimeStore gateways, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await AuthorizeAsync(context, request.TenantId, security, ct);
            var package = await store.FindAsync(request.TenantId, Packages, packageId, ct) ?? throw new ResourceNotFoundException("driver.package_not_found", "驱动包不存在。");
            var gateway = (await gateways.ListActiveAsync(time.GetUtcNow().AddSeconds(-20), ct)).FirstOrDefault(gateway => gateway.GatewayId == request.GatewayId)
                ?? throw new DomainRuleException("driver.gateway_offline", "目标网关没有近期心跳，请先启动网关。");
            if (!gateway.DriverUpdatesEnabled || gateway.DriverUpdateTenantIds?.Contains(request.TenantId) != true)
                throw new DomainRuleException("driver.gateway_not_enabled", "目标网关未授权此组织远程更新驱动，请先在网关配置启用。");
            if (request.RequestId == Guid.Empty || package.State != "Ready") throw new DomainRuleException("driver.deploy_invalid", "部署请求或驱动包状态无效。");
            var manifest = package.Read<DriverPackageRecord>().Manifest;
            var id = DocumentData.StableId($"driver-deployment:{request.TenantId}:{request.RequestId}");
            var existing = await store.FindAsync(request.TenantId, Deployments, id, ct);
            if (existing is not null)
            {
                if (existing.Read<DriverDeployment>().PackageId != packageId || existing.Read<DriverDeployment>().GatewayId != request.GatewayId)
                    throw new DomainRuleException("driver.request_mismatch", "请求标识已用于其他驱动部署。");
                return Results.Ok(existing);
            }
            var deployment = new DriverDeployment(request.GatewayId, packageId, manifest.DriverId, manifest.Version, actor.SubjectId, time.GetUtcNow().AddMinutes(5));
            var row = new PlatformDocument(id, request.TenantId, Deployments, $"{manifest.DriverId} → {request.GatewayId}", "Pending", time.GetUtcNow(), DocumentData.Write(deployment), 1, time.GetUtcNow(), DocumentData.StableId("gateway:" + request.GatewayId));
            if (!await store.TrySaveAsync(row, 0, ct)) throw new DomainRuleException("driver.deploy_conflict", "部署请求已变化，请刷新。");
            await security.RecordSucceededAsync(context, actor, request.TenantId, "runtime.manage", Deployments, id, "driver deployment queued; gateway restart required", ct);
            return Results.Accepted($"/api/v1/driver-packages/deployments?tenantId={request.TenantId}", row);
        });
        group.MapPost("/deployments/{id:guid}/cancel", async (Guid id, Guid tenantId, long expectedRevision, HttpContext context, IPlatformDocumentStore store,
            RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            await AuthorizeAsync(context, tenantId, security, ct);
            var row = await store.FindAsync(tenantId, Deployments, id, ct) ?? throw new ResourceNotFoundException("driver.deployment_not_found", "部署记录不存在。");
            if (row.State != "Pending") throw new DomainRuleException("driver.cancel_too_late", "驱动已经开始安装，不能中断；完成后可部署上一版本。");
            if (!await store.TrySaveAsync(row with { State = "Cancelled", DueAt = null, Revision = expectedRevision + 1, UpdatedAt = time.GetUtcNow() }, expectedRevision, ct))
                throw new DomainRuleException("driver.deploy_conflict", "部署记录已变化，请刷新。");
            return Results.NoContent();
        });
        return endpoints;
    }

    private static async ValueTask<ActorPrincipal> AuthorizeAsync(HttpContext context, Guid tenantId, RequestSecurityService security, CancellationToken ct)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, "runtime.manage", Packages, cancellationToken: ct);
        if (!actor.IsPlatformAdministrator) throw new AccessDeniedException("driver.platform_admin_required", "可执行驱动只能由平台管理员管理。");
        return actor;
    }
}
internal sealed record UploadDriverPackage(Guid TenantId, DriverPackageManifest Manifest, string Base64);
internal sealed record DeployDriverPackage(Guid TenantId, string GatewayId, Guid RequestId);
