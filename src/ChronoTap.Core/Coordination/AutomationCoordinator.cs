using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;
using ChronoTap.Core.Recording;
using ChronoTap.Core.Replay;
using ChronoTap.Core.Scheduling;
using ChronoTap.Core.Storage;

namespace ChronoTap.Core.Coordination;

public sealed record NotificationEvent(string Title, string Message, bool IsWarning = false);

public sealed class AutomationCoordinator : IDisposable
{
    private sealed record QueuedScheduleRun(string ScriptId, ReplayOptions Options, string ScheduleTaskId, string ScheduleTaskName);

    private readonly IInputHookSource _hookSource;
    private readonly IInputInjector _injector;
    private readonly IScreenMetricsProvider _screenMetrics;
    private readonly ISystemEnvironment _systemEnv;
    private readonly JsonScriptRepository _scriptRepo;
    private readonly JsonStateStore _stateStore;
    private readonly TimeProvider _timeProvider;
    private readonly InputRecorder _recorder;
    private readonly InputReplayer _replayer;
    private readonly ScheduleEngine _scheduleEngine;

    private readonly Lock _stateLock = new();
    private readonly Queue<QueuedScheduleRun> _pendingQueue = new();
    private readonly List<ScheduleTask> _schedules;
    private AppSettings _settings;

    private AutomationState _state = AutomationState.Idle;
    private CancellationTokenSource? _activeRunCts;
    private Task? _activeReplayTask;
    private bool _preemptingCurrentReplay;
    private bool _runEmergencyWatchActive;
    private CancellationTokenSource? _schedulerCts;
    private Task? _schedulerLoopTask;
    private bool _disposed;

    public AutomationState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    public AppSettings Settings
    {
        get
        {
            lock (_stateLock)
            {
                return _settings.Clone();
            }
        }
    }

    public int PendingScheduleCount
    {
        get
        {
            lock (_stateLock)
            {
                return _pendingQueue.Count;
            }
        }
    }

    public event Action<AutomationState>? StateChanged;
    public event Action<int>? RecordCountdownTick;
    public event Action<int, long>? RecordingProgressChanged;
    public event Action<ReplayProgress>? ReplayProgressChanged;
    public event Action<MacroScript>? ScriptRecorded;
    public event Action<ExecutionRecord>? ExecutionLogged;
    public event Action? SchedulesChanged;
    public event Action<NotificationEvent>? NotificationRequested;

    public AutomationCoordinator(
        IInputHookSource hookSource,
        IInputInjector injector,
        IScreenMetricsProvider screenMetrics,
        ISystemEnvironment systemEnv,
        JsonScriptRepository scriptRepo,
        JsonStateStore stateStore,
        TimeProvider? timeProvider = null,
        Random? random = null)
    {
        _hookSource = hookSource;
        _injector = injector;
        _screenMetrics = screenMetrics;
        _systemEnv = systemEnv;
        _scriptRepo = scriptRepo;
        _stateStore = stateStore;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _settings = _stateStore.LoadSettings();
        _schedules = _stateStore.LoadSchedules();
        _scheduleEngine = new ScheduleEngine(_timeProvider);
        _scheduleEngine.RecalculateAll(_schedules);
        _stateStore.SaveSchedules(_schedules);

        _recorder = new InputRecorder(_hookSource, _screenMetrics);
        _recorder.ProgressUpdated += (count, elapsed) => RecordingProgressChanged?.Invoke(count, elapsed);

        _replayer = new InputReplayer(_injector, _screenMetrics, _timeProvider, random);
        _replayer.ProgressChanged += progress => ReplayProgressChanged?.Invoke(progress);
    }

    public IReadOnlyList<ScheduleTask> GetSchedules()
    {
        lock (_stateLock)
        {
            return _schedules.Select(s => s.Clone()).ToList();
        }
    }

    public IReadOnlyList<ExecutionRecord> GetExecutionHistory() => _stateStore.LoadHistory();

    public void ClearExecutionHistory() => _stateStore.ClearHistory();

    public void UpdateSettings(AppSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);

