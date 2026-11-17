using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Rules;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class SceneClockTests
{
    [Fact]
    public void Daily_schedule_uses_the_selected_timezone()
    {
        var after = DateTimeOffset.Parse("2026-11-03T00:00:00Z");
        Assert.Equal(DateTimeOffset.Parse("2026-11-03T01:30:00Z"), SceneClock.Next(new("Daily", "Asia/Shanghai", "09:30"), after, after));
    }

    [Fact]
    public void Daylight_saving_skips_a_missing_wall_time_and_does_not_repeat_a_fallback_time()
    {
        var spring = DateTimeOffset.Parse("2026-03-08T06:00:00Z");
        Assert.Equal(DateTimeOffset.Parse("2026-03-09T06:30:00Z"), SceneClock.Next(new("Daily", "America/New_York", "02:30"), spring, spring));
        var fall = DateTimeOffset.Parse("2026-11-01T05:30:00Z");
        Assert.Equal(DateTimeOffset.Parse("2026-11-02T06:30:00Z"), SceneClock.Next(new("Daily", "America/New_York", "01:30"), fall, fall));
    }

    [Fact]
    public void Interval_keeps_its_anchor_after_a_restart_and_once_does_not_repeat()
    {
        var anchor = DateTimeOffset.Parse("2026-11-03T00:00:00Z");
        Assert.Equal(anchor.AddMinutes(15), SceneClock.Next(new("Interval", IntervalSeconds: 300), anchor.AddMinutes(12), anchor));
        Assert.Null(SceneClock.Next(new("Once", At: anchor), anchor, anchor));
        Assert.Throws<DomainRuleException>(() => SceneClock.Validate(new("Weekly", DaysOfWeek: [], LocalTime: "09:00")));
    }
}
