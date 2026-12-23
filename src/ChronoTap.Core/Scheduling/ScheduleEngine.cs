using ChronoTap.Core.Models;

namespace ChronoTap.Core.Scheduling;

public sealed record DueScheduleTrigger(ScheduleTask Task, DateTimeOffset ScheduledTime, bool WasMisfireGraceRun);

public sealed class ScheduleEngine
{
    private static readonly TimeSpan OnTimeTolerance = TimeSpan.FromSeconds(15);
    private readonly TimeProvider _timeProvider;

    public ScheduleEngine(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public DateTimeOffset GetNowLocal() => _timeProvider.GetLocalNow();

    public DateTimeOffset? ComputeNextRunAt(ScheduleTask task, DateTimeOffset nowLocal)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!task.IsEnabled)
        {
            return null;
        }

        if (task.MaxTriggerCount.HasValue && task.CompletedTriggerCount >= task.MaxTriggerCount.Value)
        {
            return null;
        }

        return task.TriggerType switch
        {
            ScheduleTriggerType.OneTime => ComputeOneTime(task, nowLocal),
            ScheduleTriggerType.Countdown => ComputeCountdown(task, nowLocal),
            ScheduleTriggerType.Daily => ComputeDaily(task, nowLocal),
            ScheduleTriggerType.Weekly => ComputeWeekly(task, nowLocal),
            ScheduleTriggerType.Interval => ComputeInterval(task, nowLocal),
            _ => null
        };
    }

    public void PrepareTaskForSave(ScheduleTask task, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? GetNowLocal();
        if (task.TriggerType == ScheduleTriggerType.Countdown && task.IsEnabled)
        {
            var duration = task.CountdownDuration < TimeSpan.FromSeconds(1)
                ? TimeSpan.FromSeconds(1)
                : task.CountdownDuration;
            task.CountdownDuration = duration;
            if (!task.CountdownTargetUtc.HasValue || task.CountdownTargetUtc.Value <= now.ToUniversalTime())
            {
                task.CountdownTargetUtc = now.ToUniversalTime() + duration;
            }
        }

        task.NextRunAt = ComputeNextRunAt(task, now);
    }

    public void RecalculateAll(IList<ScheduleTask> tasks, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? GetNowLocal();

        foreach (var task in tasks)
        {
            if (!task.IsEnabled)
            {
                task.NextRunAt = null;
                continue;
            }

            if (task.NextRunAt.HasValue && task.NextRunAt.Value < now - OnTimeTolerance)
            {
                // Handle missed window during sleep/shutdown cleanly
                var lateness = now - task.NextRunAt.Value;
                var grace = TimeSpan.FromMinutes(Math.Max(1, task.MisfireGraceMinutes));

                if (task.MisfirePolicy == MisfirePolicy.FireIfWithinGraceWindow && lateness <= grace)
                {
                    // Keep NextRunAt so the immediate next tick triggers the grace run
                    continue;
                }

                if (task.TriggerType is ScheduleTriggerType.OneTime or ScheduleTriggerType.Countdown)
                {
                    task.IsEnabled = false;
                    task.NextRunAt = null;
                    task.LastStatusMessage = "已错过预定时间，按错峰策略跳过";
                    continue;
                }

                task.NextRunAt = ComputeNextRunAt(task, now);
                task.LastStatusMessage = "休眠或重启期间错过触发，已推算下次执行时间";
            }
            else if (!task.NextRunAt.HasValue)
            {
                task.NextRunAt = ComputeNextRunAt(task, now);
            }
        }
    }

    public List<DueScheduleTrigger> EvaluateDueTasks(IList<ScheduleTask> tasks, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? GetNowLocal();
        var due = new List<DueScheduleTrigger>();

        foreach (var task in tasks)
        {
            if (!task.IsEnabled)
            {
                task.NextRunAt = null;
                continue;
            }

            if (task.MaxTriggerCount.HasValue && task.CompletedTriggerCount >= task.MaxTriggerCount.Value)
            {
                task.IsEnabled = false;
                task.NextRunAt = null;
                continue;
            }

            if (!task.NextRunAt.HasValue)
            {
                task.NextRunAt = ComputeNextRunAt(task, now);
                if (!task.NextRunAt.HasValue)
                {
                    task.IsEnabled = false;
                }

                continue;
            }

            var scheduled = task.NextRunAt.Value;
            if (scheduled > now)
            {
                continue;
            }

            var lateness = now - scheduled;
            var isMisfire = lateness > OnTimeTolerance;

            if (isMisfire)
            {
                var grace = TimeSpan.FromMinutes(Math.Max(1, task.MisfireGraceMinutes));
                if (task.MisfirePolicy != MisfirePolicy.FireIfWithinGraceWindow || lateness > grace)
                {
                    AdvanceAfterSkip(task, now);
                    continue;
                }
            }

            // Trigger is due!
            task.CompletedTriggerCount++;
            task.LastRunAt = now;

            if (task.TriggerType is ScheduleTriggerType.OneTime or ScheduleTriggerType.Countdown)
            {
                task.IsEnabled = false;
                task.NextRunAt = null;
            }
            else if (task.MaxTriggerCount.HasValue && task.CompletedTriggerCount >= task.MaxTriggerCount.Value)
            {
                task.IsEnabled = false;
                task.NextRunAt = null;
            }
            else
            {
                // Advance strictly beyond 'now' so it never double-fires on the same second
                task.NextRunAt = ComputeNextRunAt(task, now.AddMilliseconds(1));
            }

            due.Add(new DueScheduleTrigger(task, scheduled, isMisfire));
        }

        return due;
    }

    private void AdvanceAfterSkip(ScheduleTask task, DateTimeOffset now)
    {
        if (task.TriggerType is ScheduleTriggerType.OneTime or ScheduleTriggerType.Countdown)
        {
            task.IsEnabled = false;
            task.NextRunAt = null;
            task.LastStatusMessage = "已错过执行时间，按策略跳过";
        }
        else
        {
            task.NextRunAt = ComputeNextRunAt(task, now.AddMilliseconds(1));
            task.LastStatusMessage = "错过预定时间，已跳过并顺延至下次";
        }
    }

    private static DateTimeOffset? ComputeOneTime(ScheduleTask task, DateTimeOffset nowLocal)
    {
        if (!task.OneTimeRunAt.HasValue)
        {
            return null;
        }

        var target = task.OneTimeRunAt.Value;
        if (target >= nowLocal)
        {
            return target;
        }

        if (task.MisfirePolicy == MisfirePolicy.FireIfWithinGraceWindow &&
            task.LastRunAt is null &&
            nowLocal - target <= TimeSpan.FromMinutes(Math.Max(1, task.MisfireGraceMinutes)))
        {
            return target;
        }

        return null;
    }

    private static DateTimeOffset? ComputeCountdown(ScheduleTask task, DateTimeOffset nowLocal)
    {
        if (!task.CountdownTargetUtc.HasValue)
        {
            var duration = task.CountdownDuration < TimeSpan.FromSeconds(1)
                ? TimeSpan.FromSeconds(1)
                : task.CountdownDuration;
            task.CountdownTargetUtc = nowLocal.ToUniversalTime() + duration;
        }

        var targetLocal = task.CountdownTargetUtc.Value.ToOffset(nowLocal.Offset);
        if (targetLocal >= nowLocal)
        {
            return targetLocal;
        }

        if (task.MisfirePolicy == MisfirePolicy.FireIfWithinGraceWindow &&
            task.LastRunAt is null &&
            nowLocal - targetLocal <= TimeSpan.FromMinutes(Math.Max(1, task.MisfireGraceMinutes)))
        {
            return targetLocal;
        }

        return null;
    }

    private DateTimeOffset ComputeDaily(ScheduleTask task, DateTimeOffset nowLocal)
    {
        var todayCandidate = BuildLocalDateTimeOffset(nowLocal.Date, task.TimeOfDay);
        if (todayCandidate > nowLocal)
        {
            return todayCandidate;
        }

        return BuildLocalDateTimeOffset(nowLocal.Date.AddDays(1), task.TimeOfDay);
    }

    private DateTimeOffset? ComputeWeekly(ScheduleTask task, DateTimeOffset nowLocal)
    {
        if (task.DaysOfWeek is null || task.DaysOfWeek.Count == 0)
        {
            return null;
        }

        var allowed = task.DaysOfWeek.ToHashSet();
        for (var offsetDays = 0; offsetDays <= 7; offsetDays++)
        {
            var date = nowLocal.Date.AddDays(offsetDays);
            if (!allowed.Contains(date.DayOfWeek))
            {
                continue;
            }

            var candidate = BuildLocalDateTimeOffset(date, task.TimeOfDay);
            if (candidate > nowLocal)
            {
                return candidate;
            }
        }

        return null;
    }

    private DateTimeOffset ComputeInterval(ScheduleTask task, DateTimeOffset nowLocal)
    {
        var interval = task.Interval < TimeSpan.FromSeconds(1)
            ? TimeSpan.FromSeconds(1)
            : task.Interval;

        DateTimeOffset candidate;
        if (task.LastRunAt.HasValue)
        {
            candidate = task.LastRunAt.Value.ToOffset(nowLocal.Offset) + interval;
            if (candidate <= nowLocal)
            {
                var missedSteps = (long)Math.Floor((nowLocal - candidate).Ticks / (double)interval.Ticks) + 1;
                candidate = candidate.AddTicks(missedSteps * interval.Ticks);
            }
        }
        else if (task.NextRunAt.HasValue && task.NextRunAt.Value > nowLocal)
        {
            candidate = task.NextRunAt.Value;
        }
        else
        {
            candidate = nowLocal + interval;
        }

        if (task.ActiveWindowStart.HasValue && task.ActiveWindowEnd.HasValue)
        {
            candidate = AdjustToActiveWindow(candidate, task.ActiveWindowStart.Value, task.ActiveWindowEnd.Value);
        }

        return candidate;
    }

    private DateTimeOffset AdjustToActiveWindow(DateTimeOffset candidate, TimeSpan start, TimeSpan end)
    {
        if (start == end)
        {
            return candidate;
        }

        var tod = candidate.TimeOfDay;
        if (start < end)
        {
            // Daytime window, e.g. 09:00 .. 18:00
            if (tod >= start && tod <= end)
            {
                return candidate;
            }

            if (tod < start)
            {
                return BuildLocalDateTimeOffset(candidate.Date, start);
            }

            return BuildLocalDateTimeOffset(candidate.Date.AddDays(1), start);
        }

        // Overnight window, e.g. 22:00 .. 06:00
        if (tod >= start || tod <= end)
        {
            return candidate;
        }

        return BuildLocalDateTimeOffset(candidate.Date, start);
    }

    private DateTimeOffset BuildLocalDateTimeOffset(DateTime date, TimeSpan timeOfDay)
    {
        var clampedTod = timeOfDay < TimeSpan.Zero
            ? TimeSpan.Zero
            : (timeOfDay >= TimeSpan.FromDays(1) ? TimeSpan.FromSeconds(86399) : timeOfDay);

        var unspecified = DateTime.SpecifyKind(date.Date + clampedTod, DateTimeKind.Unspecified);
        var tz = _timeProvider.LocalTimeZone;
        if (tz.IsInvalidTime(unspecified))
        {
            unspecified = unspecified.AddHours(1);
        }

        var offset = tz.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset);
    }
}
