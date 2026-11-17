using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Assets;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace IoTPlatform.WebApi;

internal sealed class PlatformExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<PlatformExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (status, errorCode, title, detail) = exception switch
        {
            AssetImportValidationException validation => (
                StatusCodes.Status400BadRequest,
                "assets.import_validation_failed",
                "资产导入预检失败",
                validation.Message),
            DomainRuleException domain => (
                StatusCodes.Status400BadRequest,
                domain.ErrorCode,
                "业务规则校验失败",
                domain.Message),
            ResourceNotFoundException notFound => (
                StatusCodes.Status404NotFound,
                notFound.ErrorCode,
                "资源不存在",
                notFound.Message),
            AccessDeniedException denied => (
                StatusCodes.Status403Forbidden,
                denied.ErrorCode,
                "无权执行该操作",
                denied.Message),
            DeviceAuthenticationException authentication => (
                StatusCodes.Status401Unauthorized,
                authentication.ErrorCode,
                "设备身份验证失败",
                authentication.Message),
            IntegrationAuthenticationException authentication => (
                StatusCodes.Status401Unauthorized,
                authentication.ErrorCode,
                "第三方身份验证失败",
                authentication.Message),
            IntegrationAuthorizationException authorization => (
                StatusCodes.Status403Forbidden,
                authorization.ErrorCode,
                "第三方访问范围不足",
                authorization.Message),
            BadHttpRequestException badRequest => (
                StatusCodes.Status400BadRequest,
                "request.invalid",
                "请求参数无效",
                badRequest.Message),
            _ => (
                StatusCodes.Status500InternalServerError,
                "platform.unexpected_error",
                "服务暂时不可用",
                "发生未预期错误，请使用 traceId 联系管理员。"),
        };

        if (status >= StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled request error. TraceId: {TraceId}", httpContext.TraceIdentifier);
        }

        var problemDetails = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path,
            Extensions =
            {
                ["errorCode"] = errorCode,
                ["traceId"] = httpContext.TraceIdentifier,
            },
        };
        if (exception is AssetImportValidationException importValidation)
            problemDetails.Extensions["issues"] = importValidation.Issues;

        if (httpContext.Items["DeviceIngressTraceId"] is Guid ingressId)
        {
            httpContext.Response.Headers["X-Ingress-Trace-Id"] = ingressId.ToString("N");
            httpContext.Response.Headers["X-Ingress-Diagnostics"] = httpContext.Items["DeviceIngressDiagnostics"]?.ToString() ?? "Unavailable";
            problemDetails.Extensions["ingressTraceId"] = ingressId;
        }
        httpContext.Response.StatusCode = status;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails,
            Exception = exception,
        });
    }
}
