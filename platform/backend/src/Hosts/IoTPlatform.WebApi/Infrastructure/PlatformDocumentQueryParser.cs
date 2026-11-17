using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.WebApi;

internal static class PlatformDocumentQueryParser
{
    internal static PlatformDocumentQuery Read(HttpContext context)
    {
        int ReadInt(string key, int fallback) => int.TryParse(context.Request.Query[key], out var value) ? value : fallback;
        var page = ReadInt("page", 1); var size = ReadInt("pageSize", 20);
        var search = context.Request.Query["search"].ToString(); var state = context.Request.Query["state"].ToString();
        if (page is < 1 or > 1_000_000 || size is < 1 or > 100 || search.Length > 200)
            throw new DomainRuleException("query.invalid", "查询范围无效。");
        return new(page, size, string.IsNullOrWhiteSpace(search) ? null : search, string.IsNullOrEmpty(state) ? null : state);
    }
}
