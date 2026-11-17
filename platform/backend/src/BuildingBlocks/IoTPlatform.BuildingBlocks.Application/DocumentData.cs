using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Application;

public static class DocumentData
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static JsonElement Write<T>(T value) => JsonSerializer.SerializeToElement(value, Options);
    public static T Read<T>(this PlatformDocument value) => value.Data.Deserialize<T>(Options) ?? throw new InvalidOperationException("Stored document cannot be read.");
    public static Guid StableId(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
}
