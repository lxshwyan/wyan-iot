using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Telemetry;

public sealed record CalculationInput(Guid DeviceId, Guid ProfileId, string PointId);
public sealed record CalculationDefinition(Guid Id, Guid TenantId, Guid DeviceId, Guid ProfileId, string PointId,
    string Operation, IReadOnlyList<CalculationInput> Inputs, int MaximumAgeSeconds, int IntervalSeconds,
    double Factor, double Offset, string TimeZone, bool ResetToZero, long Version, string ActorSubjectId, bool Enabled = true);
public sealed record CounterAggregation(double? Delta, int Samples, int Resets, int InvalidSamples,
    DateTimeOffset? FirstAt, DateTimeOffset? LastAt);

public static class CalculatedValues
{
    public static readonly IReadOnlySet<string> Operations = new HashSet<string>(StringComparer.Ordinal)
        { "Sum", "Average", "Minimum", "Maximum", "Difference", "Multiply", "Ratio", "Linear", "CounterDay", "CounterMonth" };
    public static double Evaluate(string operation, IReadOnlyList<double> values, double factor = 1, double offset = 0)
    {
        if (values.Count is < 1 or > 8 || values.Any(value => !double.IsFinite(value))) throw Invalid("计算输入必须是有效数值。");
        if ((operation is "Difference" or "Ratio") && values.Count != 2 || operation == "Linear" && values.Count != 1) throw Invalid("当前计算方式的输入数量不正确。");
        var result = operation switch
        {
            "Sum" => values.Sum(),
            "Average" => values.Average(),
            "Minimum" => values.Min(),
            "Maximum" => values.Max(),
            "Difference" => values[0] - values[1],
            "Multiply" => values.Aggregate(1d, (a, b) => a * b),
            "Ratio" when values[1] != 0 => values[0] / values[1],
            "Linear" => values[0],
            "Ratio" => throw Invalid("除数为零，当前无法计算。"),
            _ => throw Invalid("计算方式无效。"),
        };
        result = result * factor + offset;
        return double.IsFinite(result) ? result : throw Invalid("计算结果超出数值范围。");
    }
    public static DateTimeOffset PeriodStart(DateTimeOffset now, string zoneId, bool month)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); var date = TimeZoneInfo.ConvertTime(now, zone);
        var local = new DateTime(date.Year, date.Month, month ? 1 : date.Day, 0, 0, 0, DateTimeKind.Unspecified);
        // Choose the first valid local instant for jurisdictions that change offset at midnight.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
    public static async ValueTask<CounterAggregation> CounterAsync(ITelemetryTimeSeriesStore store, TelemetryHistoryQuery query, bool resetToZero, CancellationToken ct)
    {
        var points = new List<TelemetryPointSample>(); string? cursor = null;
        do
        {
            var page = await store.QueryAsync(query with { Limit = 5000, Cursor = cursor }, ct); points.AddRange(page.Items.Where(p => query.ProfileId is null || p.ProfileId == query.ProfileId));
            if (points.Count > 200_000) throw new DomainRuleException("calculation.counter_sample_limit", "当前存储适配器的累计统计超过采样上限，请缩短统计范围。");
            cursor = page.HasMore ? page.NextCursor : null;
            if (page.HasMore && cursor is null) throw Invalid("历史采样分页未返回有效游标。");
        } while (cursor is not null);
        var ordered = points.GroupBy(p => p.ObservedAt).Select(g => g.OrderBy(p => p.ReceivedAt).ThenBy(p => p.MessageId, StringComparer.Ordinal).Last()).OrderBy(p => p.ObservedAt).ToArray();
        double? previous = null; double delta = 0; var count = 0; var invalid = 0; var resets = 0;
        foreach (var point in ordered)
        {
            if (point.Quality != BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Good || point.Value.ValueKind != System.Text.Json.JsonValueKind.Number
                || !point.Value.TryGetDouble(out var number) || !double.IsFinite(number)) { invalid++; previous = null; continue; }
            count++;
            if (previous is { } before)
            {
                if (number >= before) delta += number - before;
                else { resets++; if (resetToZero) delta += Math.Max(0, number); }
            }
            previous = number;
        }
        return new(count < 2 ? null : delta, count, resets, invalid, ordered.FirstOrDefault()?.ObservedAt, ordered.LastOrDefault()?.ObservedAt);
    }
    private static DomainRuleException Invalid(string message) => new("calculation.input_invalid", message);
}
