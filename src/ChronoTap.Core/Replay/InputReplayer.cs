using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.Core.Replay;

public readonly record struct ReplayProgress(
    int CurrentLoop,
    int TargetLoops,
    int CurrentStepIndex,
    int TotalSteps,
    bool IsPaused);

public sealed record ReplayResult(
    ExecutionOutcome Outcome,
    int CompletedLoops,
    bool HadUipiBlockedWarning,
    string Message);

public sealed class InputReplayer
{
    private sealed class FailSafeTriggeredException : Exception;

    private readonly record struct PressedKey(ushort VirtualKey, ushort ScanCode, bool IsExtended);

    private readonly IInputInjector _injector;
    private readonly IScreenMetricsProvider _screenMetrics;
    private readonly TimeProvider _timeProvider;
    private readonly Random _random;
    private readonly Lock _pauseLock = new();

    private TaskCompletionSource<bool>? _resumeSignal;
    private volatile bool _isPaused;
    private volatile bool _isRunning;

    public bool IsRunning => _isRunning;
    public bool IsPaused => _isPaused;

    public event Action<ReplayProgress>? ProgressChanged;

    public InputReplayer(
        IInputInjector injector,
        IScreenMetricsProvider screenMetrics,
        TimeProvider? timeProvider = null,
        Random? random = null)
    {
        _injector = injector;
        _screenMetrics = screenMetrics;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _random = random ?? Random.Shared;
    }

