namespace IoTPlatform.BuildingBlocks.Drivers;

public static class DriverContractVersion
{
    public const string Current = "1.0.0";

    public static bool IsCompatible(string range)
    {
        var text = range.Trim();
        if (text is "*" or "1.x" or "1.*")
            return true;
        if (Version.TryParse(text, out var exact))
            return exact.Major == 1 && exact.Minor == 0;
        if (text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith(")", StringComparison.Ordinal))
        {
            var parts = text[1..^1].Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && Version.TryParse(parts[0], out var minimum) && Version.TryParse(parts[1], out var maximum))
            {
                var current = Version.Parse(Current);
                return current >= minimum && current < maximum;
            }
        }
        return false;
    }
}
