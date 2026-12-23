namespace ChronoTap.Core.Models;

public sealed class ScheduleTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新建定时任务";
    public string ScriptId { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public ScheduleTriggerType TriggerType { get; set; } = ScheduleTriggerType.OneTime;

    /// <summary>
    /// Used by OneTime trigger (local/offset timestamp).
    /// </summary>
    public DateTimeOffset? OneTimeRunAt { get; set; }

    /// <summary>
    /// Used by Countdown trigger.
    /// </summary>
    public TimeSpan CountdownDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Persisted UTC target for Countdown so countdown survives app restart.
    /// </summary>
    public DateTimeOffset? CountdownTargetUtc { get; set; }

    /// <summary>
    /// Used by Daily and Weekly triggers (local wall-clock time of day).
    /// </summary>
    public TimeSpan TimeOfDay { get; set; } = new(9, 0, 0);

    /// <summary>
    /// Used by Weekly trigger.
    /// </summary>
    public List<DayOfWeek> DaysOfWeek { get; set; } =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday
    ];

    /// <summary>
    /// Used by Interval trigger.
    /// </summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(30);
    public TimeSpan? ActiveWindowStart { get; set; }
    public TimeSpan? ActiveWindowEnd { get; set; }
    public int? MaxTriggerCount { get; set; }
    public int CompletedTriggerCount { get; set; }

    public MisfirePolicy MisfirePolicy { get; set; } = MisfirePolicy.SkipAndAdvance;
    public int MisfireGraceMinutes { get; set; } = 5;

    public ReplayOptions ReplayOptions { get; set; } = new();

    public DateTimeOffset? NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public string LastStatusMessage { get; set; } = "尚未执行";

    public ScheduleTask Clone() => new()
    {
        Id = Id,
        Name = Name,
        ScriptId = ScriptId,
        IsEnabled = IsEnabled,
        TriggerType = TriggerType,
        OneTimeRunAt = OneTimeRunAt,
        CountdownDuration = CountdownDuration,
        CountdownTargetUtc = CountdownTargetUtc,
        TimeOfDay = TimeOfDay,
        DaysOfWeek = [.. DaysOfWeek],
        Interval = Interval,
        ActiveWindowStart = ActiveWindowStart,
        ActiveWindowEnd = ActiveWindowEnd,
        MaxTriggerCount = MaxTriggerCount,
        CompletedTriggerCount = CompletedTriggerCount,
        MisfirePolicy = MisfirePolicy,
        MisfireGraceMinutes = MisfireGraceMinutes,
        ReplayOptions = ReplayOptions.Clone(),
        NextRunAt = NextRunAt,
        LastRunAt = LastRunAt,
        LastStatusMessage = LastStatusMessage
    };
}
