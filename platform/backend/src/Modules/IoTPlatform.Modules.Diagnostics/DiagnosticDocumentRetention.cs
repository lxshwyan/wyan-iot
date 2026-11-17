using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Modules.Diagnostics;

internal static class DiagnosticDocumentRetention
{
    internal static async ValueTask<int> PurgeAsync(IPlatformDocumentStore documents, string kind, DateTimeOffset now, CancellationToken ct)
    {
        var removed = 0;
        for (var batch = 0; batch < 10; batch++)
        {
            var page = await documents.QueryAsync(null, kind, new(PageSize: 1000, DueBefore: now, DataProjection: "None"), ct);
            foreach (var row in page.Items)
                if (await documents.TryDeleteAsync(row.TenantId, kind, row.Id, row.Revision, ct)) removed++;
            if (page.Items.Count < 1000) break;
        }
        return removed;
    }
}
