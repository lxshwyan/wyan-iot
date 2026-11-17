using System.Text.Json;
using IoTPlatform.Modules.Products;

namespace IoTPlatform.Adapters.PostgreSql;

internal static class ProfileDefinitionSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(IReadOnlyList<T> values) =>
        JsonSerializer.Serialize(values, Options);

    public static IReadOnlyList<T> Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T[]>(json, Options) ?? [];
}