        lock (_stateLock)
        {
            _settings = updated.Clone();
            _stateStore.SaveSettings(_settings);
        }
    }

    public void AddOrUpdateSchedule(ScheduleTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        lock (_stateLock)
        {
            var clone = task.Clone();
            if (string.IsNullOrWhiteSpace(clone.Id))
            {
                clone.Id = Guid.NewGuid().ToString("N");
            }

            _scheduleEngine.PrepareTaskForSave(clone);

            var idx = _schedules.FindIndex(t => t.Id == clone.Id);
            if (idx >= 0)
            {
                _schedules[idx] = clone;
            }
            else
            {
                _schedules.Add(clone);
            }

            _stateStore.SaveSchedules(_schedules);
        }

        SchedulesChanged?.Invoke();
    }

    public void SetScheduleEnabled(string taskId, bool enabled)
    {
        lock (_stateLock)
        {
            var task = _schedules.FirstOrDefault(t => t.Id == taskId);
            if (task is null)
            {
                return;
            }

            task.IsEnabled = enabled;
            if (enabled)
            {
                if (task.TriggerType == ScheduleTriggerType.Countdown)
                {
                    task.CountdownTargetUtc = null;
                }

                _scheduleEngine.PrepareTaskForSave(task);
            }
            else
            {
                task.NextRunAt = null;
            }

            _stateStore.SaveSchedules(_schedules);
        }

        SchedulesChanged?.Invoke();
    }

    public bool DeleteSchedule(string taskId)
    {
        bool removed;
        lock (_stateLock)
        {
            removed = _schedules.RemoveAll(t => t.Id == taskId) > 0;
            if (removed)
            {
                _stateStore.SaveSchedules(_schedules);
            }
        }

        if (removed)
        {
            SchedulesChanged?.Invoke();
        }

        return removed;
    }

    public void NotifySystemClockOrPowerChanged()
    {
        lock (_stateLock)
        {
            _scheduleEngine.RecalculateAll(_schedules);
            _stateStore.SaveSchedules(_schedules);
        }

        SchedulesChanged?.Invoke();
    }

    public void StartScheduler()
    {
        lock (_stateLock)
        {
            if (_schedulerLoopTask is not null)
            {
                return;
            }

            _schedulerCts = new CancellationTokenSource();
            var ct = _schedulerCts.Token;
            _schedulerLoopTask = Task.Run(() => RunSchedulerLoopAsync(ct), ct);
        }
    }

    public async Task StopSchedulerAsync()
    {
        CancellationTokenSource? cts;
        Task? loopTask;

        lock (_stateLock)
        {
            cts = _schedulerCts;
            loopTask = _schedulerLoopTask;
            _schedulerCts = null;
            _schedulerLoopTask = null;
        }

        if (cts is not null)
        {
            cts.Cancel();
            if (loopTask is not null)
            {
                try
                {
                    await loopTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected
                }
            }

            cts.Dispose();
        }
    }

    public async Task<bool> StartRecordingAsync(
        RecordingMode? modeOverride = null,
        int? countdownSecondsOverride = null)
    {
        CancellationTokenSource countdownCts;
        AppSettings settingsSnapshot;
        int countdownSeconds;

        lock (_stateLock)
        {
            if (_state != AutomationState.Idle)
            {
                return false;
            }

            settingsSnapshot = _settings.Clone();
            countdownSeconds = countdownSecondsOverride ?? settingsSnapshot.RecordCountdownSeconds;
            countdownCts = new CancellationTokenSource();
            _activeRunCts = countdownCts;
            SetStateLocked(countdownSeconds > 0 ? AutomationState.CountdownToRecord : AutomationState.Recording);
        }

        if (countdownSeconds > 0)
        {
            try
            {
                for (var remaining = countdownSeconds; remaining > 0; remaining--)
                {
                    RecordCountdownTick?.Invoke(remaining);
                    await Task.Delay(TimeSpan.FromSeconds(1), _timeProvider, countdownCts.Token).ConfigureAwait(false);
                }

                RecordCountdownTick?.Invoke(0);
            }
            catch (OperationCanceledException)
            {
                lock (_stateLock)
                {
                    SetStateLocked(AutomationState.Idle);
                    _activeRunCts?.Dispose();
                    _activeRunCts = null;
                }

                return false;
            }
        }

        var recSettings = new RecordingSettings
        {
            Mode = modeOverride ?? settingsSnapshot.DefaultRecordingMode,
            MouseSampleIntervalMs = settingsSnapshot.MouseSampleIntervalMs,
            MouseMinDistancePx = settingsSnapshot.MouseMinDistancePx,
            ExcludedHotkeys =
            [
                settingsSnapshot.RecordHotkey,
                settingsSnapshot.ReplayPauseHotkey,
                settingsSnapshot.EmergencyStopHotkey
            ],
            ExcludeF12Key = settingsSnapshot.AllowF12EmergencyStopDuringRun,
            ExcludeEscKey = settingsSnapshot.AllowEscEmergencyStopDuringRun
        };

        try
        {
            lock (_stateLock)
            {
                if (_state is not (AutomationState.CountdownToRecord or AutomationState.Recording))
                {
                    return false;
                }

                SetStateLocked(AutomationState.Recording);
            }

            _hookSource.InputReceived += OnRuntimeEmergencyKeyCheck;
            _runEmergencyWatchActive = true;
            _recorder.Start(recSettings);
            _stateStore.WriteDiagnosticLog("INFO", $"开始录制操作 (Mode={recSettings.Mode})");
            return true;
        }
        catch (Exception ex)
        {
            DetachEmergencyWatcher(stopHook: true);
            lock (_stateLock)
            {
                SetStateLocked(AutomationState.Idle);
                _activeRunCts?.Dispose();
                _activeRunCts = null;
            }

            _stateStore.WriteDiagnosticLog("ERROR", "启动录制失败", ex);
            NotificationRequested?.Invoke(new NotificationEvent("录制启动失败", ex.Message, IsWarning: true));
            return false;
        }
    }

    public async Task<MacroScript?> StopRecordingAsync(bool trimTrailingSelfClicks = true, string? scriptName = null)
    {
        lock (_stateLock)
        {
            if (_state == AutomationState.CountdownToRecord)
            {
                _activeRunCts?.Cancel();
                return null;
            }

            if (_state != AutomationState.Recording)
            {
                return null;
            }

            SetStateLocked(AutomationState.Stopping);
        }

        DetachEmergencyWatcher(stopHook: false);

        MacroScript script;
        try
        {
            script = await _recorder.StopAsync(trimTrailingSelfClicks, scriptName).ConfigureAwait(false);
        }
        finally
        {
            lock (_stateLock)
            {
                _activeRunCts?.Dispose();
                _activeRunCts = null;
                SetStateLocked(AutomationState.Idle);
            }
        }

        if (script.Steps.Count > 0)
        {
            _scriptRepo.Save(script);
            _stateStore.WriteDiagnosticLog("INFO", $"录制完成并保存脚本: {script.Name} ({script.Steps.Count} 步)");
            ScriptRecorded?.Invoke(script);
        }
        else
        {
            NotificationRequested?.Invoke(new NotificationEvent("录制已结束", "未捕获到有效操作步骤，未创建空脚本。", IsWarning: true));
        }

        return script;
    }

    public async Task<bool> StartReplayAsync(
        MacroScript script,
        ReplayOptions options,
        ExecutionSource source,
        ScheduleTask? scheduleTask = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);

        var now = _timeProvider.GetLocalNow();

        // Check locked / UAC secure desktop before injecting
        if (_systemEnv.IsInputDesktopLocked())
        {
            var msg = "当前系统处于锁屏或安全桌面，Windows 禁止模拟输入，已跳过本次执行。";
            RecordImmediateOutcome(script, options, source, scheduleTask, ExecutionOutcome.SkippedLockedDesktop, msg, now);
            NotificationRequested?.Invoke(new NotificationEvent("重放跳过（锁屏状态）", msg, IsWarning: true));
            return false;
        }

        Task? taskToAwaitBeforePreempt = null;

        lock (_stateLock)
        {
            if (_state is AutomationState.Recording or AutomationState.CountdownToRecord)
            {
                if (source == ExecutionSource.Schedule)
                {
                    const string busyMsg = "当前正在录制操作，按安全策略跳过本次定时任务。";
                    RecordImmediateOutcome(script, options, source, scheduleTask, ExecutionOutcome.SkippedBusy, busyMsg, now);
                    NotificationRequested?.Invoke(new NotificationEvent("定时任务跳过", $"{scheduleTask?.Name}: {busyMsg}", IsWarning: true));
                }

                return false;
            }

            if (_state is AutomationState.Replaying or AutomationState.Paused or AutomationState.Stopping)
            {
                if (source != ExecutionSource.Schedule || scheduleTask is null)
                {
                    return false;
                }

                var policy = _settings.ScheduleConflictPolicy;
                if (policy == ConflictPolicy.Skip)
                {
                    const string skipMsg = "已有任务正在重放，按冲突策略跳过本次定时任务。";
                    RecordImmediateOutcome(script, options, source, scheduleTask, ExecutionOutcome.SkippedBusy, skipMsg, now);
                    return false;
                }

                if (policy == ConflictPolicy.Queue)
                {
                    if (_pendingQueue.Count >= _settings.MaxPendingScheduleQueue)
                    {
                        const string fullMsg = "定时等待队列已满，已跳过本次任务。";
                        RecordImmediateOutcome(script, options, source, scheduleTask, ExecutionOutcome.SkippedBusy, fullMsg, now);
                        return false;
                    }

                    _pendingQueue.Enqueue(new QueuedScheduleRun(script.Id, options.Clone(), scheduleTask.Id, scheduleTask.Name));
                    UpdateScheduleStatusLocked(scheduleTask.Id, "已加入排队队列，等待当前重放结束");
                    NotificationRequested?.Invoke(new NotificationEvent("定时任务已排队", $"任务“{scheduleTask.Name}”已加入等待队列。"));
                    SchedulesChanged?.Invoke();
                    return true;
                }

                // ConflictPolicy.Preempt
                _preemptingCurrentReplay = true;
                _activeRunCts?.Cancel();
                taskToAwaitBeforePreempt = _activeReplayTask;
            }
        }

        if (taskToAwaitBeforePreempt is not null)
        {
            try
            {
                await taskToAwaitBeforePreempt.ConfigureAwait(false);
            }
            catch
            {
                // Ignore
            }
        }

        CancellationTokenSource runCts;
        lock (_stateLock)
        {
            if (_state != AutomationState.Idle)
            {
                return false;
            }

            _preemptingCurrentReplay = false;
            runCts = new CancellationTokenSource();
            _activeRunCts = runCts;
            SetStateLocked(AutomationState.Replaying);
        }

        var optionsCopy = options.Clone();
        var scriptCopy = script.Clone();

        var replayTask = Task.Run(() => ExecuteReplayCoreAsync(scriptCopy, optionsCopy, source, scheduleTask?.Id, scheduleTask?.Name, runCts));
        lock (_stateLock)
        {
            _activeReplayTask = replayTask;
        }

        return true;
    }

    public bool TogglePauseReplay()
    {
        lock (_stateLock)
        {
            if (_state == AutomationState.Replaying)
            {
                _replayer.Pause();
                SetStateLocked(AutomationState.Paused);
                return true;
            }

            if (_state == AutomationState.Paused)
            {
                _replayer.Resume();
                SetStateLocked(AutomationState.Replaying);
                return true;
            }

            return false;
        }
    }

    public async Task EmergencyStopAsync()
    {
        AutomationState current;
        Task? replayToWait = null;

        lock (_stateLock)
        {
            _pendingQueue.Clear();
            current = _state;
            if (current == AutomationState.Idle)
            {
                return;
            }

            if (current is AutomationState.CountdownToRecord or AutomationState.Replaying or AutomationState.Paused)
            {
                _preemptingCurrentReplay = false;
                _replayer.Resume();
                _activeRunCts?.Cancel();
                replayToWait = _activeReplayTask;
            }
        }

        if (current == AutomationState.Recording)
        {
            await StopRecordingAsync(trimTrailingSelfClicks: false).ConfigureAwait(false);
            return;
        }

        if (replayToWait is not null)
        {
            try
            {
                await replayToWait.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort wait
            }
        }
    }

    public async Task ProcessScheduleTickAsync(DateTimeOffset? nowOverride = null)
    {
        List<DueScheduleTrigger> due;
        lock (_stateLock)
        {
            due = _scheduleEngine.EvaluateDueTasks(_schedules, nowOverride);
            if (due.Count > 0)
            {
                _stateStore.SaveSchedules(_schedules);
            }
        }

        if (due.Count == 0)
        {
            return;
        }

        SchedulesChanged?.Invoke();

        foreach (var trigger in due)
        {
            var script = _scriptRepo.GetById(trigger.Task.ScriptId);
            if (script is null)
            {
                var msg = "绑定的脚本已不存在或被删除，定时任务无法执行。";
                UpdateScheduleStatus(trigger.Task.Id, msg);
                _stateStore.AppendHistory(new ExecutionRecord
                {
                    StartedAt = _timeProvider.GetLocalNow(),
                    FinishedAt = _timeProvider.GetLocalNow(),
                    Source = ExecutionSource.Schedule,
                    ScheduleTaskId = trigger.Task.Id,
                    ScheduleTaskName = trigger.Task.Name,
                    ScriptId = trigger.Task.ScriptId,
                    ScriptName = "(已删除脚本)",
                    Outcome = ExecutionOutcome.Failed,
                    Message = msg
                });
                NotificationRequested?.Invoke(new NotificationEvent("定时任务失败", $"{trigger.Task.Name}: {msg}", IsWarning: true));
                continue;
            }

            await StartReplayAsync(script, trigger.Task.ReplayOptions, ExecutionSource.Schedule, trigger.Task)
                .ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _schedulerCts?.Cancel();
        _activeRunCts?.Cancel();
        DetachEmergencyWatcher(stopHook: true);
        _recorder.Dispose();
    }

    private async Task ExecuteReplayCoreAsync(
        MacroScript script,
        ReplayOptions options,
        ExecutionSource source,
        string? scheduleTaskId,
        string? scheduleTaskName,
        CancellationTokenSource runCts)
    {
        var startedAt = _timeProvider.GetLocalNow();
        IDisposable? preventSleepLease = null;

        if (options.PreventSleepDuringReplay)
        {
            preventSleepLease = _systemEnv.AcquirePreventSleepScope();
        }

        StartReplayEmergencyHookWatcher();

        ReplayResult result;
        try
        {
            if (source == ExecutionSource.Schedule)
            {
                NotificationRequested?.Invoke(new NotificationEvent(
                    "定时任务开始执行",
                    $"正在执行“{scheduleTaskName ?? script.Name}” ({script.Steps.Count} 步)"));
            }

            result = await _replayer.ReplayAsync(script, options, runCts.Token).ConfigureAwait(false);
        }
        finally
        {
            DetachEmergencyWatcher(stopHook: true);
            preventSleepLease?.Dispose();
        }

        bool wasPreempted;
        QueuedScheduleRun? nextQueued = null;

        lock (_stateLock)
        {
            wasPreempted = _preemptingCurrentReplay;
            _preemptingCurrentReplay = false;
            _activeReplayTask = null;
            if (_activeRunCts == runCts)
            {
                _activeRunCts = null;
            }

            SetStateLocked(AutomationState.Idle);

            if (!wasPreempted &&
                result.Outcome is ExecutionOutcome.Completed or ExecutionOutcome.Failed &&
                _pendingQueue.Count > 0)
            {
                nextQueued = _pendingQueue.Dequeue();
            }
        }

        runCts.Dispose();

        var finalOutcome = wasPreempted && result.Outcome == ExecutionOutcome.CancelledByUser
            ? ExecutionOutcome.Preempted
            : result.Outcome;

        var finalMsg = finalOutcome == ExecutionOutcome.Preempted
            ? "被更高优先级定时任务中断并接管。"
            : result.Message;

        var record = new ExecutionRecord
        {
            StartedAt = startedAt,
            FinishedAt = _timeProvider.GetLocalNow(),
            Source = source,
            ScheduleTaskId = scheduleTaskId,
            ScheduleTaskName = scheduleTaskName,
            ScriptId = script.Id,
            ScriptName = script.Name,
            CompletedLoops = result.CompletedLoops,
            TargetLoops = options.LoopCount,
            Outcome = finalOutcome,
            Message = finalMsg,
            HadUipiBlockedWarning = result.HadUipiBlockedWarning
        };

        _stateStore.AppendHistory(record);
        _stateStore.WriteDiagnosticLog(
            result.HadUipiBlockedWarning || finalOutcome == ExecutionOutcome.Failed ? "WARN" : "INFO",
            $"重放结束 [{source}] {script.Name} -> {finalOutcome}: {finalMsg}");

        if (!string.IsNullOrEmpty(scheduleTaskId))
        {
            UpdateScheduleStatus(scheduleTaskId, finalMsg);
        }

        ExecutionLogged?.Invoke(record);

        if (source == ExecutionSource.Schedule || result.HadUipiBlockedWarning || finalOutcome == ExecutionOutcome.CancelledByFailSafe)
        {
            NotificationRequested?.Invoke(new NotificationEvent(
                finalOutcome == ExecutionOutcome.Completed ? "重放执行完成" : "重放已中止/告警",
                $"{(scheduleTaskName ?? script.Name)}: {finalMsg}",
                IsWarning: finalOutcome != ExecutionOutcome.Completed || result.HadUipiBlockedWarning));
        }

        if (nextQueued is not null)
        {
            var nextScript = _scriptRepo.GetById(nextQueued.ScriptId);
            ScheduleTask? nextTask;
            lock (_stateLock)
            {
                nextTask = _schedules.FirstOrDefault(t => t.Id == nextQueued.ScheduleTaskId)?.Clone();
            }

            if (nextScript is not null)
            {
                await StartReplayAsync(nextScript, nextQueued.Options, ExecutionSource.Schedule, nextTask)
                    .ConfigureAwait(false);
            }
        }
    }

    private void StartReplayEmergencyHookWatcher()
    {
        try
        {
            _hookSource.InputReceived += OnRuntimeEmergencyKeyCheck;
            _runEmergencyWatchActive = true;
            _hookSource.Start(captureMouse: false, captureKeyboard: true);
        }
        catch (Exception ex)
        {
            _runEmergencyWatchActive = false;
            _hookSource.InputReceived -= OnRuntimeEmergencyKeyCheck;
            _stateStore.WriteDiagnosticLog("WARN", "运行期键盘急停监控启动失败，将仅依赖全局热键与界面按钮。", ex);
        }
    }

    private void DetachEmergencyWatcher(bool stopHook)
    {
        if (_runEmergencyWatchActive)
        {
            _runEmergencyWatchActive = false;
            _hookSource.InputReceived -= OnRuntimeEmergencyKeyCheck;
        }

        if (stopHook && _hookSource.IsRunning)
        {
            _hookSource.Stop();
        }
    }

    private void OnRuntimeEmergencyKeyCheck(RawInputEvent evt)
    {
        if (evt.IsInjected || evt.Action != MacroActionType.KeyDown)
        {
            return;
        }

        AppSettings settings;
        AutomationState state;
        lock (_stateLock)
        {
            settings = _settings;
            state = _state;
        }

        if (state is not (AutomationState.Replaying or AutomationState.Paused or AutomationState.Recording))
        {
            return;
        }

        var isEmergency =
            (settings.EmergencyStopHotkey.VirtualKey != 0 &&
             settings.EmergencyStopHotkey.Matches(evt.ActiveModifiers, evt.VirtualKey)) ||
            (settings.AllowF12EmergencyStopDuringRun && evt.VirtualKey == Win32Interop.VK_F12) ||
            (settings.AllowEscEmergencyStopDuringRun && evt.VirtualKey == Win32Interop.VK_ESCAPE);

        if (isEmergency)
        {
            _ = Task.Run(EmergencyStopAsync);
        }
    }

    private async Task RunSchedulerLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _timeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await ProcessScheduleTickAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _stateStore.WriteDiagnosticLog("ERROR", "定时调度轮询异常", ex);
            }
        }
    }

    private void RecordImmediateOutcome(
        MacroScript script,
        ReplayOptions options,
        ExecutionSource source,
        ScheduleTask? scheduleTask,
        ExecutionOutcome outcome,
        string message,
        DateTimeOffset now)
    {
        var record = new ExecutionRecord
        {
            StartedAt = now,
            FinishedAt = now,
            Source = source,
            ScheduleTaskId = scheduleTask?.Id,
            ScheduleTaskName = scheduleTask?.Name,
            ScriptId = script.Id,
            ScriptName = script.Name,
            CompletedLoops = 0,
            TargetLoops = options.LoopCount,
            Outcome = outcome,
            Message = message
        };

        _stateStore.AppendHistory(record);
        if (scheduleTask is not null)
        {
            UpdateScheduleStatus(scheduleTask.Id, message);
        }

        ExecutionLogged?.Invoke(record);
    }

    private void UpdateScheduleStatus(string taskId, string statusMessage)
    {
        lock (_stateLock)
        {
            UpdateScheduleStatusLocked(taskId, statusMessage);
        }

        SchedulesChanged?.Invoke();
    }

    private void UpdateScheduleStatusLocked(string taskId, string statusMessage)
    {
        var task = _schedules.FirstOrDefault(t => t.Id == taskId);
        if (task is null)
        {
            return;
        }

        task.LastStatusMessage = statusMessage;
        _stateStore.SaveSchedules(_schedules);
    }

    private void SetStateLocked(AutomationState newState)
    {
        if (_state == newState)
        {
            return;
        }

        _state = newState;
        StateChanged?.Invoke(newState);
    }
}
