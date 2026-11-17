using System.Globalization;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public static class ProfilePayloadValidator
{
    public static void ValidateMessage(
        ProductProfile profile,
        DeviceMessageKind kind,
        string? eventType,
        IReadOnlyDictionary<string, JsonElement> payload, IReadOnlyDictionary<string, DevicePointMetadata>? metadata = null)
    {
        if (kind != DeviceMessageKind.Event)
        {
            ValidatePoints(profile, payload, metadata: metadata);
            return;
        }

        if (string.IsNullOrWhiteSpace(eventType))
            throw new DomainRuleException("event.type_required", "Event messages require an eventType.");
        var definition = profile.Events.FirstOrDefault(item => item.EventType == eventType.Trim())
            ?? throw new DomainRuleException("event.type_not_defined", $"Event '{eventType}' is not defined by profile {profile.Id}.");
        ProfileSchemaValidator.EnsureValidInstance(
            definition.PayloadSchema,
            JsonSerializer.Serialize(payload),
            "event.payload_invalid");
    }

    public static void ValidatePoints(ProductProfile profile, IReadOnlyDictionary<string, JsonElement> payload, bool allowCalculated = false, IReadOnlyDictionary<string, DevicePointMetadata>? metadata = null)
    {
        var definitions = profile.Properties.ToDictionary(point => point.PointId, StringComparer.Ordinal);
        foreach (var pair in payload)
        {
            if (!definitions.TryGetValue(pair.Key, out var definition))
                throw new DomainRuleException("telemetry.point_not_defined", $"Point '{pair.Key}' is not defined by profile {profile.Id}.");
            if (definition.SamplingMode == SamplingMode.Calculated && !allowCalculated)
                throw new DomainRuleException("telemetry.calculated_point_read_only", "计算点由平台生成，设备不能直接上报。 ");
            if (metadata?.GetValueOrDefault(pair.Key)?.Quality is not (TelemetryQuality.Bad or TelemetryQuality.Offline)) ValidateValue(definition, pair.Value);
        }
    }

    public static void ValidateWritable(ProductProfile profile, IReadOnlyDictionary<string, JsonElement> values)
    {
        if (values is null) throw new DomainRuleException("shadow.payload_invalid", "期望参数必须是对象。 ");
        foreach (var key in values.Keys)
        {
            var point = profile.Properties.FirstOrDefault(p => p.PointId == key);
            if (point is null || !point.AccessMode.HasFlag(PointAccessMode.Write) || point.SamplingMode == SamplingMode.Calculated)
                throw new DomainRuleException("shadow.point_not_writable", $"属性“{point?.Name ?? key}”不存在或不可写。");
        }
        ValidatePoints(profile, values);
    }

    private static void ValidateValue(PointDefinition definition, JsonElement value)
    {
        var validType = definition.DataType switch
        {
            CapabilityDataType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            CapabilityDataType.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            CapabilityDataType.Decimal => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number),
            CapabilityDataType.String => value.ValueKind == JsonValueKind.String,
            CapabilityDataType.Enumeration => value.ValueKind is JsonValueKind.String or JsonValueKind.Number,
            CapabilityDataType.Timestamp => value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
            CapabilityDataType.Object => value.ValueKind is JsonValueKind.Object or JsonValueKind.Array,
            _ => false
        };
        if (!validType)
            throw new DomainRuleException("telemetry.point_type_invalid", $"Point '{definition.PointId}' does not match {definition.DataType}.");

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var numeric))
        {
            if (definition.Minimum is { } minimum && numeric < minimum || definition.Maximum is { } maximum && numeric > maximum)
                throw new DomainRuleException("telemetry.point_range_invalid", $"Point '{definition.PointId}' is outside the profile range.");
        }

        if (definition.DataType == CapabilityDataType.Enumeration && definition.EnumMap is { Count: > 0 })
        {
            var key = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            if (!definition.EnumMap.ContainsKey(key))
                throw new DomainRuleException("telemetry.point_enum_invalid", $"Point '{definition.PointId}' contains an unknown enum value.");
        }
    }
}
