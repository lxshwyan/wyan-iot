using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public static class DriverMappingValidator
{
    public static void Validate(ProductProfile profile, string configuration)
    {
        using var declared = JsonDocument.Parse(profile.DeviceConfigSchema);
        if (!declared.RootElement.TryGetProperty("properties", out var fieldsSchema)
            || !fieldsSchema.TryGetProperty("functionMappings", out _)) return;
        using var json = JsonDocument.Parse(configuration);
        if (!json.RootElement.TryGetProperty("functionMappings", out var mappings)) return;
        if (mappings.ValueKind != JsonValueKind.Object) throw Invalid("功能映射必须是对象。");
        foreach (var mapping in mappings.EnumerateObject())
        {
            var function = profile.Functions.FirstOrDefault(f => f.FunctionId == mapping.Name) ?? throw Invalid("功能映射引用了不存在的物模型功能。");
            if (mapping.Value.ValueKind != JsonValueKind.Object || !mapping.Value.TryGetProperty("pointId", out var pointId) || pointId.ValueKind != JsonValueKind.String)
                throw Invalid("请为功能选择设备点位。");
            var point = profile.Properties.FirstOrDefault(p => p.PointId == pointId.GetString());
            if (point is null || !point.AccessMode.HasFlag(PointAccessMode.Write)) throw Invalid("功能只能映射到可写点位。");
            if (mapping.Value.TryGetProperty("valueMode", out var mode))
            {
                if (mode.ValueKind != JsonValueKind.String || mode.GetString() is not ("Raw" or "Engineering")) throw Invalid("请选择有效的写入单位。");
                if (mode.GetString() == "Engineering" && point.Scale == 0) throw Invalid("系数为零的点位不能按换算值写入。");
            }
            if (mapping.Value.TryGetProperty("value", out var fixedValue))
            {
                if (fixedValue.ValueKind is JsonValueKind.Null or JsonValueKind.Array or JsonValueKind.Object) throw Invalid("固定写入值类型不受支持。");
            }
            else
            {
                var parameter = mapping.Value.TryGetProperty("valueParameter", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : "value";
                using var schema = JsonDocument.Parse(function.InputSchema);
                if (parameter is null || !schema.RootElement.TryGetProperty("properties", out var fields) || !fields.TryGetProperty(parameter, out _))
                    throw Invalid("写入参数必须选择该功能已声明的输入参数。");
            }
        }
    }
    private static DomainRuleException Invalid(string message) => new("device.function_mapping_invalid", message);
}
