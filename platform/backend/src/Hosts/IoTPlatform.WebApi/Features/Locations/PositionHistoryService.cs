using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Telemetry;

namespace IoTPlatform.WebApi;

internal sealed class PositionHistoryService(IDeviceLocationStore locations, ILatestDeviceStateStore latest, IPlatformDocumentStore documents, TimeProvider time)
{
    internal const string Kind = "position-sample";
    internal const string Fences = "geofence";
    public async ValueTask<PositionFix?> ResolveAsync(Guid tenantId, Guid deviceId, int? maximumAge, CancellationToken ct)
    {
        var location = await locations.FindAsync(tenantId, deviceId, ct); if (location is null) return null;
        if (location.Source == "Fixed") return new(deviceId, location.Longitude!.Value, location.Latitude!.Value, location.UpdatedAt, "Fixed", $"fixed:{location.Revision}:{location.UpdatedAt:O}:{location.Longitude:R}:{location.Latitude:R}");
        var state = await latest.GetAsync(tenantId, deviceId, ct);
        var longitude = state.FirstOrDefault(point => point.PointId == location.LongitudePointId); var latitude = state.FirstOrDefault(point => point.PointId == location.LatitudePointId);
        if (longitude is null || latitude is null || longitude.MessageId != latitude.MessageId || longitude.ObservedAt != latitude.ObservedAt
            || longitude.Quality != TelemetryQuality.Good || latitude.Quality != TelemetryQuality.Good || longitude.ObservedAt < time.GetUtcNow().AddSeconds(-(maximumAge ?? location.MaximumAgeSeconds)) || longitude.ObservedAt > time.GetUtcNow().AddSeconds(60)
            || !TryCoordinate(longitude.Value, latitude.Value, out var x, out var y)) return null;
        return new(deviceId, x, y, longitude.ObservedAt, "Telemetry", longitude.MessageId);
    }

    public async ValueTask OnTelemetryAsync(DeviceMessageEnvelope message, CancellationToken ct)
    {
        if (message.Kind != DeviceMessageKind.Telemetry) return;
        var location = await locations.FindAsync(message.TenantId, message.DeviceId, ct);
        if (location is null || location.Source != "Telemetry" || !message.Payload.TryGetValue(location.LongitudePointId!, out var longitude)
            || !message.Payload.TryGetValue(location.LatitudePointId!, out var latitude) || !TryCoordinate(longitude, latitude, out var x, out var y)) return;
        var longitudeMeta = message.MetadataFor(location.LongitudePointId!); var latitudeMeta = message.MetadataFor(location.LatitudePointId!);
        if (longitudeMeta.Quality != TelemetryQuality.Good || latitudeMeta.Quality != TelemetryQuality.Good
            || longitudeMeta.ObservedAt != latitudeMeta.ObservedAt || longitudeMeta.ObservedAt > time.GetUtcNow().AddSeconds(60)) return;
        await RecordAsync(message.TenantId, new(message.DeviceId, x, y, longitudeMeta.ObservedAt, "Telemetry", message.MessageId), ct);
    }

    public ValueTask RecordFixedAsync(DeviceLocation location, CancellationToken ct) => location.Source == "Fixed"
        ? RecordAsync(location.TenantId, new(location.DeviceId, location.Longitude!.Value, location.Latitude!.Value, location.UpdatedAt, "Fixed", $"fixed:{location.Revision}:{location.UpdatedAt:O}:{location.Longitude:R}:{location.Latitude:R}"), ct) : ValueTask.CompletedTask;

    private async ValueTask RecordAsync(Guid tenantId, PositionFix fix, CancellationToken ct)
    {
        var id = DocumentData.StableId($"position:{tenantId}:{fix.DeviceId}:{fix.Source}:{fix.MessageId}");
        await documents.TrySaveAsync(new(id, tenantId, Kind, fix.DeviceId.ToString(), fix.Source, fix.ObservedAt, DocumentData.Write(fix), 1, time.GetUtcNow(), fix.DeviceId), 0, ct);
    }
    private static bool TryCoordinate(System.Text.Json.JsonElement longitude, System.Text.Json.JsonElement latitude, out double x, out double y)
    {
        x = y = 0;
        return longitude.ValueKind == System.Text.Json.JsonValueKind.Number && latitude.ValueKind == System.Text.Json.JsonValueKind.Number
            && longitude.TryGetDouble(out x) && latitude.TryGetDouble(out y) && DeviceLocation.ValidLongitude(x) && DeviceLocation.ValidLatitude(y);
    }
}
