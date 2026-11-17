using System.Globalization;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public sealed record AliyunTslTranslation(
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string WidgetHints);

public static class AliyunTslTranslator
{
    private const int MaximumDocumentBytes = 1024 * 1024;
    private const int MaximumCapabilities = 2_000;

    public static AliyunTslTranslation Import(JsonElement document)
    {
        EnsureRoot(document);
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var properties = new List<PointDefinition>();
        var events = new List<EventDefinition>();
        var functions = new List<FunctionDefinition>();

        foreach (var item in GetArray(document, "properties"))
        {
            var original = RequiredString(item, "identifier", "product.tsl_identifier_required");
            var identifier = NormalizeIdentifier(original, identifiers);
            if (!string.Equals(original, identifier, StringComparison.Ordinal)) aliases[identifier] = original;
            var type = ReadDataType(item);
            var access = ReadAccessMode(GetOptionalString(item, "accessMode"));
            var definition = PointDefinition.Create(
                identifier,
                GetOptionalString(item, "name") ?? original,
                MapCapabilityType(type.Name),
                access,
                type.Unit,
                type.Precision,
                minimum: type.Minimum,
                maximum: type.Maximum,
                enumMap: type.EnumMap,
                samplingMode: access.HasFlag(PointAccessMode.Read) ? SamplingMode.Push : SamplingMode.None,
                qualityPolicy: "accept",
                sensitivity: DataSensitivity.Internal);
            properties.Add(definition);
        }

        foreach (var item in GetArray(document, "events"))
        {
            var original = RequiredString(item, "identifier", "product.tsl_identifier_required");
            if (string.Equals(original, "post", StringComparison.OrdinalIgnoreCase)) continue;
            var identifier = NormalizeIdentifier(original, identifiers);
            if (!string.Equals(original, identifier, StringComparison.Ordinal)) aliases[identifier] = original;
            events.Add(EventDefinition.Create(
                identifier,
                GetOptionalString(item, "name") ?? original,
                BuildObjectSchema(GetArray(item, "outputData")),
                DataSensitivity.Internal));
        }

        foreach (var item in GetArray(document, "services"))
        {
            var original = RequiredString(item, "identifier", "product.tsl_identifier_required");
            if (original is "set" or "get" || original.Equals("property.set", StringComparison.OrdinalIgnoreCase)) continue;
            var identifier = NormalizeIdentifier(original, identifiers);
            if (!string.Equals(original, identifier, StringComparison.Ordinal)) aliases[identifier] = original;
            functions.Add(FunctionDefinition.Create(
                identifier,
                GetOptionalString(item, "name") ?? original,
                BuildObjectSchema(GetArray(item, "inputData")),
                CommandRiskLevel.Medium,
                "device",
                30_000,
                OfflineCommandPolicy.Reject,
                idempotent: false,
                retryable: false,
                CommandSuccessCriterion.DeviceAcknowledged));
        }

        if (properties.Count + functions.Count + events.Count > MaximumCapabilities)
            throw new DomainRuleException("product.tsl_too_many_capabilities", $"TSL 能力总数不能超过 {MaximumCapabilities}。");

        var widgetHints = JsonSerializer.Serialize(new
        {
            interoperability = new
            {
                aliyunTsl = new
                {
                    imported = true,
                    identifierMap = aliases,
                    profile = document.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object
                        ? profile.Clone()
                        : (JsonElement?)null
                }
            }
        });
        return new AliyunTslTranslation(properties, functions, events, widgetHints);
    }

