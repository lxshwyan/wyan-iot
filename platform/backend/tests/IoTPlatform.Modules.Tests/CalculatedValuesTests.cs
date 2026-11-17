using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Telemetry;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class CalculatedValuesTests
{
    [Fact]
    public void Arithmetic_handles_real_values_and_rejects_invalid_division_and_nonfinite_results()
    {
        Assert.Equal(5, CalculatedValues.Evaluate("Average", [2, 8]));
        Assert.Equal(6, CalculatedValues.Evaluate("Difference", [8, 2]));
        Assert.Equal(32, CalculatedValues.Evaluate("Linear", [323], 0.1, -0.3), 8);
        Assert.Throws<DomainRuleException>(() => CalculatedValues.Evaluate("Ratio", [1, 0]));
        Assert.Throws<DomainRuleException>(() => CalculatedValues.Evaluate("Multiply", [double.MaxValue, double.MaxValue]));
        Assert.Throws<DomainRuleException>(() => CalculatedValues.Evaluate("Sum", []));
    }

    [Fact]
    public async Task Counter_aggregation_deduplicates_observed_time_and_reports_resets_and_coverage()
    {
        ITelemetryTimeSeriesStore store = new InMemoryTelemetryTimeSeriesStore();
        var now = DateTimeOffset.UtcNow; var tenant = Guid.NewGuid(); var device = Guid.NewGuid(); var profile = Guid.NewGuid();
        var values = new[] { 100d, 105, 2, 7 };
        var samples = values.Select((value, i) => new TelemetryPointSample("counter-" + i, tenant, device, null, profile, 1, "energy",
            JsonSerializer.SerializeToElement(value), now.AddMinutes(i), now.AddMinutes(i), null, TelemetryQuality.Good, DeviceMessageSource.Device, "counter", false)).ToArray();
        await store.WriteBatchAsync(samples);
        await store.WriteBatchAsync([samples[0] with { MessageId = "old-profile", ProfileId = Guid.NewGuid(), ObservedAt = now.AddSeconds(30), Value = JsonSerializer.SerializeToElement(999999) }]);
        var result = await store.CounterAsync(new(tenant, device, "energy", now.AddSeconds(-1), now.AddMinutes(5), 1, ProfileId: profile), true);
        Assert.Equal(12, result.Delta); Assert.Equal(1, result.Resets); Assert.Equal(4, result.Samples); Assert.Equal(now, result.FirstAt);
        var noReset = await store.CounterAsync(new(tenant, device, "energy", now.AddSeconds(-1), now.AddMinutes(5), 1, ProfileId: profile), false);
        Assert.Equal(10, noReset.Delta); Assert.Equal(1, noReset.Resets);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 16, 0, 0, TimeSpan.Zero), CalculatedValues.PeriodStart(new(2026, 11, 3, 1, 0, 0, TimeSpan.Zero), "Asia/Shanghai", false));
    }

    [Fact]
    public void Structured_diagnostics_redact_quoted_and_nested_secrets_without_leaking_spaces_or_escaped_values()
    {
        var value = DiagnosticSanitizer.FormatPayload(new { password = "private with spaces", nested = new { clientSecret = "a\\\"b c", community = new[] { "secret-a", "secret-b" } }, token = new { value = "nested-secret" }, host = "192.0.2.10" })!;
        Assert.DoesNotContain("private", value); Assert.DoesNotContain("secret-a", value); Assert.DoesNotContain("nested-secret", value);
        Assert.Contains("192.0.2.10", value); JsonDocument.Parse(value).Dispose();
    }
}
