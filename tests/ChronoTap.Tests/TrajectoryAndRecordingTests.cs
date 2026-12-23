using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;
using ChronoTap.Core.Recording;

namespace ChronoTap.Tests;

public sealed class TrajectoryAndRecordingTests
{
    [Fact]
    public void CompressMoves_RemoveAllMoves_ConservesTotalDurationAndKeepsClicks()
    {
        var steps = new List<MacroStep>
        {
            new() { Action = MacroActionType.MouseMove, DelayMs = 10, X = 100, Y = 100 },
            new() { Action = MacroActionType.MouseMove, DelayMs = 15, X = 120, Y = 110 },
            new() { Action = MacroActionType.MouseDown, DelayMs = 25, X = 150, Y = 120, Button = MouseButtonKind.Left },
            new() { Action = MacroActionType.MouseMove, DelayMs = 30, X = 155, Y = 122 },
            new() { Action = MacroActionType.MouseUp, DelayMs = 20, X = 155, Y = 122, Button = MouseButtonKind.Left },
            new() { Action = MacroActionType.MouseMove, DelayMs = 40, X = 200, Y = 200 }
        };

        var originalTotal = steps.Sum(s => s.DelayMs);
        var compressed = TrajectoryOptimizer.CompressMoves(steps, removeAllMoves: true);

        Assert.Equal(originalTotal, compressed.Sum(s => s.DelayMs));
        Assert.DoesNotContain(compressed, s => s.Action == MacroActionType.MouseMove);
        Assert.Equal(3, compressed.Count); // MouseDown, MouseUp, trailing Wait
        Assert.Equal(50, compressed[0].DelayMs);
        Assert.Equal(50, compressed[1].DelayMs);
        Assert.Equal(MacroActionType.Wait, compressed[2].Action);
        Assert.Equal(40, compressed[2].DelayMs);
    }

    [Fact]
    public void CompressMoves_ThinningMode_ConservesDurationAndRetainsKeyPoints()
    {
        var steps = new List<MacroStep>
        {
            new() { Action = MacroActionType.MouseMove, DelayMs = 0, X = 100, Y = 100 },
            new() { Action = MacroActionType.MouseMove, DelayMs = 5, X = 101, Y = 100 },
            new() { Action = MacroActionType.MouseMove, DelayMs = 5, X = 102, Y = 101 },
            new() { Action = MacroActionType.MouseMove, DelayMs = 20, X = 130, Y = 140 },
            new() { Action = MacroActionType.MouseDown, DelayMs = 12, X = 130, Y = 140, Button = MouseButtonKind.Left }
        };

        var compressed = TrajectoryOptimizer.CompressMoves(steps, minIntervalMs: 16, minDistancePx: 5, removeAllMoves: false);

        Assert.Equal(steps.Sum(s => s.DelayMs), compressed.Sum(s => s.DelayMs));
        Assert.True(compressed.Count < steps.Count);
        Assert.Equal(MacroActionType.MouseDown, compressed[^1].Action);
    }

