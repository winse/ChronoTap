namespace ChronoTap.Core.Models;

public sealed class ExecutionRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset FinishedAt { get; set; }
    public ExecutionSource Source { get; set; }
    public string? ScheduleTaskId { get; set; }
    public string? ScheduleTaskName { get; set; }
    public string ScriptId { get; set; } = string.Empty;
    public string ScriptName { get; set; } = string.Empty;
    public int CompletedLoops { get; set; }
    public int TargetLoops { get; set; }
    public ExecutionOutcome Outcome { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool HadUipiBlockedWarning { get; set; }
}