    public void Pause()
    {
        lock (_pauseLock)
        {
            if (!_isRunning || _isPaused)
            {
                return;
            }

            _isPaused = true;
            _resumeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource<bool>? signal;
        lock (_pauseLock)
        {
            if (!_isPaused)
            {
                return;
            }

            _isPaused = false;
            signal = _resumeSignal;
            _resumeSignal = null;
        }

        signal?.TrySetResult(true);
    }

    public async Task<ReplayResult> ReplayAsync(
        MacroScript script,
        ReplayOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);

        if (script.Steps.Count == 0)
        {
            return new ReplayResult(ExecutionOutcome.Completed, 0, false, "脚本为空，无需执行。");
        }

        var speed = options.GetEffectiveSpeed();
        var infinite = options.LoopCount <= 0;
        var targetLoops = infinite ? 0 : options.LoopCount;
        var completedLoops = 0;
        var hadUipiWarning = false;

        var pressedKeys = new HashSet<PressedKey>();
        var pressedButtons = new HashSet<MouseButtonKind>();
        var lastIntentionalCornerTarget = false;

        _isRunning = true;
        Resume();

        try
        {
            for (var loop = 1; infinite || loop <= targetLoops; loop++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (loop > 1 && options.LoopIntervalMs > 0)
                {
                    await DelayWithControlAsync(
                        options.LoopIntervalMs,
                        options,
                        () => lastIntentionalCornerTarget,
                        cancellationToken).ConfigureAwait(false);
                }

                var loopStartTimestamp = _timeProvider.GetTimestamp();
                double cumulativeTargetMs = 0;

                for (var stepIdx = 0; stepIdx < script.Steps.Count; stepIdx++)
                {
                    if (await WaitIfPausedAsync(loop, targetLoops, stepIdx, script.Steps.Count, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        loopStartTimestamp = _timeProvider.GetTimestamp();
                        cumulativeTargetMs = 0;
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    var step = script.Steps[stepIdx];
                    var stepDelayMs = ComputeStepDelayMs(step.DelayMs, speed, options);
                    cumulativeTargetMs += stepDelayMs;

                    var elapsedMs = _timeProvider.GetElapsedTime(loopStartTimestamp).TotalMilliseconds;
                    var waitMs = cumulativeTargetMs - elapsedMs;
                    if (waitMs > 0)
                    {
                        var pausedDuringWait = await DelayWithControlAsync(
                            waitMs,
                            options,
                            () => lastIntentionalCornerTarget,
                            cancellationToken).ConfigureAwait(false);

                        if (pausedDuringWait)
                        {
                            loopStartTimestamp = _timeProvider.GetTimestamp();
                            cumulativeTargetMs = 0;
                        }
                    }

                    CheckFailSafe(options, lastIntentionalCornerTarget);
                    cancellationToken.ThrowIfCancellationRequested();

                    ProgressChanged?.Invoke(new ReplayProgress(loop, targetLoops, stepIdx, script.Steps.Count, false));

                    var currentScreen = _screenMetrics.GetVirtualScreen();
                    var result = ExecuteStep(
                        step,
                        script.RecordedScreen,
                        currentScreen,
                        options,
                        pressedKeys,
                        pressedButtons,
                        out lastIntentionalCornerTarget);

                    if (!result.Succeeded && result.BlockedByUipi)
                    {
                        hadUipiWarning = true;
                    }
                }

                completedLoops = loop;
            }

            var okMsg = hadUipiWarning
                ? $"已完成 {completedLoops} 轮重放（警告：部分输入可能因目标窗口权限更高被 Windows UIPI 拦截）。"
                : $"已完成 {completedLoops} 轮重放。";

            return new ReplayResult(ExecutionOutcome.Completed, completedLoops, hadUipiWarning, okMsg);
        }
        catch (FailSafeTriggeredException)
        {
            return new ReplayResult(
                ExecutionOutcome.CancelledByFailSafe,
                completedLoops,
                hadUipiWarning,
                "检测到鼠标移至屏幕左上角 (0,0)，已触发 Fail-Safe 安全急停并释放所有按键。");
        }
        catch (OperationCanceledException)
        {
            return new ReplayResult(
                ExecutionOutcome.CancelledByUser,
                completedLoops,
                hadUipiWarning,
                $"已中止重放（已完成 {completedLoops} 轮），并自动释放全部按下状态。");
        }
        catch (Exception ex)
        {
            return new ReplayResult(
                ExecutionOutcome.Failed,
                completedLoops,
                hadUipiWarning,
                $"重放执行异常：{ex.Message}");
        }
        finally
        {
            ReleaseAllHeldInputs(pressedKeys, pressedButtons);
            _isRunning = false;
            Resume();
        }
    }

    private double ComputeStepDelayMs(int rawDelayMs, double speed, ReplayOptions options)
    {
        if (rawDelayMs <= 0)
        {
            return 0;
        }

        var scaled = rawDelayMs / speed;
        if (!options.EnableRandomDelayJitter || options.DelayJitterPercent <= 0)
        {
            return scaled;
        }

        var maxJitter = Math.Min(scaled * (options.DelayJitterPercent / 100.0), Math.Max(0, options.DelayJitterMaxMs));
        if (maxJitter <= 0)
        {
            return scaled;
        }

        var offset = (_random.NextDouble() * 2.0 - 1.0) * maxJitter;
        return Math.Max(0, scaled + offset);
    }

    private async Task<bool> WaitIfPausedAsync(
        int loop,
        int targetLoops,
        int stepIdx,
        int totalSteps,
        CancellationToken cancellationToken)
    {
        Task? waitTask;
        lock (_pauseLock)
        {
            waitTask = _isPaused ? _resumeSignal?.Task : null;
        }

        if (waitTask is null)
        {
            return false;
        }

        ProgressChanged?.Invoke(new ReplayProgress(loop, targetLoops, stepIdx, totalSteps, true));
        await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        ProgressChanged?.Invoke(new ReplayProgress(loop, targetLoops, stepIdx, totalSteps, false));
        return true;
    }

    private async Task<bool> DelayWithControlAsync(
        double totalMs,
        ReplayOptions options,
        Func<bool> isIntentionalCorner,
        CancellationToken cancellationToken)
    {
        if (totalMs <= 0)
        {
            return false;
        }

        double waitedMs = 0;
        var pausedAtLeastOnce = false;
        var segmentStart = _timeProvider.GetTimestamp();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckFailSafe(options, isIntentionalCorner());

            Task? pauseTask;
            lock (_pauseLock)
            {
                pauseTask = _isPaused ? _resumeSignal?.Task : null;
            }

            if (pauseTask is not null)
            {
                pausedAtLeastOnce = true;
                waitedMs += _timeProvider.GetElapsedTime(segmentStart).TotalMilliseconds;
                await pauseTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                segmentStart = _timeProvider.GetTimestamp();
                continue;
            }

            var elapsed = waitedMs + _timeProvider.GetElapsedTime(segmentStart).TotalMilliseconds;
            var remaining = totalMs - elapsed;
            if (remaining <= 0.5)
            {
                break;
            }

            var sliceMs = Math.Min(remaining, 15.0);
            await Task.Delay(TimeSpan.FromMilliseconds(sliceMs), _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        return pausedAtLeastOnce;
    }

    private void CheckFailSafe(ReplayOptions options, bool lastIntentionalCornerTarget)
    {
        if (!options.EnableCornerFailSafe || lastIntentionalCornerTarget)
        {
            return;
        }

        if (_injector.TryGetCursorPosition(out var cx, out var cy))
        {
            var screen = _screenMetrics.GetVirtualScreen();
            if (cx <= screen.Left + 1 && cy <= screen.Top + 1)
            {
                throw new FailSafeTriggeredException();
            }
        }
    }

    private InjectionResult ExecuteStep(
        MacroStep step,
        VirtualScreenRect recordedScreen,
        VirtualScreenRect currentScreen,
        ReplayOptions options,
        HashSet<PressedKey> pressedKeys,
        HashSet<MouseButtonKind> pressedButtons,
        out bool targetedCorner)
    {
        targetedCorner = false;

        switch (step.Action)
        {
            case MacroActionType.Wait:
                return InjectionResult.Ok;

            case MacroActionType.MouseMove:
            {
                var (x, y) = ResolvePoint(step, recordedScreen, currentScreen, options, applyJitter: options.EnableRandomPositionJitter);
                targetedCorner = IsNearTopLeftCorner(x, y, currentScreen);
                return _injector.SendMouseMove(x, y, currentScreen);
            }

            case MacroActionType.MouseDown:
            {
                var button = step.Button ?? MouseButtonKind.Left;
                int? x = null;
                int? y = null;
                if (step.X.HasValue && step.Y.HasValue)
                {
                    var pt = ResolvePoint(step, recordedScreen, currentScreen, options, applyJitter: options.EnableRandomPositionJitter);
                    x = pt.X;
                    y = pt.Y;
                    targetedCorner = IsNearTopLeftCorner(pt.X, pt.Y, currentScreen);
                }

                pressedButtons.Add(button);
                return _injector.SendMouseButton(button, isDown: true, x, y, currentScreen);
            }

            case MacroActionType.MouseUp:
            {
                var button = step.Button ?? MouseButtonKind.Left;
                int? x = null;
                int? y = null;
                if (step.X.HasValue && step.Y.HasValue)
                {
                    var pt = ResolvePoint(step, recordedScreen, currentScreen, options, applyJitter: false);
                    x = pt.X;
                    y = pt.Y;
                    targetedCorner = IsNearTopLeftCorner(pt.X, pt.Y, currentScreen);
                }

                pressedButtons.Remove(button);
                return _injector.SendMouseButton(button, isDown: false, x, y, currentScreen);
            }

            case MacroActionType.MouseWheel:
            case MacroActionType.MouseHWheel:
            {
                int? x = null;
                int? y = null;
                if (step.X.HasValue && step.Y.HasValue)
                {
                    var pt = ResolvePoint(step, recordedScreen, currentScreen, options, applyJitter: false);
                    x = pt.X;
                    y = pt.Y;
                    targetedCorner = IsNearTopLeftCorner(pt.X, pt.Y, currentScreen);
                }

                var delta = step.WheelDelta ?? 120;
                return _injector.SendMouseWheel(delta, horizontal: step.Action == MacroActionType.MouseHWheel, x, y, currentScreen);
            }

            case MacroActionType.KeyDown when step.VirtualKey.HasValue:
            {
                var vk = step.VirtualKey.Value;
                var scan = step.ScanCode ?? 0;
                var ext = step.IsExtendedKey;
                pressedKeys.Add(new PressedKey(vk, scan, ext));
                return _injector.SendKey(vk, scan, ext, isDown: true);
            }

            case MacroActionType.KeyUp when step.VirtualKey.HasValue:
            {
                var vk = step.VirtualKey.Value;
                var scan = step.ScanCode ?? 0;
                var ext = step.IsExtendedKey;
                pressedKeys.RemoveWhere(k => k.VirtualKey == vk);
                return _injector.SendKey(vk, scan, ext, isDown: false);
            }

            case MacroActionType.TextInput:
                return _injector.SendUnicodeText(step.Text ?? string.Empty);

            default:
                return InjectionResult.Ok;
        }
    }

    private (int X, int Y) ResolvePoint(
        MacroStep step,
        VirtualScreenRect recordedScreen,
        VirtualScreenRect currentScreen,
        ReplayOptions options,
        bool applyJitter)
    {
        var mapped = CoordinateMapper.MapCoordinate(
            step.X ?? 0,
            step.Y ?? 0,
            recordedScreen,
            currentScreen,
            options.CoordinateMode);

        if (applyJitter && options.PositionJitterPixels > 0)
        {
            return CoordinateMapper.ApplyJitter(mapped.X, mapped.Y, options.PositionJitterPixels, currentScreen, _random);
        }

        return mapped;
    }

    private static bool IsNearTopLeftCorner(int x, int y, VirtualScreenRect screen) =>
        x <= screen.Left + 2 && y <= screen.Top + 2;

    private void ReleaseAllHeldInputs(HashSet<PressedKey> pressedKeys, HashSet<MouseButtonKind> pressedButtons)
    {
        var screen = _screenMetrics.GetVirtualScreen();

        foreach (var button in pressedButtons.ToArray())
        {
            try
            {
                _injector.SendMouseButton(button, isDown: false, null, null, screen);
            }
            catch
            {
                // Best-effort safety cleanup
            }
        }

        pressedButtons.Clear();

        foreach (var key in pressedKeys.ToArray())
        {
            try
            {
                _injector.SendKey(key.VirtualKey, key.ScanCode, key.IsExtended, isDown: false);
            }
            catch
            {
                // Best-effort safety cleanup
            }
        }

        pressedKeys.Clear();
    }
}
