using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public sealed record SchemaValidationIssue(string Path, string Code, string Message);

public static class ProfileSchemaValidator
{
    private const int MaximumDepth = 32;
    private const int MaximumIssues = 100;

    private static readonly HashSet<string> SupportedKeywords =
    [
        "$schema",
        "$id",
        "title",
        "description",
        "type",
        "required",
        "properties",
        "additionalProperties",
        "items",
        "enum",
        "const",
        "minimum",
        "maximum",
        "minLength",
        "maxLength",
        "minItems",
        "maxItems",
        "format",
        "default",
        "examples",
        "readOnly",
        "writeOnly",
    ];

    public static void ValidateSchema(string schemaJson)
    {
        using var schema = JsonDocument.Parse(schemaJson);
        ValidateSchemaNode(schema.RootElement, "$", depth: 0);
    }

    public static IReadOnlyList<SchemaValidationIssue> ValidateInstance(
        string schemaJson,
        string instanceJson)
    {
        using var schema = JsonDocument.Parse(schemaJson);
        using var instance = JsonDocument.Parse(instanceJson);
        ValidateSchemaNode(schema.RootElement, "$", depth: 0);
        var issues = new List<SchemaValidationIssue>();
        ValidateValue(schema.RootElement, instance.RootElement, "$", issues, depth: 0);
        return issues;
    }

    public static void EnsureValidInstance(string schemaJson, string instanceJson, string errorCode)
    {
        IReadOnlyList<SchemaValidationIssue> issues;
        try
        {
            issues = ValidateInstance(schemaJson, instanceJson);
        }
        catch (JsonException)
        {
            throw new DomainRuleException(errorCode, "配置或 Schema 不是有效 JSON。");
        }

        if (issues.Count > 0)
        {
            throw new DomainRuleException(
                errorCode,
                $"{issues[0].Path}: {issues[0].Message}");
        }
    }

    private static void ValidateSchemaNode(JsonElement schema, string path, int depth)
    {
        if (depth > MaximumDepth || schema.ValueKind != JsonValueKind.Object)
        {
            throw new DomainRuleException(
                "product.schema_invalid",
                $"{path}: Schema 必须是对象且嵌套不超过 {MaximumDepth} 层。");
        }

        foreach (var property in schema.EnumerateObject())
        {
            if (!SupportedKeywords.Contains(property.Name))
            {
                throw new DomainRuleException(
                    "product.schema_keyword_unsupported",
                    $"{path}: 当前 Profile 契约不支持 JSON Schema 关键字 {property.Name}。");
            }
        }

        if (schema.TryGetProperty("type", out var type))
        {
            if (type.ValueKind != JsonValueKind.String || !IsSupportedType(type.GetString()))
            {
                throw new DomainRuleException(
                    "product.schema_type_invalid",
                    $"{path}.type: 仅支持 object、array、string、integer、number、boolean 和 null。");
            }
        }

        if (schema.TryGetProperty("required", out var required)
            && (required.ValueKind != JsonValueKind.Array
                || required.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String)))
        {
            throw new DomainRuleException(
                "product.schema_required_invalid",
                $"{path}.required: 必须是字符串数组。");
        }

        if (schema.TryGetProperty("properties", out var properties))
        {
            if (properties.ValueKind != JsonValueKind.Object)
            {
                throw new DomainRuleException(
                    "product.schema_properties_invalid",
                    $"{path}.properties: 必须是对象。");
            }

            foreach (var property in properties.EnumerateObject())
            {
                ValidateSchemaNode(property.Value, $"{path}.properties.{property.Name}", depth + 1);
            }
        }

        if (schema.TryGetProperty("additionalProperties", out var additional)
            && additional.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            throw new DomainRuleException(
                "product.schema_additional_properties_invalid",
                $"{path}.additionalProperties: 当前仅支持布尔值。");
        }

        if (schema.TryGetProperty("items", out var items))
        {
            ValidateSchemaNode(items, $"{path}.items", depth + 1);
        }