    public static JsonElement Export(ProductProfile profile)
    {
        var properties = profile.Properties.Select(point => new Dictionary<string, object?>
        {
            ["identifier"] = point.PointId,
            ["name"] = point.Name,
            ["accessMode"] = point.AccessMode switch
            {
                PointAccessMode.Read => "readOnly",
                PointAccessMode.Write => "writeOnly",
                _ => "readWrite"
            },
            ["required"] = false,
            ["dataType"] = ExportDataType(point)
        }).ToArray();
        var events = profile.Events.Select(item => new Dictionary<string, object?>
        {
            ["identifier"] = item.EventType,
            ["name"] = item.Name,
            ["type"] = "info",
            ["required"] = false,
            ["method"] = $"thing.event.{item.EventType}.post",
            ["outputData"] = ExportSchemaParameters(item.PayloadSchema)
        }).ToArray();
        var services = profile.Functions.Select(item => new Dictionary<string, object?>
        {
            ["identifier"] = item.FunctionId,
            ["name"] = item.Name,
            ["required"] = false,
            ["callType"] = "async",
            ["method"] = $"thing.service.{item.FunctionId}",
            ["inputData"] = ExportSchemaParameters(item.InputSchema),
            ["outputData"] = Array.Empty<object>()
        }).ToArray();
        return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["schema"] = "https://iotx-tsl.oss-ap-southeast-1.aliyuncs.com/schema.json",
            ["profile"] = new Dictionary<string, object?>
            {
                ["version"] = "1.0",
                ["productKey"] = profile.ProfileKey.ToString("N")
            },
            ["properties"] = properties,
            ["events"] = events,
            ["services"] = services
        });
    }

    private static void EnsureRoot(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object)
            throw new DomainRuleException("product.tsl_invalid", "TSL 根节点必须是 JSON 对象。");
        if (Encoding.UTF8.GetByteCount(document.GetRawText()) > MaximumDocumentBytes)
            throw new DomainRuleException("product.tsl_too_large", "TSL 文档不能超过 1 MiB。");
    }

    private static IReadOnlyList<JsonElement> GetArray(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return [];
        if (value.ValueKind != JsonValueKind.Array)
            throw new DomainRuleException("product.tsl_invalid", $"TSL 字段 {name} 必须是数组。");
        return value.EnumerateArray().Select(item => item.Clone()).ToArray();
    }

    private static string RequiredString(JsonElement parent, string name, string code) =>
        GetOptionalString(parent, name) ?? throw new DomainRuleException(code, $"TSL 字段 {name} 不能为空。");

    private static string? GetOptionalString(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object) return null;
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string NormalizeIdentifier(string original, HashSet<string> identifiers)
    {
        var builder = new StringBuilder(Math.Min(original.Length + 2, 128));
        foreach (var character in original.Trim().ToLowerInvariant())
        {
            if (builder.Length >= 128) break;
            builder.Append(char.IsLower(character) || char.IsDigit(character) || character is '.' or '_' or '-' ? character : '_');
        }
        if (builder.Length == 0 || !char.IsLower(builder[0])) builder.Insert(0, "p_");
        var candidate = builder.ToString();
        if (identifiers.Add(candidate)) return candidate;
        for (var index = 2; index <= 9_999; index++)
        {
            var suffix = $"_{index}";
            var unique = candidate[..Math.Min(candidate.Length, 128 - suffix.Length)] + suffix;
            if (identifiers.Add(unique)) return unique;
        }
        throw new DomainRuleException("product.tsl_identifier_collision", $"TSL 标识 {original} 无法转换为唯一平台标识。");
    }

    private static PointAccessMode ReadAccessMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "r" or "readonly" or "read" => PointAccessMode.Read,
        "w" or "writeonly" or "write" => PointAccessMode.Write,
        "rw" or "readwrite" or null => PointAccessMode.ReadWrite,
        _ => throw new DomainRuleException("product.tsl_access_mode_invalid", $"不支持的 TSL accessMode: {value}。")
    };

    private static CapabilityDataType MapCapabilityType(string value) => value.ToLowerInvariant() switch
    {
        "bool" or "boolean" => CapabilityDataType.Boolean,
        "int" or "integer" or "long" => CapabilityDataType.Integer,
        "float" or "double" or "value" => CapabilityDataType.Decimal,
        "enum" => CapabilityDataType.Enumeration,
        "date" or "timestamp" => CapabilityDataType.Timestamp,
        "struct" or "object" or "array" => CapabilityDataType.Object,
        "text" or "string" => CapabilityDataType.String,
        _ => throw new DomainRuleException("product.tsl_data_type_unsupported", $"不支持的 TSL 数据类型: {value}。")
    };

    private static TslDataType ReadDataType(JsonElement item)
    {
        if (!item.TryGetProperty("dataType", out var dataType))
            throw new DomainRuleException("product.tsl_data_type_required", "TSL 能力缺少 dataType。");
        string name;
        JsonElement specs = default;
        IReadOnlyList<JsonElement> specsList = [];
        if (dataType.ValueKind == JsonValueKind.Object)
        {
            name = RequiredString(dataType, "type", "product.tsl_data_type_required");
            if (dataType.TryGetProperty("specs", out var nestedSpecs)) specs = nestedSpecs;
        }
        else
        {
            name = dataType.ValueKind == JsonValueKind.String ? dataType.GetString()! : dataType.ToString();
            if (item.TryGetProperty("dataSpecs", out var flatSpecs)) specs = flatSpecs;
            specsList = GetArray(item, "dataSpecsList");
        }
        var minimum = ReadDouble(specs, "min");
        var maximum = ReadDouble(specs, "max");
        var step = ReadDouble(specs, "step");
        var enumMap = ReadEnumMap(specs, specsList);
        return new TslDataType(name, GetOptionalString(specs, "unit"), Precision(step), minimum, maximum, enumMap);
    }

    private static IReadOnlyDictionary<string, string>? ReadEnumMap(JsonElement specs, IReadOnlyList<JsonElement> specsList)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (specs.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in specs.EnumerateObject())
            {
                if (item.Name is "min" or "max" or "step" or "unit" or "unitName" or "length" or "size" or "item") continue;
                if (item.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    result[item.Name] = item.Value.ToString();
            }
        }
        foreach (var item in specsList)
        {
            var value = GetOptionalString(item, "value");
            var name = GetOptionalString(item, "name");
            if (value is not null && name is not null) result[value] = name;
        }
        return result.Count == 0 ? null : result;
    }

    private static double? ReadDouble(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static int? Precision(double? step)
    {
        if (step is null) return null;
        var text = step.Value.ToString("0.############", CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? 0 : text.Length - dot - 1;
    }

    private static string BuildObjectSchema(IReadOnlyList<JsonElement> parameters)
    {
        var properties = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        var required = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            var original = RequiredString(parameter, "identifier", "product.tsl_identifier_required");
            var identifier = NormalizeIdentifier(original, used);
            properties[identifier] = BuildJsonSchema(ReadDataType(parameter));
            if (parameter.TryGetProperty("required", out var requiredValue) && requiredValue.ValueKind == JsonValueKind.True)
                required.Add(identifier);
        }
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = properties,
            ["required"] = required
        });
    }

    private static Dictionary<string, object?> BuildJsonSchema(TslDataType type)
    {
        var result = new Dictionary<string, object?>
        {
            ["type"] = MapCapabilityType(type.Name) switch
            {
                CapabilityDataType.Boolean => "boolean",
                CapabilityDataType.Integer => "integer",
                CapabilityDataType.Decimal => "number",
                CapabilityDataType.Timestamp => "string",
                CapabilityDataType.Object => "object",
                _ => "string"
            }
        };
        if (type.Minimum is not null) result["minimum"] = type.Minimum;
        if (type.Maximum is not null) result["maximum"] = type.Maximum;
        if (type.EnumMap is not null) result["enum"] = type.EnumMap.Keys.ToArray();
        return result;
    }

    private static Dictionary<string, object?> ExportDataType(PointDefinition point)
    {
        var type = point.DataType switch
        {
            CapabilityDataType.Boolean => "bool",
            CapabilityDataType.Integer => "int",
            CapabilityDataType.Decimal => "double",
            CapabilityDataType.Enumeration => "enum",
            CapabilityDataType.Timestamp => "date",
            CapabilityDataType.Object => "struct",
            _ => "text"
        };
        var specs = new Dictionary<string, object?>();
        if (point.Minimum is not null) specs["min"] = point.Minimum.Value.ToString(CultureInfo.InvariantCulture);
        if (point.Maximum is not null) specs["max"] = point.Maximum.Value.ToString(CultureInfo.InvariantCulture);
        if (point.Precision is not null) specs["step"] = Math.Pow(10, -point.Precision.Value).ToString(CultureInfo.InvariantCulture);
        if (point.Unit is not null) specs["unit"] = point.Unit;
        if (point.EnumMap is not null)
            foreach (var pair in point.EnumMap) specs[pair.Key] = pair.Value;
        return new Dictionary<string, object?> { ["type"] = type, ["specs"] = specs };
    }

    private static object[] ExportSchemaParameters(string schema)
    {
        using var document = JsonDocument.Parse(schema);
        if (!document.RootElement.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return [];
        var required = document.RootElement.TryGetProperty("required", out var requiredNode) && requiredNode.ValueKind == JsonValueKind.Array
            ? requiredNode.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
        return properties.EnumerateObject().Select(property => (object)new Dictionary<string, object?>
        {
            ["identifier"] = property.Name,
            ["name"] = property.Value.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString() : property.Name,
            ["required"] = required.Contains(property.Name),
            ["dataType"] = ExportSchemaDataType(property.Value)
        }).ToArray();
    }

    private static Dictionary<string, object?> ExportSchemaDataType(JsonElement schema)
    {
        var jsonType = GetOptionalString(schema, "type") ?? "string";
        var tslType = jsonType switch { "boolean" => "bool", "integer" => "int", "number" => "double", "object" => "struct", "array" => "array", _ => "text" };
        var specs = new Dictionary<string, object?>();
        if (schema.TryGetProperty("minimum", out var minimum)) specs["min"] = minimum.ToString();
        if (schema.TryGetProperty("maximum", out var maximum)) specs["max"] = maximum.ToString();
        if (schema.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array)
        {
            tslType = "enum";
            var index = 0;
            foreach (var value in values.EnumerateArray()) specs[(index++).ToString(CultureInfo.InvariantCulture)] = value.ToString();
        }
        return new Dictionary<string, object?> { ["type"] = tslType, ["specs"] = specs };
    }

    private sealed record TslDataType(
        string Name,
        string? Unit,
        int? Precision,
        double? Minimum,
        double? Maximum,
        IReadOnlyDictionary<string, string>? EnumMap);
}
