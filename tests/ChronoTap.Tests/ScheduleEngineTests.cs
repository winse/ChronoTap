using ChronoTap.Core.Models;
using ChronoTap.Core.Scheduling;

namespace ChronoTap.Tests;

public sealed class ScheduleEngineTests
{
    private static readonly TimeSpan Plus8 = TimeSpan.FromHours(8);

    [Fact]
    public void OneTimeTrigger_FiresOnceAndDisablesSelf()
    {
        var start = new DateTimeOffset(2026, 12, 23, 10, 0, 0, Plus8);
        var clock = new ControllableTimeProvider(start);
        var engine = new ScheduleEngine(clock);

        var task = new ScheduleTask
        {
            Name = "单次任务",
            TriggerType = ScheduleTriggerType.OneTime,
            OneTimeRunAt = start.AddMinutes(5)
        };
        engine.PrepareTaskForSave(task);

        Assert.Equal(start.AddMinutes(5), task.NextRunAt);
        Assert.Empty(engine.EvaluateDueTasks([task]));

        clock.Advance(TimeSpan.FromMinutes(5));
        var due = engine.EvaluateDueTasks([task]);

        Assert.Single(due);
        Assert.False(task.IsEnabled);
        Assert.Null(task.NextRunAt);
        Assert.Equal(1, task.CompletedTriggerCount);
    }

    [Fact]
    public void CountdownTrigger_PersistedTargetSurvivesRestart()
    {
        var start = new DateTimeOffset(2026, 12, 23, 10, 0, 0, Plus8);
        var clock = new ControllableTimeProvider(start);
        var engine = new ScheduleEngine(clock);

        var task = new ScheduleTask
        {
            Name = "10分钟倒计时",
            TriggerType = ScheduleTriggerType.Countdown,
            CountdownDuration = TimeSpan.FromMinutes(10)
        };
        engine.PrepareTaskForSave(task);
        Assert.NotNull(task.CountdownTargetUtc);

        // Simulate app restart 4 minutes later
        clock.Advance(TimeSpan.FromMinutes(4));
        var restartedEngine = new ScheduleEngine(clock);
        restartedEngine.RecalculateAll([task]);

        Assert.Equal(start.AddMinutes(10), task.NextRunAt);
        Assert.Empty(restartedEngine.EvaluateDueTasks([task]));

        clock.Advance(TimeSpan.FromMinutes(6));
        var due = restartedEngine.EvaluateDueTasks([task]);
        Assert.Single(due);
        Assert.False(task.IsEnabled);
    }

    [Fact]
    public void DailyTrigger_AdvancesToTomorrowWhenTimePassed()
    {
        var morning = new DateTimeOffset(2026, 12, 23, 8, 30, 0, Plus8);
        var clock = new ControllableTimeProvider(morning);
        var engine = new ScheduleEngine(clock);

        var task = new ScheduleTask
        {
            TriggerType = ScheduleTriggerType.Daily,
            TimeOfDay = new TimeSpan(9, 0, 0)
        };
        engine.PrepareTaskForSave(task);

        Assert.Equal(new DateTimeOffset(2026, 12, 23, 9, 0, 0, Plus8), task.NextRunAt);

        clock.SetLocal(new DateTimeOffset(2026, 12, 23, 9, 0, 2, Plus8));
        var due = engine.EvaluateDueTasks([task]);

        Assert.Single(due);
        Assert.True(task.IsEnabled);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 9, 0, 0, Plus8), task.NextRunAt);
    }

    [Fact]
    public void WeeklyTrigger_WrapsAcrossWeekBoundaryCorrectly()
    {
        // 2026-12-25 is Friday
        var fridayAfternoon = new DateTimeOffset(2026, 12, 25, 18, 0, 0, Plus8);
        var clock = new ControllableTimeProvider(fridayAfternoon);
        var engine = new ScheduleEngine(clock);

        var task = new ScheduleTask
        {
            TriggerType = ScheduleTriggerType.Weekly,
            TimeOfDay = new TimeSpan(9, 30, 0),
            DaysOfWeek = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday]
        };
        engine.PrepareTaskForSave(task);

        // Next matching day is Monday 2026-12-28 09:30:00
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 30, 0, Plus8), task.NextRunAt);
    }

    [Fact]
    public void IntervalTrigger_RespectsActiveWindowAndMaxTriggerCount()
    {
        var start = new DateTimeOffset(2026, 12, 23, 17, 50, 0, Plus8);
        var clock = new ControllableTimeProvider(start);
        var engine = new ScheduleEngine(clock);

        var task = new ScheduleTask
        {
            TriggerType = ScheduleTriggerType.Interval,
            Interval = TimeSpan.FromMinutes(30),
            ActiveWindowStart = new TimeSpan(9, 0, 0),
            ActiveWindowEnd = new TimeSpan(18, 0, 0),
            MaxTriggerCount = 1
        };
        engine.PrepareTaskForSave(task);

        // 17:50 + 30m = 18:20 (outside 09:00-18:00), should snap to tomorrow 09:00
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 9, 0, 0, Plus8), task.NextRunAt);

        clock.SetLocal(new DateTimeOffset(2026, 12, 24, 9, 0, 1, Plus8));
        var due = engine.EvaluateDueTasks([task]);
        Assert.Single(due);
        Assert.False(task.IsEnabled); // MaxTriggerCount reached
    }

    [Fact]
    public void MisfirePolicy_DistinguishesSkipAndAdvanceVsGraceWindow()
    {
        var scheduled = new DateTimeOffset(2026, 12, 23, 9, 0, 0, Plus8);
        var clock = new ControllableTimeProvider(scheduled.AddMinutes(-10));
        var engine = new ScheduleEngine(clock);

        var skipTask = new ScheduleTask
        {
            Name = "跳过错过",
            TriggerType = ScheduleTriggerType.Daily,
            TimeOfDay = new TimeSpan(9, 0, 0),
            MisfirePolicy = MisfirePolicy.SkipAndAdvance
        };
        var graceTask = new ScheduleTask
        {
            Name = "宽限补跑",
            TriggerType = ScheduleTriggerType.Daily,
            TimeOfDay = new TimeSpan(9, 0, 0),
            MisfirePolicy = MisfirePolicy.FireIfWithinGraceWindow,
            MisfireGraceMinutes = 10
        };

        engine.PrepareTaskForSave(skipTask);
        engine.PrepareTaskForSave(graceTask);

        // Simulate waking up 4 minutes late (09:04)
        clock.SetLocal(scheduled.AddMinutes(4));
        var due = engine.EvaluateDueTasks([skipTask, graceTask]);

        Assert.Single(due);
        Assert.Equal("宽限补跑", due[0].Task.Name);
        Assert.True(due[0].WasMisfireGraceRun);
        Assert.Equal(scheduled.AddDays(1), skipTask.NextRunAt);
        Assert.Equal(scheduled.AddDays(1), graceTask.NextRunAt);
    }
}
