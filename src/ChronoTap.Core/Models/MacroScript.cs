using System.Text.Json.Serialization;

namespace ChronoTap.Core.Models;

public sealed class MacroScript
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "未命名脚本";
    public string Description { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public RecordingMode RecordingMode { get; set; } = RecordingMode.FullTrajectory;
    public VirtualScreenRect RecordedScreen { get; set; } = new(0, 0, 1920, 1080);
    public List<MacroStep> Steps { get; set; } = [];

    [JsonIgnore]
    public int StepCount => Steps.Count;

    [JsonIgnore]
    public long TotalDurationMs
    {
        get
        {
            long total = 0;
            foreach (var step in Steps)
            {
                if (step.DelayMs > 0)
                {
                    total += step.DelayMs;
                }
            }

            return total;
        }
    }

    public MacroScript Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Id = Id,
        Name = Name,
        Description = Description,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        RecordingMode = RecordingMode,
        RecordedScreen = RecordedScreen,
        Steps = Steps.Select(s => s.Clone()).ToList()
    };
}
