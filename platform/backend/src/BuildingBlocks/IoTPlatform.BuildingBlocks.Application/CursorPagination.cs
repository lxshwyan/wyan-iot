using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.BuildingBlocks.Application;

public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);

public static class OffsetCursor
{
    public static int Decode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return 0;
        try
        {
            var value = JsonSerializer.Deserialize<CursorValue>(Encoding.UTF8.GetString(Convert.FromBase64String(cursor)));
            if (value is null || value.Offset < 0) throw new FormatException();
            return value.Offset;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            throw new DomainRuleException("pagination.cursor_invalid", "Cursor is invalid.");
        }
    }

    public static string Encode(int offset) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new CursorValue(offset))));
    private sealed record CursorValue(int Offset);
}
