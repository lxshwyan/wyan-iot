using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Fleet;

public sealed record DeviceLocation(
    Guid TenantId, Guid DeviceId, string Source, double? Longitude, double? Latitude,
    string? LongitudePointId, string? LatitudePointId, int MaximumAgeSeconds,
    long Revision, DateTimeOffset UpdatedAt, string? Label = null)
{
    public static DeviceLocation Create(Guid tenantId, Guid deviceId, string source,
        double? longitude, double? latitude, string? longitudePointId, string? latitudePointId,
        int maximumAgeSeconds, long revision, DateTimeOffset now, string? label = null)
    {
        if (tenantId == Guid.Empty || deviceId == Guid.Empty || revision < 1)
            throw new DomainRuleException("location.identifier_invalid", "设备、租户或位置修订号无效。");
        if (source is not ("Fixed" or "Telemetry"))
            throw new DomainRuleException("location.source_invalid", "位置来源必须是固定坐标或设备上报。");
        if (source == "Fixed" && (!ValidLongitude(longitude) || !ValidLatitude(latitude)))
            throw new DomainRuleException("location.coordinates_invalid", "请填写有效的 WGS84 经度（-180 到 180）和纬度（-90 到 90）。");
        var lng = longitudePointId?.Trim();
        var lat = latitudePointId?.Trim();
        if (source == "Telemetry" && (string.IsNullOrEmpty(lng) || string.IsNullOrEmpty(lat) || lng == lat || lng.Length > 128 || lat.Length > 128))
            throw new DomainRuleException("location.points_invalid", "设备上报位置需要两个不同的经纬度点位。");
        if (maximumAgeSeconds is < 30 or > 604800)
            throw new DomainRuleException("location.age_invalid", "位置有效期必须在 30 秒到 7 天之间。");
        var normalizedLabel = label?.Trim();
        if (normalizedLabel?.Length > 500 || normalizedLabel?.Any(char.IsControl) == true)
            throw new DomainRuleException("location.label_invalid", "地点名称不能包含控制字符或超过 500 个字符。");
        return new(tenantId, deviceId, source, source == "Fixed" ? longitude : null,
            source == "Fixed" ? latitude : null, source == "Telemetry" ? lng : null,
            source == "Telemetry" ? lat : null, maximumAgeSeconds, revision, now, string.IsNullOrEmpty(normalizedLabel) ? null : normalizedLabel);
    }

    public static bool ValidLongitude(double? value) => value is double number && double.IsFinite(number) && number is >= -180 and <= 180;
    public static bool ValidLatitude(double? value) => value is double number && double.IsFinite(number) && number is >= -90 and <= 90;
}

public sealed record TenantMapSettings(Guid TenantId, string StyleUrl, long Revision, DateTimeOffset UpdatedAt)
{
    public const string DefaultStyleUrl = "https://tiles.openfreemap.org/styles/liberty";

    public static TenantMapSettings Create(Guid tenantId, string styleUrl, long revision, DateTimeOffset now)
    {
        if (tenantId == Guid.Empty || revision < 1 || styleUrl.Length > 2048
            || !Uri.TryCreate(styleUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new DomainRuleException("location.map_style_invalid", "地图样式必须是无内嵌凭证的 HTTPS MapLibre 样式地址。");
        return new(tenantId, uri.AbsoluteUri, revision, now);
    }
}

public interface IDeviceLocationStore
{
    ValueTask<DeviceLocation?> FindAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceLocation>> ListAsync(Guid tenantId, Guid? afterDeviceId, int limit, CancellationToken cancellationToken = default);
    ValueTask<bool> TrySaveAsync(DeviceLocation location, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid deviceId, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<TenantMapSettings?> GetSettingsAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<bool> TrySaveSettingsAsync(TenantMapSettings settings, long expectedRevision, CancellationToken cancellationToken = default);
}
