using System.Diagnostics;
using ChronoTap.Core.Coordination;
using ChronoTap.Core.Models;
using ChronoTap.Core.Replay;
using ChronoTap.Core.Storage;

namespace ChronoTap.Tests;

public sealed class ReplayerAndCoordinatorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ChronoTapCoord_{Guid.NewGuid():N}");

    [Fact]
    public async Task InputReplayer_EmergencyCancel_RespondsFastAndReleasesAllHeldKeysAndButtons()
    {
        var injector = new FakeInputInjector();
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));
        var replayer = new InputReplayer(injector, screen);

        var script = new MacroScript
        {
            Name = "按住组合键长等待",
            Steps =
            [
                new MacroStep { DelayMs = 0, Action = MacroActionType.KeyDown, VirtualKey = 0xA2 }, // Left Ctrl
                new MacroStep { DelayMs = 0, Action = MacroActionType.KeyDown, VirtualKey = 0xA0 }, // Left Shift
                new MacroStep { DelayMs = 0, Action = MacroActionType.MouseDown, X = 400, Y = 400, Button = MouseButtonKind.Left },
                new MacroStep { DelayMs = 5000, Action = MacroActionType.Wait },
                new MacroStep { DelayMs = 0, Action = MacroActionType.MouseUp, X = 400, Y = 400, Button = MouseButtonKind.Left },
                new MacroStep { DelayMs = 0, Action = MacroActionType.KeyUp, VirtualKey = 0xA0 },
                new MacroStep { DelayMs = 0, Action = MacroActionType.KeyUp, VirtualKey = 0xA2 }
            ]
        };

        using var cts = new CancellationTokenSource();
        var replayTask = replayer.ReplayAsync(script, new ReplayOptions { EnableCornerFailSafe = false }, cts.Token);

        await Task.Delay(60);
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        var result = await replayTask;
        sw.Stop();

        Assert.Equal(ExecutionOutcome.CancelledByUser, result.Outcome);
        Assert.True(sw.ElapsedMilliseconds < 150, $"Emergency cancel took {sw.ElapsedMilliseconds}ms");

        // Verify ALL held inputs received synthetic release events in finally!
        Assert.Contains(injector.Actions, a => a.Kind == "MouseButton" && a.Button == MouseButtonKind.Left && a.IsDown == false);
        Assert.Contains(injector.Actions, a => a.Kind == "Key" && a.VirtualKey == 0xA2 && a.IsDown == false);
        Assert.Contains(injector.Actions, a => a.Kind == "Key" && a.VirtualKey == 0xA0 && a.IsDown == false);
    }

    [Fact]
    public async Task InputReplayer_CornerFailSafe_TriggersImmediatelyAndReleasesHeldKeys()
    {
        var injector = new FakeInputInjector { CursorX = 500, CursorY = 500 };
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));
        var replayer = new InputReplayer(injector, screen);

        var script = new MacroScript
        {
            Steps =
            [
                new MacroStep { DelayMs = 0, Action = MacroActionType.KeyDown, VirtualKey = 0xA4 }, // Alt
                new MacroStep { DelayMs = 2000, Action = MacroActionType.Wait },
                new MacroStep { DelayMs = 0, Action = MacroActionType.KeyUp, VirtualKey = 0xA4 }
            ]
        };

        var replayTask = replayer.ReplayAsync(script, new ReplayOptions { EnableCornerFailSafe = true }, CancellationToken.None);
        await Task.Delay(50);

        // Slam mouse to top-left corner (0, 0)
        injector.CursorX = 0;
        injector.CursorY = 0;

        var result = await replayTask;

        Assert.Equal(ExecutionOutcome.CancelledByFailSafe, result.Outcome);
        Assert.Contains(injector.Actions, a => a.Kind == "Key" && a.VirtualKey == 0xA4 && a.IsDown == false);
    }

    [Fact]
    public async Task InputReplayer_UipiBlockedWarning_IsPropagatedInResult()
    {
        var injector = new FakeInputInjector { SimulateUipiBlock = true };
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));
        var replayer = new InputReplayer(injector, screen);

        var script = new MacroScript
        {
            Steps = [new MacroStep { DelayMs = 0, Action = MacroActionType.TextInput, Text = "Hi" }]
        };

        var result = await replayer.ReplayAsync(script, new ReplayOptions { EnableCornerFailSafe = false }, CancellationToken.None);

        Assert.Equal(ExecutionOutcome.Completed, result.Outcome);
        Assert.True(result.HadUipiBlockedWarning);
    }

    [Fact]
    public async Task Coordinator_LockedDesktop_SkipsScheduleAndLogsReason()
    {
        var paths = new DataPathResolver(_tempDir);
        var repo = new JsonScriptRepository(paths);
        var store = new JsonStateStore(paths);
        var env = new FakeSystemEnvironment { IsLocked = true };
        var hook = new FakeInputHookSource();
        var injector = new FakeInputInjector();
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));

        var script = new MacroScript
        {
            Name = "锁屏测试脚本",
            Steps = [new MacroStep { DelayMs = 0, Action = MacroActionType.Wait }]
        };
        repo.Save(script);

        using var coordinator = new AutomationCoordinator(hook, injector, screen, env, repo, store);
        var task = new ScheduleTask { Name = "定时任务A", ScriptId = script.Id };
        coordinator.AddOrUpdateSchedule(task);

        var started = await coordinator.StartReplayAsync(script, new ReplayOptions(), ExecutionSource.Schedule, task);

        Assert.False(started);
        var history = coordinator.GetExecutionHistory();
        Assert.Single(history);
        Assert.Equal(ExecutionOutcome.SkippedLockedDesktop, history[0].Outcome);
        Assert.Empty(injector.Actions);
    }

    [Fact]
    public async Task Coordinator_ConflictPolicyQueue_RunsSecondScheduleAfterFirstFinishesAndReleasesPreventSleep()
    {
        var paths = new DataPathResolver(_tempDir);
        var repo = new JsonScriptRepository(paths);
        var store = new JsonStateStore(paths);
        var env = new FakeSystemEnvironment();
        var hook = new FakeInputHookSource();
        var injector = new FakeInputInjector();
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));

        var script1 = new MacroScript
        {
            Name = "脚本一",
            Steps =
            [
                new MacroStep { DelayMs = 120, Action = MacroActionType.TextInput, Text = "FIRST" }
            ]
        };
        var script2 = new MacroScript
        {
            Name = "脚本二",
            Steps =
            [
                new MacroStep { DelayMs = 10, Action = MacroActionType.TextInput, Text = "SECOND" }
            ]
        };
        repo.Save(script1);
        repo.Save(script2);

        using var coordinator = new AutomationCoordinator(hook, injector, screen, env, repo, store);
        var settings = coordinator.Settings;
        settings.ScheduleConflictPolicy = ConflictPolicy.Queue;
        coordinator.UpdateSettings(settings);

        var t1 = new ScheduleTask { Name = "任务1", ScriptId = script1.Id };
        var t2 = new ScheduleTask { Name = "任务2", ScriptId = script2.Id };
        coordinator.AddOrUpdateSchedule(t1);
        coordinator.AddOrUpdateSchedule(t2);

        var doneCount = 0;
        var allDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.ExecutionLogged += _ =>
        {
            if (Interlocked.Increment(ref doneCount) == 2)
            {
                allDone.TrySetResult(true);
            }
        };

        var opts = new ReplayOptions { EnableCornerFailSafe = false, PreventSleepDuringReplay = true };
        Assert.True(await coordinator.StartReplayAsync(script1, opts, ExecutionSource.Schedule, t1));
        Assert.True(await coordinator.StartReplayAsync(script2, opts, ExecutionSource.Schedule, t2));

        await allDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var textActions = injector.Actions.Where(a => a.Kind == "Text").Select(a => a.Text).ToList();
        Assert.Equal(["FIRST", "SECOND"], textActions);
        Assert.Equal(0, env.ActivePreventSleepCount);
        Assert.Equal(2, env.TotalPreventSleepAcquires);
        Assert.Equal(AutomationState.Idle, coordinator.State);
    }

    [Fact]
    public async Task Coordinator_ScheduleWhileRecording_SkipsWithoutInterruptingRecording()
    {
        var paths = new DataPathResolver(_tempDir);
        var repo = new JsonScriptRepository(paths);
        var store = new JsonStateStore(paths);
        var env = new FakeSystemEnvironment();
        var hook = new FakeInputHookSource();
        var injector = new FakeInputInjector();
        var screen = new FakeScreenMetricsProvider(new VirtualScreenRect(0, 0, 1920, 1080));

        var script = new MacroScript
        {
            Name = "背景任务",
            Steps = [new MacroStep { DelayMs = 0, Action = MacroActionType.Wait }]
        };
        repo.Save(script);

        using var coordinator = new AutomationCoordinator(hook, injector, screen, env, repo, store);
        Assert.True(await coordinator.StartRecordingAsync(RecordingMode.FullTrajectory, countdownSecondsOverride: 0));
        Assert.Equal(AutomationState.Recording, coordinator.State);

        var schedTask = new ScheduleTask { Name = "定时冲突测试", ScriptId = script.Id };
        coordinator.AddOrUpdateSchedule(schedTask);

        var started = await coordinator.StartReplayAsync(script, new ReplayOptions(), ExecutionSource.Schedule, schedTask);
        Assert.False(started);
        Assert.Equal(AutomationState.Recording, coordinator.State);

        var history = coordinator.GetExecutionHistory();
        Assert.Single(history);
        Assert.Equal(ExecutionOutcome.SkippedBusy, history[0].Outcome);

        await coordinator.StopRecordingAsync(trimTrailingSelfClicks: false);
        Assert.Equal(AutomationState.Idle, coordinator.State);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
