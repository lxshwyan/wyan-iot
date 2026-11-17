namespace IoTPlatform.Modules.Telemetry;

public sealed record TelemetrySeriesSelection(Guid? DeviceId, string PointId, string Label = "", Guid? GroupId = null);
public sealed record SavedTelemetryQuery(string Name, IReadOnlyList<TelemetrySeriesSelection> Series, int RangeHours = 24, int BucketSeconds = 300);