        ValidateNumericKeyword(schema, "minimum", path);
        ValidateNumericKeyword(schema, "maximum", path);
        ValidateIntegerKeyword(schema, "minLength", path);
        ValidateIntegerKeyword(schema, "maxLength", path);
        ValidateIntegerKeyword(schema, "minItems", path);
        ValidateIntegerKeyword(schema, "maxItems", path);
    }

    private static void ValidateValue(
        JsonElement schema,
        JsonElement value,
        string path,
        List<SchemaValidationIssue> issues,
        int depth)
    {
        if (issues.Count >= MaximumIssues || depth > MaximumDepth)
        {
            return;
        }

        if (schema.TryGetProperty("type", out var type)
            && !MatchesType(type.GetString()!, value))
        {
            Add(issues, path, "schema.type", $"值必须是 {type.GetString()}。");
            return;
        }

        if (schema.TryGetProperty("enum", out var enumValues)
            && enumValues.ValueKind == JsonValueKind.Array
            && !enumValues.EnumerateArray().Any(candidate => JsonElement.DeepEquals(candidate, value)))
        {
            Add(issues, path, "schema.enum", "值不在允许的枚举范围内。");
        }

        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(constant, value))
        {
            Add(issues, path, "schema.const", "值与要求的常量不一致。");
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            ValidateObject(schema, value, path, issues, depth);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            ValidateArray(schema, value, path, issues, depth);
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            ValidateString(schema, value, path, issues);
        }
        else if (value.ValueKind == JsonValueKind.Number)
        {
            ValidateNumber(schema, value, path, issues);
        }
    }

    private static void ValidateObject(
        JsonElement schema,
        JsonElement value,
        string path,
        List<SchemaValidationIssue> issues,
        int depth)
    {
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var item in required.EnumerateArray())
            {
                var name = item.GetString()!;
                if (!value.TryGetProperty(name, out _))
                {
                    Add(issues, $"{path}.{name}", "schema.required", "缺少必填字段。");
                }
            }
        }

        schema.TryGetProperty("properties", out var properties);
        var disallowAdditional = schema.TryGetProperty("additionalProperties", out var additional)
            && additional.ValueKind == JsonValueKind.False;
        foreach (var property in value.EnumerateObject())
        {
            if (properties.ValueKind == JsonValueKind.Object
                && properties.TryGetProperty(property.Name, out var propertySchema))
            {
                ValidateValue(propertySchema, property.Value, $"{path}.{property.Name}", issues, depth + 1);
            }
            else if (disallowAdditional)
            {
                Add(
                    issues,
                    $"{path}.{property.Name}",
                    "schema.additional_property",
                    "不允许该额外字段。");
            }
        }
    }

    private static void ValidateArray(
        JsonElement schema,
        JsonElement value,
        string path,
        List<SchemaValidationIssue> issues,
        int depth)
    {
        var length = value.GetArrayLength();
        ValidateLength(schema, "minItems", length, path, issues, minimum: true);
        ValidateLength(schema, "maxItems", length, path, issues, minimum: false);
        if (!schema.TryGetProperty("items", out var itemSchema))
        {
            return;
        }

        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            ValidateValue(itemSchema, item, $"{path}[{index++}]", issues, depth + 1);
        }
    }

    private static void ValidateString(
        JsonElement schema,
        JsonElement value,
        string path,
        List<SchemaValidationIssue> issues)
    {
        var length = value.GetString()?.Length ?? 0;
        ValidateLength(schema, "minLength", length, path, issues, minimum: true);
        ValidateLength(schema, "maxLength", length, path, issues, minimum: false);
    }

    private static void ValidateNumber(
        JsonElement schema,
        JsonElement value,
        string path,
        List<SchemaValidationIssue> issues)
    {
        var number = value.GetDouble();
        if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDouble())
        {
            Add(issues, path, "schema.minimum", "数值小于允许的最小值。");
        }

        if (schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDouble())
        {
            Add(issues, path, "schema.maximum", "数值大于允许的最大值。");
        }
    }

    private static void ValidateLength(
        JsonElement schema,
        string keyword,
        int actual,
        string path,
        List<SchemaValidationIssue> issues,
        bool minimum)
    {
        if (!schema.TryGetProperty(keyword, out var expected))
        {
            return;
        }

        var limit = expected.GetInt32();
        if ((minimum && actual < limit) || (!minimum && actual > limit))
        {
            Add(issues, path, $"schema.{keyword}", $"长度不满足 {keyword}={limit}。 ");
        }
    }

    private static void ValidateNumericKeyword(JsonElement schema, string keyword, string path)
    {
        if (schema.TryGetProperty(keyword, out var value) && value.ValueKind != JsonValueKind.Number)
        {
            throw new DomainRuleException(
                "product.schema_numeric_keyword_invalid",
                $"{path}.{keyword}: 必须是数字。");
        }
    }

    private static void ValidateIntegerKeyword(JsonElement schema, string keyword, string path)
    {
        if (schema.TryGetProperty(keyword, out var value)
            && (!value.TryGetInt32(out var number) || number < 0))
        {
            throw new DomainRuleException(
                "product.schema_integer_keyword_invalid",
                $"{path}.{keyword}: 必须是非负整数。");
        }
    }

    private static bool IsSupportedType(string? value) =>
        value is "object" or "array" or "string" or "integer" or "number" or "boolean" or "null";

    private static bool MatchesType(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false,
    };

    private static void Add(
        List<SchemaValidationIssue> issues,
        string path,
        string code,
        string message)
    {
        if (issues.Count < MaximumIssues)
        {
            issues.Add(new SchemaValidationIssue(path, code, message));
        }
    }
}