    [Fact]
    public void FindUnbalancedPresses_DetectsMissingKeyUpAndMouseUp()
    {
        var steps = new List<MacroStep>
        {
            new() { Action = MacroActionType.KeyDown, VirtualKey = 0xA2 },
            new() { Action = MacroActionType.MouseDown, Button = MouseButtonKind.Left },
            new() { Action = MacroActionType.KeyDown, VirtualKey = 0x43 },
            new() { Action = MacroActionType.KeyUp, VirtualKey = 0x43 }
        };

        var warnings = TrajectoryOptimizer.FindUnbalancedPresses(steps);

        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("Left Ctrl"));
        Assert.Contains(warnings, w => w.Contains("Left"));
    }

    [Fact]
    public async Task InputRecorder_FiltersControlHotkeysInjectedEventsAndTrailingSelfClick()
    {
        var hook = new FakeInputHookSource();
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));
        // 1000 ticks == 1 second -> 1 tick == 1 ms for simple math
        using var recorder = new InputRecorder(hook, screen, timestampFrequency: 1000);

        var settings = new RecordingSettings
        {
            Mode = RecordingMode.FullTrajectory,
            MouseSampleIntervalMs = 10,
            MouseMinDistancePx = 2,
            ExcludedHotkeys = [new HotkeyBinding(HotkeyModifiers.None, 0x78)], // F9
            ExcludeF12Key = true
        };

        recorder.Start(settings, startTimestampTicks: 1000);

        // Stray KeyUp within 150ms should be ignored
        hook.Emit(new RawInputEvent(1020, MacroActionType.KeyUp, 0, 0, null, 0, 0x41, 0, false, false, false, HotkeyModifiers.None));
        // Injected event should be ignored
        hook.Emit(new RawInputEvent(1050, MacroActionType.KeyDown, 0, 0, null, 0, 0x42, 0, false, true, false, HotkeyModifiers.None));
        // F9 control hotkey should be ignored
        hook.Emit(new RawInputEvent(1080, MacroActionType.KeyDown, 0, 0, null, 0, 0x78, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(1090, MacroActionType.KeyUp, 0, 0, null, 0, 0x78, 0, false, false, false, HotkeyModifiers.None));

        // Real user operations
        hook.Emit(new RawInputEvent(1200, MacroActionType.MouseDown, 300, 400, MouseButtonKind.Left, 0, 0, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(1260, MacroActionType.MouseUp, 300, 400, MouseButtonKind.Left, 0, 0, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(1400, MacroActionType.KeyDown, 0, 0, null, 0, 0x41, 0x1E, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(1450, MacroActionType.KeyUp, 0, 0, null, 0, 0x41, 0x1E, false, false, false, HotkeyModifiers.None));

        // Trailing moves + click on ChronoTap's own "Stop" button
        hook.Emit(new RawInputEvent(1600, MacroActionType.MouseMove, 900, 50, null, 0, 0, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(1700, MacroActionType.MouseDown, 920, 40, MouseButtonKind.Left, 0, 0, 0, false, false, true, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(1750, MacroActionType.MouseUp, 920, 40, MouseButtonKind.Left, 0, 0, 0, false, false, true, HotkeyModifiers.None));

        var script = await recorder.StopAsync(trimTrailingSelfClicks: true, scriptName: "测试录制");

        Assert.Equal("测试录制", script.Name);
        Assert.Equal(4, script.Steps.Count);
        Assert.Equal(0, script.Steps[0].DelayMs);
        Assert.Equal(MacroActionType.MouseDown, script.Steps[0].Action);
        Assert.Equal(MacroActionType.MouseUp, script.Steps[1].Action);
        Assert.Equal(MacroActionType.KeyDown, script.Steps[2].Action);
        Assert.Equal(MacroActionType.KeyUp, script.Steps[3].Action);
        Assert.Equal((ushort)0x41, script.Steps[2].VirtualKey);
    }

    [Fact]
    public async Task InputRecorder_ClicksAndKeysOnlyMode_SkipsMouseMoves()
    {
        var hook = new FakeInputHookSource();
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));
        using var recorder = new InputRecorder(hook, screen, timestampFrequency: 1000);

        recorder.Start(new RecordingSettings { Mode = RecordingMode.ClicksAndKeysOnly }, startTimestampTicks: 0);

        hook.Emit(new RawInputEvent(100, MacroActionType.MouseMove, 100, 100, null, 0, 0, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(200, MacroActionType.MouseMove, 200, 200, null, 0, 0, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(300, MacroActionType.MouseDown, 250, 250, MouseButtonKind.Right, 0, 0, 0, false, false, false, HotkeyModifiers.None));
        hook.Emit(new RawInputEvent(350, MacroActionType.MouseUp, 250, 250, MouseButtonKind.Right, 0, 0, 0, false, false, false, HotkeyModifiers.None));

        var script = await recorder.StopAsync(trimTrailingSelfClicks: false);

        Assert.Equal(2, script.Steps.Count);
        Assert.DoesNotContain(script.Steps, s => s.Action == MacroActionType.MouseMove);
    }
}
