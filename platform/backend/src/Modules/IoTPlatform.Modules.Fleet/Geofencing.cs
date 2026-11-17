using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Fleet;

public sealed record PositionFix(Guid DeviceId, double Longitude, double Latitude, DateTimeOffset ObservedAt, string Source, string MessageId);
public sealed record Geofence(string Name, double Longitude, double Latitude, double RadiusMeters, bool Enabled = true, string? Label = null)
{
    public Geofence Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 128 || !DeviceLocation.ValidLongitude(Longitude) || !DeviceLocation.ValidLatitude(Latitude)
            || !double.IsFinite(RadiusMeters) || RadiusMeters is < 10 or > 100000 || Label?.Length > 500)
            throw new DomainRuleException("geofence.invalid", "请选择地图位置，填写名称和10米到100公里的围栏半径。");
        return this with { Name = Name.Trim() };
    }
    public double DistanceMeters(double longitude, double latitude)
    {
        static double Radians(double degree) => degree * Math.PI / 180;
        var dLat = Radians(latitude - Latitude); var dLon = Radians(longitude - Longitude);
        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(Radians(Latitude)) * Math.Cos(Radians(latitude)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 6371008.8 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
