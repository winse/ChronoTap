using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.Core.Recording;

public static class TrajectoryOptimizer
{
    public static List<MacroStep> CompressMoves(
        IReadOnlyList<MacroStep> steps,
        int minIntervalMs = 16,
        int minDistancePx = 2,
        bool removeAllMoves = false)
    {
        if (steps.Count == 0)
        {
            return [];
        }

        minIntervalMs = Math.Max(0, minIntervalMs);
        minDistancePx = Math.Max(0, minDistancePx);

        var result = new List<MacroStep>(steps.Count);
        var accumulatedDelay = 0;
        var elapsedSinceLastKeptMove = 0;
        int? lastKeptMoveX = null;
        int? lastKeptMoveY = null;

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var delay = Math.Max(0, step.DelayMs);

            if (step.Action == MacroActionType.MouseMove)
            {
                if (removeAllMoves)
                {
                    accumulatedDelay += delay;
                    continue;
                }

                elapsedSinceLastKeptMove += delay;
                var isLastStep = i == steps.Count - 1;
                var nextIsNonMove = !isLastStep && steps[i + 1].Action != MacroActionType.MouseMove;

                var movedEnough = !lastKeptMoveX.HasValue || !lastKeptMoveY.HasValue ||
                                  DistanceSquared(step.X ?? 0, step.Y ?? 0, lastKeptMoveX.Value, lastKeptMoveY.Value) >=
                                  (long)minDistancePx * minDistancePx;

                var intervalReached = !lastKeptMoveX.HasValue || elapsedSinceLastKeptMove >= minIntervalMs;

                if (isLastStep || nextIsNonMove || (movedEnough && intervalReached))
                {
                    var clone = step.Clone();
                    clone.DelayMs = delay + accumulatedDelay;
                    result.Add(clone);

                    accumulatedDelay = 0;
                    elapsedSinceLastKeptMove = 0;
                    lastKeptMoveX = step.X;
                    lastKeptMoveY = step.Y;
                }
                else
                {
                    accumulatedDelay += delay;
                }

                continue;
            }

            var retained = step.Clone();
            retained.DelayMs = delay + accumulatedDelay;
            result.Add(retained);

            accumulatedDelay = 0;
            elapsedSinceLastKeptMove = 0;
            if (step.X.HasValue && step.Y.HasValue)
            {
                lastKeptMoveX = step.X;
                lastKeptMoveY = step.Y;
            }
        }

        if (accumulatedDelay > 0)
        {
            result.Add(new MacroStep
            {
                Action = MacroActionType.Wait,
                DelayMs = accumulatedDelay,
                Note = "轨迹精简保留尾部等待"
            });
        }

        return result;
    }

    public static List<MacroStep> MergeConsecutiveWaits(IReadOnlyList<MacroStep> steps)
    {
        if (steps.Count == 0)
        {
            return [];
        }

        var result = new List<MacroStep>(steps.Count);
        foreach (var step in steps)
        {
            if (step.Action == MacroActionType.Wait && result.Count > 0 && result[^1].Action == MacroActionType.Wait)
            {
                result[^1].DelayMs += Math.Max(0, step.DelayMs);
            }
            else
            {
                var clone = step.Clone();
                clone.DelayMs = Math.Max(0, clone.DelayMs);
                result.Add(clone);
            }
        }

        return result;
    }

    public static List<MacroStep> ScaleDelays(IReadOnlyList<MacroStep> steps, double factor)
    {
        factor = Math.Clamp(factor, 0.05, 20.0);
        return steps.Select(step =>
        {
            var clone = step.Clone();
            clone.DelayMs = Math.Max(0, (int)Math.Round(step.DelayMs * factor));
            return clone;
        }).ToList();
    }

    public static List<string> FindUnbalancedPresses(IReadOnlyList<MacroStep> steps)
    {
        var keyCounts = new Dictionary<ushort, int>();
        var buttonCounts = new Dictionary<MouseButtonKind, int>();
        var warnings = new List<string>();

        foreach (var step in steps)
        {
            switch (step.Action)
            {
                case MacroActionType.KeyDown when step.VirtualKey.HasValue:
                    keyCounts[step.VirtualKey.Value] = keyCounts.GetValueOrDefault(step.VirtualKey.Value) + 1;
                    break;
                case MacroActionType.KeyUp when step.VirtualKey.HasValue:
                    var vk = step.VirtualKey.Value;
                    var currentKey = keyCounts.GetValueOrDefault(vk);
                    if (currentKey > 0)
                    {
                        keyCounts[vk] = currentKey - 1;
                    }
                    break;
                case MacroActionType.MouseDown when step.Button.HasValue:
                    buttonCounts[step.Button.Value] = buttonCounts.GetValueOrDefault(step.Button.Value) + 1;
                    break;
                case MacroActionType.MouseUp when step.Button.HasValue:
                    var btn = step.Button.Value;
                    var currentBtn = buttonCounts.GetValueOrDefault(btn);
                    if (currentBtn > 0)
                    {
                        buttonCounts[btn] = currentBtn - 1;
                    }
                    break;
            }
        }

        foreach (var (vk, count) in keyCounts.Where(kv => kv.Value > 0))
        {
            warnings.Add($"按键 {KeyNameResolver.GetKeyName(vk)} 存在 {count} 次未配对的按下(KeyDown)，建议补齐抬起(KeyUp)。");
        }

        foreach (var (btn, count) in buttonCounts.Where(kv => kv.Value > 0))
        {
            warnings.Add($"鼠标 {btn} 存在 {count} 次未配对的按下(MouseDown)，建议补齐抬起(MouseUp)。");
        }

        return warnings;
    }

    private static long DistanceSquared(int x1, int y1, int x2, int y2)
    {
        long dx = x1 - x2;
        long dy = y1 - y2;
        return dx * dx + dy * dy;
    }
}
