namespace ChronoTap.Core.Models;

public sealed class ReplayOptions
{
    /// <summary>
    /// 0 means infinite loop; >= 1 means exact number of iterations.
    /// </summary>
    public int LoopCount { get; set; } = 1;

    /// <summary>
    /// Delay in milliseconds between loop iterations.
    /// </summary>
    public int LoopIntervalMs { get; set; } = 300;

    /// <summary>
    /// Playback speed multiplier, clamped to [0.5, 5.0].
    /// </summary>
    public double SpeedMultiplier { get; set; } = 1.0;

    public bool EnableRandomDelayJitter { get; set; }
    public double DelayJitterPercent { get; set; } = 10.0;
    public int DelayJitterMaxMs { get; set; } = 80;

    public bool EnableRandomPositionJitter { get; set; }
    public int PositionJitterPixels { get; set; } = 3;

    public CoordinateMode CoordinateMode { get; set; } = CoordinateMode.AbsolutePixel;

    /// <summary>
    /// Stop replay immediately if cursor is moved to top-left corner (0,0).
    /// </summary>
    public bool EnableCornerFailSafe { get; set; } = true;

    public bool PreventSleepDuringReplay { get; set; } = true;

    public ReplayOptions Clone() => new()
    {
        LoopCount = LoopCount,
        LoopIntervalMs = LoopIntervalMs,
        SpeedMultiplier = SpeedMultiplier,
        EnableRandomDelayJitter = EnableRandomDelayJitter,
        DelayJitterPercent = DelayJitterPercent,
        DelayJitterMaxMs = DelayJitterMaxMs,
        EnableRandomPositionJitter = EnableRandomPositionJitter,
        PositionJitterPixels = PositionJitterPixels,
        CoordinateMode = CoordinateMode,
        EnableCornerFailSafe = EnableCornerFailSafe,
        PreventSleepDuringReplay = PreventSleepDuringReplay
    };

    public double GetEffectiveSpeed() => Math.Clamp(SpeedMultiplier, 0.5, 5.0);
}
