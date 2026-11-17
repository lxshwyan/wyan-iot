using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class ProductEndpoints
{
    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/products").WithTags("Products");

        group.MapGet("/templates", async (
            Guid tenantId,
            HttpContext context,
            ProductTemplateService templateService,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-template",
                cancellationToken: cancellationToken);
            var customTemplates = await templateService.ListAsync(tenantId, cancellationToken);
            return Results.Ok(
                ProductProfileTemplates.List().Select(ToSummary)
                    .Concat(customTemplates.Select(ToSummary)));
        }).WithName("ListProductTemplates");

        group.MapGet("/templates/{templateId}", async (
            string templateId,
            Guid tenantId,
            HttpContext context,
            ProductTemplateService templateService,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-template",
                cancellationToken: cancellationToken);
            if (TryParseCustomTemplateId(templateId, out var id))
            {
                var custom = await templateService.GetRequiredAsync(tenantId, id, cancellationToken);
                return Results.Ok(ToResponse(custom));
            }

            return Results.Ok(ToResponse(ProductProfileTemplates.GetRequired(templateId)));
        }).WithName("GetProductTemplate");

        group.MapPost("/templates", async (
            CreateProductTemplateRequest request,
            HttpContext context,
            ProductTemplateService templateService,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                cancellationToken: cancellationToken);
            var created = await templateService.CreateAsync(ToCommand(request), cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                created.Id,
                "tenant product template created",
                cancellationToken);
            return Results.Created($"/api/v1/products/templates/{created.TemplateId}", ToResponse(created));
        }).WithName("CreateProductTemplate");

        group.MapPut("/templates/{templateId}", async (
            string templateId,
            ReplaceProductTemplateRequest request,
            HttpContext context,
            ProductTemplateService templateService,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var id = RequireCustomTemplateId(templateId);
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                id,
                cancellationToken);
            var updated = await templateService.ReplaceAsync(ToCommand(id, request), cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                id,
                $"tenant product template revision {updated.Revision}",
                cancellationToken);
            return Results.Ok(ToResponse(updated));
        }).WithName("ReplaceProductTemplate");

        group.MapDelete("/templates/{templateId}", async (
            string templateId,
            Guid tenantId,
            long expectedRevision,
            HttpContext context,
            ProductTemplateService templateService,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var id = RequireCustomTemplateId(templateId);
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                id,
                cancellationToken);
            await templateService.DeleteAsync(tenantId, id, expectedRevision, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                id,
                "tenant product template deleted",
                cancellationToken);
            return Results.NoContent();
        }).WithName("DeleteProductTemplate");

        group.MapPost("/templates/{templateId}", async (
            string templateId,
            CreateProductFromTemplateRequest request,
            HttpContext context,
            ProductProfileService service,
            ProductTemplateService templateService,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-template",
                cancellationToken: cancellationToken);
            var template = await ResolveTemplateAsync(templateId, request.TenantId, templateService, cancellationToken);
            var profile = await service.CreateAsync(new CreateProductProfileCommand(
                request.TenantId,
                request.Name,
                request.Manufacturer,
                request.Model,
                template.DriverId,
                template.DriverVersionRange,
                template.TransportConfigSchema,
                template.DeviceConfigSchema,
                template.Properties,
                template.Functions,
                template.Events,
                template.WidgetHints,
                template.PlatformContractRange), cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                profile.Id,
                $"product profile created from template {template.TemplateId}",
                cancellationToken);
            return Results.Created($"/api/v1/products/{profile.Id}", ToResponse(profile));
        }).WithName("CreateProductFromTemplate");

        group.MapGet("/", async (
            Guid tenantId,
            int? limit,
            string? cursor,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                cancellationToken: cancellationToken);
            var page = await service.ListPageAsync(tenantId, cursor, limit ?? 100, cancellationToken);
            return Results.Ok(new { items = page.Items.Select(ToResponse), page.NextCursor, page.HasMore });
        }).WithName("ListProductProfiles");

        group.MapGet("/{id:guid}", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                id,
                cancellationToken);
            var profile = await service.GetRequiredAsync(tenantId, id, cancellationToken);
            return Results.Ok(ToResponse(profile));
        }).WithName("GetProductProfile");

        group.MapGet("/profile-keys/{profileKey:guid}/versions", async (
            Guid profileKey,
            Guid tenantId,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                cancellationToken: cancellationToken);
            var versions = await service.ListVersionsAsync(tenantId, profileKey, cancellationToken);
            return Results.Ok(versions.Select(ToResponse));
        }).WithName("ListProductProfileVersions");

        group.MapPost("/", async (
            CreateProductProfileRequest request,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                cancellationToken: cancellationToken);
            var profile = await service.CreateAsync(ToCommand(request), cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                profile.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                profile.Id,
                "product profile draft created",
                cancellationToken);
            return Results.Created($"/api/v1/products/{profile.Id}", ToResponse(profile));
        }).WithName("CreateProductProfile");

        group.MapPut("/{id:guid}/definition", async (
            Guid id,
            Guid tenantId,
            ReplaceProfileDefinitionRequest request,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                cancellationToken);
            var updated = await service.ReplaceDraftDefinitionAsync(
                new ReplaceProfileDefinitionCommand(
                    tenantId,
                    id,
                    request.ExpectedRevision,
                    request.Name,
                    request.DriverId,
                    request.DriverVersionRange,
                    request.TransportConfigSchema,
                    request.DeviceConfigSchema,
                    request.Properties.Select(ToDomain).ToArray(),
                    request.Functions.Select(ToDomain).ToArray(),
                    request.Events.Select(ToDomain).ToArray(),
                    request.WidgetHints,
                    request.PlatformContractRange,
                    request.Manufacturer,
                    request.Model),
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                $"profile draft revision {updated.Revision}",
                cancellationToken);
            return Results.Ok(ToResponse(updated));
        }).WithName("ReplaceProductProfileDefinition");

        group.MapPost("/{id:guid}/publish", async (
            Guid id,
            Guid tenantId,
            PublishProfileRequest request,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                cancellationToken);
            var published = await service.PublishAsync(
                tenantId,
                id,
                request.ExpectedRevision,
                request.AllowBreakingChanges,
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                $"profile version {published.Version} published",
                cancellationToken);
            return Results.Ok(ToResponse(published));
        }).WithName("PublishProductProfile");

        group.MapPost("/{id:guid}/versions", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                cancellationToken);
            var next = await service.CreateNextVersionAsync(tenantId, id, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                next.Id,
                $"profile version {next.Version} draft created",
                cancellationToken);
            return Results.Created($"/api/v1/products/{next.Id}", ToResponse(next));
        }).WithName("CreateNextProductProfileVersion");

        group.MapPost("/{id:guid}/deprecate", async (
            Guid id,
            Guid tenantId,
            PublishProfileRequest request,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                cancellationToken);
            var deprecated = await service.DeprecateAsync(
                tenantId,
                id,
                request.ExpectedRevision,
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                id,
                $"profile version {deprecated.Version} deprecated",
                cancellationToken);
            return Results.Ok(ToResponse(deprecated));
        }).WithName("DeprecateProductProfile");

        group.MapGet("/{id:guid}/compatibility", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                id,
                cancellationToken);
            var report = await service.CheckCompatibilityAsync(tenantId, id, cancellationToken);
            return Results.Ok(new ProfileCompatibilityResponse(
                report.BackwardCompatible,
                report.Issues.Select(issue =>
                    new ProfileCompatibilityIssueDto(issue.Code, issue.Path, issue.Message)).ToArray()));
        }).WithName("CheckProductProfileCompatibility");

        group.MapGet("/{id:guid}/export", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                id,
                cancellationToken);
            var profile = await service.GetRequiredAsync(tenantId, id, cancellationToken);
            return Results.Ok(new ProfileExportDocument("1.0", ToResponse(profile)));
        }).WithName("ExportProductProfile");

        group.MapPost("/import", async (
            ImportProfileRequest request,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            if (!string.Equals(request.Document.SchemaVersion, "1.0", StringComparison.Ordinal))
            {
                throw new DomainRuleException(
                    "product.import_schema_unsupported",
                    "仅支持 Profile 导入格式 1.0。");
            }

            var document = request.Document.Profile;
            var actor = await security.AuthorizeAsync(
                context,
                document.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                cancellationToken: cancellationToken);
            var imported = await service.CreateAsync(
                new CreateProductProfileCommand(
                    document.TenantId,
                    document.Name,
                    document.Manufacturer,
                    document.Model,
                    document.DriverId,
                    document.DriverVersionRange,
                    document.TransportConfigSchema,
                    document.DeviceConfigSchema,
                    document.Properties.Select(ToDomain).ToArray(),
                    document.Functions.Select(ToDomain).ToArray(),
                    document.Events.Select(ToDomain).ToArray(),
                    document.WidgetHints,
                    document.PlatformContractRange),
                cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                document.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                imported.Id,
                "product profile imported as draft",
                cancellationToken);
            return Results.Created($"/api/v1/products/{imported.Id}", ToResponse(imported));
        }).WithName("ImportProductProfile");

        group.MapPost("/import/aliyun-tsl", async (
            ImportAliyunTslRequest request,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                cancellationToken: cancellationToken);
            var translated = AliyunTslTranslator.Import(request.Tsl);
            var imported = await service.CreateAsync(new CreateProductProfileCommand(
                request.TenantId,
                request.Name,
                request.Manufacturer,
                request.Model,
                request.DriverId,
                request.DriverVersionRange,
                "{}",
                "{}",
                translated.Properties,
                translated.Functions,
                translated.Events,
                translated.WidgetHints,
                "1.x"), cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                request.TenantId,
                PlatformActions.ProductsWrite,
                "product-profile",
                imported.Id,
                "Alibaba Cloud TSL imported as product profile draft",
                cancellationToken);
            return Results.Created($"/api/v1/products/{imported.Id}", ToResponse(imported));
        }).WithName("ImportAliyunTsl");

        group.MapGet("/{id:guid}/export/aliyun-tsl", async (
            Guid id,
            Guid tenantId,
            HttpContext context,
            ProductProfileService service,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.ProductsRead,
                "product-profile",
                id,
                cancellationToken);
            var profile = await service.GetRequiredAsync(tenantId, id, cancellationToken);
            return Results.Ok(AliyunTslTranslator.Export(profile));
        }).WithName("ExportAliyunTsl");

        return endpoints;
    }

    private static ProductTemplateSummary ToSummary(ProductProfileTemplate template) =>
        new(
            template.TemplateId,
            template.Name,
            template.Category,
            template.Description,
            template.DriverId,
            template.Properties.Count,
            template.Functions.Count,
            template.Events.Count);

    private static ProductTemplateSummary ToSummary(TenantProductTemplate template) =>
        new(
            template.TemplateId,
            template.Name,
            template.Category,
            template.Description,
            template.DriverId,
            template.Properties.Count,
            template.Functions.Count,
            template.Events.Count,
            Source: "Tenant",
            Editable: true,
            template.Revision,
            template.UpdatedAt);

    private static ProductTemplateResponse ToResponse(ProductProfileTemplate template) =>
        new(
            template.TemplateId,
            Id: null,
            TenantId: null,
            template.Name,
            template.Category,
            template.Description,
            template.DriverId,
            template.DriverVersionRange,
            template.TransportConfigSchema,
            template.DeviceConfigSchema,
            template.Properties.Select(ToDto).ToArray(),
            template.Functions.Select(ToDto).ToArray(),
            template.Events.Select(ToDto).ToArray(),
            template.WidgetHints,
            template.PlatformContractRange,
            Source: "BuiltIn",
            Editable: false,
            Revision: null,
            CreatedAt: null,
            UpdatedAt: null);

    private static ProductTemplateResponse ToResponse(TenantProductTemplate template) =>
        new(
            template.TemplateId,
            template.Id,
            template.TenantId,
            template.Name,
            template.Category,
            template.Description,
            template.DriverId,
            template.DriverVersionRange,
            template.TransportConfigSchema,
            template.DeviceConfigSchema,
            template.Properties.Select(ToDto).ToArray(),
            template.Functions.Select(ToDto).ToArray(),
            template.Events.Select(ToDto).ToArray(),
            template.WidgetHints,
            template.PlatformContractRange,
            Source: "Tenant",
            Editable: true,
            template.Revision,
            template.CreatedAt,
            template.UpdatedAt);

    private static CreateProductTemplateCommand ToCommand(CreateProductTemplateRequest request) =>
        new(
            request.TenantId,
            request.Name,
            request.Category,
            request.Description,
            request.DriverId,
            request.DriverVersionRange,
            request.TransportConfigSchema,
            request.DeviceConfigSchema,
            request.Properties.Select(ToDomain).ToArray(),
            request.Functions.Select(ToDomain).ToArray(),
            request.Events.Select(ToDomain).ToArray(),
            request.WidgetHints,
            request.PlatformContractRange);

    private static ReplaceProductTemplateCommand ToCommand(Guid id, ReplaceProductTemplateRequest request) =>
        new(
            request.TenantId,
            id,
            request.ExpectedRevision,
            request.Name,
            request.Category,
            request.Description,
            request.DriverId,
            request.DriverVersionRange,
            request.TransportConfigSchema,
            request.DeviceConfigSchema,
            request.Properties.Select(ToDomain).ToArray(),
            request.Functions.Select(ToDomain).ToArray(),
            request.Events.Select(ToDomain).ToArray(),
            request.WidgetHints,
            request.PlatformContractRange);

    private static async ValueTask<ProductProfileTemplate> ResolveTemplateAsync(
        string templateId,
        Guid tenantId,
        ProductTemplateService service,
        CancellationToken cancellationToken)
    {
        if (!TryParseCustomTemplateId(templateId, out var id))
            return ProductProfileTemplates.GetRequired(templateId);
        var custom = await service.GetRequiredAsync(tenantId, id, cancellationToken);
        return custom.ToProfileTemplate();
    }

    private static Guid RequireCustomTemplateId(string templateId)
    {
        if (TryParseCustomTemplateId(templateId, out var id))
            return id;
        throw new DomainRuleException(
            "product.template_builtin_immutable",
            "平台内置模板不能直接修改或删除，请先复制为我的模板。");
    }

    private static bool TryParseCustomTemplateId(string templateId, out Guid id)
    {
        const string prefix = "custom-";
        id = Guid.Empty;
        return templateId.StartsWith(prefix, StringComparison.Ordinal)
            && Guid.TryParseExact(templateId[prefix.Length..], "N", out id);
    }

    private static CreateProductProfileCommand ToCommand(CreateProductProfileRequest request) =>
        new(
            request.TenantId,
            request.Name,
            request.Manufacturer,
            request.Model,
            request.DriverId,
            request.DriverVersionRange,
            request.TransportConfigSchema,
            request.DeviceConfigSchema,
            request.Properties?.Select(ToDomain).ToArray(),
            request.Functions?.Select(ToDomain).ToArray(),
            request.Events?.Select(ToDomain).ToArray(),
            request.WidgetHints,
            request.PlatformContractRange);

    private static PointDefinition ToDomain(PointDefinitionDto point) =>
        PointDefinition.Create(
            point.PointId,
            point.Name,
            ParseEnum<CapabilityDataType>(point.DataType, "product.point_type_invalid"),
            ParseEnum<PointAccessMode>(point.AccessMode, "product.point_access_invalid"),
            point.Unit,
            point.Precision,
            point.Scale,
            point.Offset,
            point.Minimum,
            point.Maximum,
            point.EnumMap,
            ParseEnum<SamplingMode>(point.SamplingMode, "product.point_sampling_invalid"),
            point.SamplingIntervalMilliseconds,
            point.Deadband,
            point.QualityPolicy,
            ParseEnum<DataSensitivity>(point.Sensitivity, "product.sensitivity_invalid"),
            point.Address,
            point.Length);

    private static EventDefinition ToDomain(EventDefinitionDto item) =>
        EventDefinition.Create(
            item.EventType,
            item.Name,
            item.PayloadSchema,
            ParseEnum<DataSensitivity>(item.Sensitivity, "product.sensitivity_invalid"));

    private static FunctionDefinition ToDomain(FunctionDefinitionDto item) =>
        FunctionDefinition.Create(
            item.FunctionId,
            item.Name,
            item.InputSchema,
            ParseEnum<CommandRiskLevel>(item.RiskLevel, "product.function_risk_invalid"),
            item.MutualExclusionScope,
            item.TimeoutMilliseconds,
            ParseEnum<OfflineCommandPolicy>(item.OfflinePolicy, "product.function_offline_policy_invalid"),
            item.Idempotent,
            item.Retryable,
            ParseEnum<CommandSuccessCriterion>(
                item.SuccessCriterion,
                "product.function_success_criterion_invalid"),
            item.ReadbackExpression);

    private static T ParseEnum<T>(string value, string code)
        where T : struct, Enum
    {
        if (!Enum.TryParse<T>(value, true, out var result) || !Enum.IsDefined(result))
        {
            throw new DomainRuleException(code, $"{typeof(T).Name} 值无效。");
        }

        return result;
    }

    private static ProfileVersionResponse ToResponse(ProductProfile profile) =>
        new(
            profile.Id,
            profile.ProfileKey,
            profile.TenantId,
            profile.Name,
            profile.Manufacturer,
            profile.Model,
            profile.Version,
            profile.Status.ToString(),
            profile.DriverId,
            profile.DriverVersionRange,
            profile.TransportConfigSchema,
            profile.DeviceConfigSchema,
            profile.Properties.Select(ToDto).ToArray(),
            profile.Functions.Select(ToDto).ToArray(),
            profile.Events.Select(ToDto).ToArray(),
            profile.WidgetHints,
            profile.PlatformContractRange,
            profile.Checksum,
            profile.PublishedAt,
            profile.Revision,
            profile.CreatedAt);

    private static PointDefinitionDto ToDto(PointDefinition point) =>
        new(
            point.PointId,
            point.Name,
            point.DataType.ToString(),
            point.AccessMode.ToString(),
            point.Unit,
            point.Precision,
            point.Scale,
            point.Offset,
            point.Minimum,
            point.Maximum,
            point.EnumMap,
            point.SamplingMode.ToString(),
            point.SamplingIntervalMilliseconds,
            point.Deadband,
            point.QualityPolicy,
            point.Sensitivity.ToString(),
            point.Address,
            point.Length);

    private static EventDefinitionDto ToDto(EventDefinition item) =>
        new(item.EventType, item.Name, item.PayloadSchema, item.Sensitivity.ToString());

    private static FunctionDefinitionDto ToDto(FunctionDefinition item) =>
        new(
            item.FunctionId,
            item.Name,
            item.InputSchema,
            item.RiskLevel.ToString(),
            item.MutualExclusionScope,
            item.TimeoutMilliseconds,
            item.OfflinePolicy.ToString(),
            item.Idempotent,
            item.Retryable,
            item.SuccessCriterion.ToString(),
            item.ReadbackExpression);
}
