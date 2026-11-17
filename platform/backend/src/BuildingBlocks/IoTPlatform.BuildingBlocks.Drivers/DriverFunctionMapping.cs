using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Drivers;

public static class DriverFunctionMapping
{
    // Legacy mappings without valueMode use raw protocol units. Engineering mode is explicit and reversible.
    public static bool TryResolve(JsonElement deviceConfig, DriverCommandRequest request,
        IReadOnlyDictionary<string, DriverPoint> points, out DriverPoint? point, out JsonElement? value, out string? error)
    {
        point = null; value = null; error = null;
        if (deviceConfig.ValueKind != JsonValueKind.Object
            || !deviceConfig.TryGetProperty("functionMappings", out var mappings) || mappings.ValueKind != JsonValueKind.Object
            || !mappings.TryGetProperty(request.CommandType, out var mapping) || mapping.ValueKind != JsonValueKind.Object)
        { error = "功能尚未配置设备点位映射。"; return false; }
        if (!mapping.TryGetProperty("pointId", out var id) || id.ValueKind != JsonValueKind.String
            || !points.TryGetValue(id.GetString() ?? "", out point) || !point.Writable)
        { error = "功能必须映射到已配置的可写点位。"; return false; }
        JsonElement supplied;
        if (mapping.TryGetProperty("value", out var fixedValue)) supplied = fixedValue;
        else
        {
            var name = mapping.TryGetProperty("valueParameter", out var parameter) && parameter.ValueKind == JsonValueKind.String ? parameter.GetString() ?? "value" : "value";
            if (request.Parameters.ValueKind != JsonValueKind.Object || !request.Parameters.TryGetProperty(name, out supplied))
            { error = $"缺少功能参数：{name}。"; return false; }
        }
        var mode = mapping.TryGetProperty("valueMode", out var modeValue) && modeValue.ValueKind == JsonValueKind.String ? modeValue.GetString() : "Raw";
        if (mode is not ("Raw" or "Engineering")) { error = "点位写入单位无效。"; return false; }
        value = supplied.Clone();
        if (supplied.ValueKind == JsonValueKind.Number)
        {
            if (!supplied.TryGetDouble(out var number) || !double.IsFinite(number) || !double.IsFinite(point.Scale)
                || !double.IsFinite(point.Offset) || mode == "Engineering" && point.Scale == 0)
            { error = "点位换算参数无效或不可逆。"; return false; }
            var engineering = mode == "Engineering" ? number : number * point.Scale + point.Offset;
            if (point.Minimum is { } minimum && engineering < minimum || point.Maximum is { } maximum && engineering > maximum)
            { error = "写入值超过物模型点位允许的范围。"; return false; }
            if (mode == "Engineering")
            {
                var raw = (number - point.Offset) / point.Scale;
                if (!double.IsFinite(raw)) { error = "换算后的设备值无效。"; return false; }
                var nearest = Math.Round(raw);
                value = JsonSerializer.SerializeToElement(Math.Abs(raw - nearest) <= 1e-9 * Math.Max(1, Math.Abs(raw)) ? nearest : raw);
            }
        }
        return true;
    }
}
