using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryCommandHistoryStore(ICommandStore commands, IBatchCommandStore batches, IDeviceStore devices) : ICommandHistoryStore
{
    public async ValueTask<CommandHistoryPage> QueryAsync(CommandHistoryQuery query, CancellationToken ct)
    {
        bool InRange(Guid id, DateTimeOffset created) => !query.DeniedRecords.Contains(id)
            && (query.From is null || created >= query.From) && (query.To is null || created <= query.To);
        bool InScope(DeviceCommand c) => (query.DeviceId is null || c.DeviceId == query.DeviceId)
            && (query.ProfileId is null || c.ProfileId == query.ProfileId);
        bool Matches(string? text) => text?.Contains(query.Search, StringComparison.OrdinalIgnoreCase) == true;
        bool HasStatus(string value) => query.Status.Length == 0 || value == query.Status;
        var matchingDevices = new HashSet<Guid>();
        if (query.Search.Length > 0)
            matchingDevices.UnionWith((await devices.ListAsync(query.TenantId, ct))
                .Where(device => Matches(device.Name) || Matches(device.ExternalId)).Select(device => device.Id));
        var rows = new List<CommandHistoryRow>();
        if (!query.Batches)
        {
            foreach (var c in await commands.ListAsync(query.TenantId, query.DeviceId, null, int.MaxValue, ct))
            {
                var status = c.Status.ToString();
                if (!InRange(c.Id, c.CreatedAt) || !InScope(c) || query.DeniedDevices.Contains(c.DeviceId) || !HasStatus(status)) continue;
                if (!(Matches(c.CommandType) || Matches(c.Id.ToString()) || Matches(status) || Matches(c.CorrelationId)
                    || Matches(c.ResultCode) || Matches(c.ResultMessage) || matchingDevices.Contains(c.DeviceId))) continue;
                rows.Add(new(c.Id, c.CommandType, status, c.CreatedAt, c.DeviceId, c.ResultCode, c.AttemptCount, c.MaxAttempts, c.CorrelationId));
            }
        }
        else
        {
            var commandsById = (await commands.ListAsync(query.TenantId, null, null, int.MaxValue, ct)).ToDictionary(c => c.Id);
            foreach (var batch in await batches.ListAsync(query.TenantId, int.MaxValue, ct))
            {
                if (!InRange(batch.Id, batch.CreatedAt)) continue;
                var items = batch.CommandIds.Select(id => commandsById.GetValueOrDefault(id)).OfType<DeviceCommand>().ToArray();
                if (items.Any(c => query.DeniedDevices.Contains(c.DeviceId)) || !items.Any(InScope)) continue;
                var succeeded = items.Count(c => c.Status == DeviceCommandStatus.Succeeded);
                var failed = items.Count(c => c.IsTerminal && c.Status is not (DeviceCommandStatus.Succeeded or DeviceCommandStatus.Cancelled));
                var status = items.All(c => c.IsTerminal) ? failed > 0 ? "CompletedWithFailures" : "Completed"
                    : batch.CancellationRequested ? "Cancelling" : "Running";
                if (!HasStatus(status) || !(Matches(batch.CommandType) || Matches(batch.Id.ToString()) || Matches(status)
                    || items.Any(c => matchingDevices.Contains(c.DeviceId)))) continue;
                rows.Add(new(batch.Id, batch.CommandType, status, batch.CreatedAt, Total: items.Length, Succeeded: succeeded, Failed: failed,
                    Running: items.Count(c => !c.IsTerminal && c.Status != DeviceCommandStatus.Accepted), MaxConcurrency: batch.MaxConcurrency));
            }
        }
        var page = rows.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArray();
        return new(page, rows.Count, rows.Count(r => r.Status is "Running" or "Cancelling" or "Accepted" or "Dispatching" or "Sent" or "DeviceAcknowledged" or "Verifying"),
            rows.Count(r => r.Status is "Succeeded" or "Completed"), rows.Count(r => r.Status is "Failed" or "Rejected" or "TimedOut" or "Expired" or "CompletedWithFailures"));
    }
}
