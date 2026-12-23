using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using ChronoTap.App.Infrastructure;
using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Coordination;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;
using ChronoTap.Core.Recording;
using ChronoTap.Core.Replay;
using ChronoTap.Core.Storage;

namespace ChronoTap.App.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxUndoDepth = 40;

    private readonly AutomationCoordinator _coordinator;
    private readonly JsonScriptRepository _scriptRepo;
    private readonly DataPathResolver _paths;
    private readonly IScreenMetricsProvider _screenMetrics;
    private readonly ISystemEnvironment _systemEnv;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _uiSecondTimer;

    private readonly List<MacroScript> _allScripts = [];
    private readonly Stack<List<MacroStep>> _undoStack = new();
    private readonly Stack<List<MacroStep>> _redoStack = new();

    private MacroScript? _workingScript;
    private ScriptListItemViewModel? _selectedScriptItem;
    private StepItemViewModel? _selectedStep;
    private ScheduleItemViewModel? _selectedSchedule;
    private string _searchText = string.Empty;
    private bool _hasUnsavedChanges;
    private int _executingStepIndex = -1;
    private bool _followExecutingStep = true;

    private AutomationState _state = AutomationState.Idle;
    private string _statusHeadline = "空闲待命";
    private string _statusDetail = "点击“开始录制”或按下全局热键即可录制桌面键鼠操作。";
    private string _overlayText = "准备就绪";
    private double _replayProgressPercent;
    private bool _isReplayIndeterminate;
    private string _loopProgressText = string.Empty;
    private string _validationWarningText = string.Empty;
    private string _screenMismatchText = string.Empty;
    private string _hotkeyWarningBanner = string.Empty;

    private RecordingMode _selectedRecordingMode;
    private ReplayOptions _replayOptions;

    public ObservableCollection<ScriptListItemViewModel> FilteredScripts { get; } = [];
    public ObservableCollection<StepItemViewModel> Steps { get; } = [];
    public ObservableCollection<ScheduleItemViewModel> Schedules { get; } = [];
    public ObservableCollection<ExecutionRecordViewModel> ExecutionHistory { get; } = [];

    public event Action<int>? ScrollToStepRequested;
    public event Action<AppSettings>? SettingsUpdated;

    public AutomationCoordinator Coordinator => _coordinator;
    public DataPathResolver Paths => _paths;
    public IReadOnlyList<MacroScript> AllScripts => _allScripts;

    public AutomationState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(RecordButtonText));
                OnPropertyChanged(nameof(ReplayButtonText));
                OnPropertyChanged(nameof(CanToggleRecord));
                OnPropertyChanged(nameof(CanToggleReplay));
                OnPropertyChanged(nameof(CanEmergencyStop));
                OnPropertyChanged(nameof(IsEditingEnabled));
                OnPropertyChanged(nameof(CanEditSelectedStep));
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                OnPropertyChanged(nameof(IsRunningOrPaused));
                OnPropertyChanged(nameof(PendingQueueBadge));
            }
        }
    }

    public string StatusHeadline
    {
        get => _statusHeadline;
        private set => SetProperty(ref _statusHeadline, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        private set => SetProperty(ref _statusDetail, value);
    }

    public string OverlayText
    {
        get => _overlayText;
        private set => SetProperty(ref _overlayText, value);
    }

    public double ReplayProgressPercent
    {
        get => _replayProgressPercent;
        private set => SetProperty(ref _replayProgressPercent, value);
    }

    public bool IsReplayIndeterminate
    {
        get => _isReplayIndeterminate;
        private set => SetProperty(ref _isReplayIndeterminate, value);
    }

    public string LoopProgressText
    {
        get => _loopProgressText;
        private set => SetProperty(ref _loopProgressText, value);
    }

    public string ValidationWarningText
    {
        get => _validationWarningText;
        private set => SetProperty(ref _validationWarningText, value);
    }

    public string ScreenMismatchText
    {
        get => _screenMismatchText;
        private set => SetProperty(ref _screenMismatchText, value);
    }

    public string HotkeyWarningBanner
    {
        get => _hotkeyWarningBanner;
        set => SetProperty(ref _hotkeyWarningBanner, value);
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        private set
        {
            if (SetProperty(ref _hasUnsavedChanges, value))
            {
                if (_selectedScriptItem is not null && _workingScript is not null)
                {
                    _selectedScriptItem.RefreshFrom(_workingScript, value);
                }

                OnPropertyChanged(nameof(ScriptHeaderSummary));
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshFilteredScripts();
            }
        }
    }

    public ScriptListItemViewModel? SelectedScriptItem
    {
        get => _selectedScriptItem;
        set
        {
            if (_selectedScriptItem == value)
            {
                return;
            }

            _selectedScriptItem = value;
            OnPropertyChanged();
            LoadWorkingScript(value?.Id);
        }
    }

    public MacroScript? WorkingScript => _workingScript;

    public string WorkingScriptName
    {
        get => _workingScript?.Name ?? string.Empty;
        set
        {
            if (_workingScript is not null && _workingScript.Name != value)
            {
                _workingScript.Name = value;
                OnPropertyChanged();
                MarkDirty();
            }
        }
    }

    public string ScriptHeaderSummary => _workingScript is null
        ? "请先在左侧选择或录制一个脚本"
        : $"共 {_workingScript.StepCount} 步 · 总耗时 {DisplayFormatters.FormatDuration(_workingScript.TotalDurationMs)} · 录制桌面 {_workingScript.RecordedScreen.Width}×{_workingScript.RecordedScreen.Height}";

    public StepItemViewModel? SelectedStep
    {
        get => _selectedStep;
        set
        {
            if (SetProperty(ref _selectedStep, value))
            {
                OnPropertyChanged(nameof(HasSelectedStep));
                OnPropertyChanged(nameof(CanEditSelectedStep));
            }
        }
    }

    public bool HasSelectedStep => SelectedStep is not null;
    public bool CanEditSelectedStep => SelectedStep is not null && IsEditingEnabled;

    public ScheduleItemViewModel? SelectedSchedule
    {
        get => _selectedSchedule;
        set
        {
            if (SetProperty(ref _selectedSchedule, value))
            {
                OnPropertyChanged(nameof(HasSelectedSchedule));
            }
        }
    }

    public bool HasSelectedSchedule => SelectedSchedule is not null;

    public bool FollowExecutingStep
    {
        get => _followExecutingStep;
        set => SetProperty(ref _followExecutingStep, value);
    }

    public bool CanUndo => _undoStack.Count > 0 && IsEditingEnabled;
    public bool CanRedo => _redoStack.Count > 0 && IsEditingEnabled;
    public bool HasWorkingScript => _workingScript is not null;
    public bool IsEditingEnabled => State == AutomationState.Idle && _workingScript is not null;
    public bool IsRunningOrPaused => State != AutomationState.Idle;

    public bool CanToggleRecord => State is AutomationState.Idle or AutomationState.Recording or AutomationState.CountdownToRecord;
    public bool CanToggleReplay =>
        (State == AutomationState.Idle && _workingScript is not null && _workingScript.StepCount > 0) ||
        State is AutomationState.Replaying or AutomationState.Paused;
    public bool CanEmergencyStop => State != AutomationState.Idle;

    public string RecordButtonText => State switch
    {
        AutomationState.Recording => "停止录制",
        AutomationState.CountdownToRecord => "取消倒计时",
        _ => "开始录制"
    };

    public string ReplayButtonText => State switch
    {
        AutomationState.Replaying => "暂停重放",
        AutomationState.Paused => "继续重放",
        _ => "开始重放"
    };

    public bool IsAdmin => _systemEnv.IsRunningAsAdministrator();
    public string PrivilegeBadgeText => IsAdmin ? "管理员模式 (支持提权窗口)" : "标准权限模式";
    public string DataDirectoryText => $"{(_paths.IsPortableMode ? "便携目录" : "本地回退目录")}: {_paths.RootDirectory}";
    public string PendingQueueBadge => _coordinator.PendingScheduleCount > 0
        ? $"排队中定时任务: {_coordinator.PendingScheduleCount}"
        : string.Empty;

    public string HotkeyHintText
    {
        get
        {
            var s = _coordinator.Settings;
            var extraStop = s.AllowF12EmergencyStopDuringRun ? " / F12" : string.Empty;
            return $"录制: {KeyNameResolver.FormatHotkey(s.RecordHotkey)}  |  重放/暂停: {KeyNameResolver.FormatHotkey(s.ReplayPauseHotkey)}  |  急停: {KeyNameResolver.FormatHotkey(s.EmergencyStopHotkey)}{extraStop}";
        }
    }

    // Recording & Replay parameters
    public RecordingMode SelectedRecordingMode
    {
        get => _selectedRecordingMode;
        set
        {
            if (SetProperty(ref _selectedRecordingMode, value))
            {
                var s = _coordinator.Settings;
                s.DefaultRecordingMode = value;
                _coordinator.UpdateSettings(s);
            }
        }
    }

    public double SpeedMultiplier
    {
        get => _replayOptions.SpeedMultiplier;
        set
        {
            var clamped = Math.Round(Math.Clamp(value, 0.5, 5.0), 1);
            if (Math.Abs(_replayOptions.SpeedMultiplier - clamped) > 0.001)
            {
                _replayOptions.SpeedMultiplier = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SpeedDisplayText));
                PersistDefaultReplayOptions();
            }
        }
    }

    public string SpeedDisplayText => $"{SpeedMultiplier:0.0}x";

    public int LoopCount
    {
        get => _replayOptions.LoopCount <= 0 ? 1 : _replayOptions.LoopCount;
        set
        {
            var normalized = Math.Clamp(value, 1, 99999);
            if (!IsInfiniteLoop && _replayOptions.LoopCount != normalized)
            {
                _replayOptions.LoopCount = normalized;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public bool IsInfiniteLoop
    {
        get => _replayOptions.LoopCount <= 0;
        set
        {
            var current = _replayOptions.LoopCount <= 0;
            if (current != value)
            {
                _replayOptions.LoopCount = value ? 0 : 1;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LoopCount));
                PersistDefaultReplayOptions();
            }
        }
    }

    public int LoopIntervalMs
    {
        get => _replayOptions.LoopIntervalMs;
        set
        {
            var clamped = Math.Clamp(value, 0, 3_600_000);
            if (_replayOptions.LoopIntervalMs != clamped)
            {
                _replayOptions.LoopIntervalMs = clamped;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public bool EnableRandomDelayJitter
    {
        get => _replayOptions.EnableRandomDelayJitter;
        set
        {
            if (_replayOptions.EnableRandomDelayJitter != value)
            {
                _replayOptions.EnableRandomDelayJitter = value;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public double DelayJitterPercent
    {
        get => _replayOptions.DelayJitterPercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 50);
            if (Math.Abs(_replayOptions.DelayJitterPercent - clamped) > 0.001)
            {
                _replayOptions.DelayJitterPercent = clamped;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public bool EnableRandomPositionJitter
    {
        get => _replayOptions.EnableRandomPositionJitter;
        set
        {
            if (_replayOptions.EnableRandomPositionJitter != value)
            {
                _replayOptions.EnableRandomPositionJitter = value;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public int PositionJitterPixels
    {
        get => _replayOptions.PositionJitterPixels;
        set
        {
            var clamped = Math.Clamp(value, 0, 30);
            if (_replayOptions.PositionJitterPixels != clamped)
            {
                _replayOptions.PositionJitterPixels = clamped;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public CoordinateMode SelectedCoordinateMode
    {
        get => _replayOptions.CoordinateMode;
        set
        {
            if (_replayOptions.CoordinateMode != value)
            {
                _replayOptions.CoordinateMode = value;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public bool EnableCornerFailSafe
    {
        get => _replayOptions.EnableCornerFailSafe;
        set
        {
            if (_replayOptions.EnableCornerFailSafe != value)
            {
                _replayOptions.EnableCornerFailSafe = value;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public bool PreventSleepDuringReplay
    {
        get => _replayOptions.PreventSleepDuringReplay;
        set
        {
            if (_replayOptions.PreventSleepDuringReplay != value)
            {
                _replayOptions.PreventSleepDuringReplay = value;
                OnPropertyChanged();
                PersistDefaultReplayOptions();
            }
        }
    }

    public MainViewModel(
        AutomationCoordinator coordinator,
        JsonScriptRepository scriptRepo,
        DataPathResolver paths,
        IScreenMetricsProvider screenMetrics,
        ISystemEnvironment systemEnv)
    {
        _coordinator = coordinator;
        _scriptRepo = scriptRepo;
        _paths = paths;
        _screenMetrics = screenMetrics;
        _systemEnv = systemEnv;
        _dispatcher = Application.Current.Dispatcher;

        var settings = _coordinator.Settings;
        _selectedRecordingMode = settings.DefaultRecordingMode;
        _replayOptions = settings.DefaultReplayOptions.Clone();

        _coordinator.StateChanged += OnCoordinatorStateChanged;
        _coordinator.RecordCountdownTick += OnRecordCountdownTick;
        _coordinator.RecordingProgressChanged += OnRecordingProgressChanged;
        _coordinator.ReplayProgressChanged += OnReplayProgressChanged;
        _coordinator.ScriptRecorded += OnScriptRecorded;
        _coordinator.ExecutionLogged += OnExecutionLogged;
        _coordinator.SchedulesChanged += OnSchedulesChanged;

        LoadScriptsFromDisk();
        ReloadSchedules();
        ReloadHistory();

        _uiSecondTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _uiSecondTimer.Tick += (_, _) => RefreshScheduleCountdowns();
        _uiSecondTimer.Start();
    }

    public ReplayOptions GetCurrentReplayOptions() => _replayOptions.Clone();

    public async Task ToggleRecordAsync(bool initiatedByUiButton)
    {
        if (State == AutomationState.Recording)
        {
            await _coordinator.StopRecordingAsync(trimTrailingSelfClicks: initiatedByUiButton);
            return;
        }

        if (State == AutomationState.CountdownToRecord)
        {
            await _coordinator.EmergencyStopAsync();
            return;
        }

        if (State == AutomationState.Idle)
        {
            await _coordinator.StartRecordingAsync(_selectedRecordingMode);
        }
    }

    public async Task ToggleReplayPauseAsync(ExecutionSource source)
    {
        if (State is AutomationState.Replaying or AutomationState.Paused)
        {
            _coordinator.TogglePauseReplay();
            return;
        }

        if (State != AutomationState.Idle || _workingScript is null || _workingScript.StepCount == 0)
        {
            return;
        }

        await _coordinator.StartReplayAsync(_workingScript, _replayOptions.Clone(), source);
    }

    public Task EmergencyStopAsync() => _coordinator.EmergencyStopAsync();

    public MacroScript CreateBlankScript()
    {
        var script = new MacroScript
        {
            Name = $"空白脚本 {DateTime.Now:MM-dd HH:mm}",
            RecordingMode = _selectedRecordingMode,
            RecordedScreen = _screenMetrics.GetVirtualScreen(),
            Steps = []
        };

        _scriptRepo.Save(script);
        LoadScriptsFromDisk(selectId: script.Id);
        return script;
    }

    public void SaveCurrentScript()
    {
        if (_workingScript is null)
        {
            return;
        }

        _scriptRepo.Save(_workingScript);
        var idx = _allScripts.FindIndex(s => s.Id == _workingScript.Id);
        if (idx >= 0)
        {
            _allScripts[idx] = _workingScript.Clone();
        }
        else
        {
            _allScripts.Insert(0, _workingScript.Clone());
        }

        HasUnsavedChanges = false;
        StatusDetail = $"已保存脚本“{_workingScript.Name}” ({_workingScript.StepCount} 步)。";
        ReloadSchedules();
    }

    public void RenameCurrentScript(string newName)
    {
        if (_workingScript is null || string.IsNullOrWhiteSpace(newName))
        {
            return;
        }

        _workingScript.Name = newName.Trim();
        OnPropertyChanged(nameof(WorkingScriptName));
        SaveCurrentScript();
    }

    public void DuplicateCurrentScript()
    {
        if (_workingScript is null)
        {
            return;
        }

        var copy = _scriptRepo.Duplicate(_workingScript);
        LoadScriptsFromDisk(selectId: copy.Id);
        StatusDetail = $"已创建脚本副本“{copy.Name}”。";
    }

    public void DeleteCurrentScript()
    {
        if (_workingScript is null)
        {
            return;
        }

        var deletedId = _workingScript.Id;
        var deletedName = _workingScript.Name;
        _scriptRepo.Delete(deletedId);
        HasUnsavedChanges = false;
        LoadScriptsFromDisk();
        ReloadSchedules();
        StatusDetail = $"已删除脚本“{deletedName}”。";
    }

    public void ExportCurrentScript(string path)
    {
        if (_workingScript is null)
        {
            return;
        }

        _scriptRepo.ExportToFile(_workingScript, path);
        StatusDetail = $"已导出脚本至 {path}";
    }

    public MacroScript ImportScript(string path)
    {
        var imported = _scriptRepo.ImportFromFile(path);
        LoadScriptsFromDisk(selectId: imported.Id);
        StatusDetail = $"已导入脚本“{imported.Name}” ({imported.StepCount} 步)。";
        return imported;
    }

    // Visual Step Editor Operations
    public void InsertSteps(IReadOnlyList<MacroStep> newSteps, bool insertAfterSelection = true)
    {
        if (_workingScript is null || newSteps.Count == 0)
        {
            return;
        }

        PushUndoSnapshot();
        var insertAt = insertAfterSelection && SelectedStep is not null
            ? Math.Clamp(SelectedStep.Index, 0, _workingScript.Steps.Count)
            : _workingScript.Steps.Count;

        foreach (var step in newSteps)
        {
            _workingScript.Steps.Insert(insertAt++, step.Clone());
        }

        RebuildStepViewModels(selectIndex: Math.Min(insertAt - 1, _workingScript.Steps.Count - 1));
        MarkDirty();
    }

    public void ReplaceStep(StepItemViewModel target, MacroStep updated)
    {
        if (_workingScript is null)
        {
            return;
        }

        var idx = Steps.IndexOf(target);
        if (idx < 0 || idx >= _workingScript.Steps.Count)
        {
            return;
        }

        PushUndoSnapshot();
        _workingScript.Steps[idx] = updated.Clone();
        RebuildStepViewModels(selectIndex: idx);
        MarkDirty();
    }

    public void UpdateSelectedStepCoordinates(int x, int y)
    {
        if (_workingScript is null || SelectedStep is null)
        {
            return;
        }

        var idx = Steps.IndexOf(SelectedStep);
        if (idx < 0 || idx >= _workingScript.Steps.Count)
        {
            return;
        }

        PushUndoSnapshot();
        _workingScript.Steps[idx].X = x;
        _workingScript.Steps[idx].Y = y;
        RebuildStepViewModels(selectIndex: idx);
        MarkDirty();
        StatusDetail = $"已将第 {idx + 1} 步坐标更新为 ({x}, {y})。";
    }

    public void DeleteSteps(IReadOnlyList<StepItemViewModel> targets)
    {
        if (_workingScript is null || targets.Count == 0)
        {
            return;
        }

        var indices = targets.Select(t => Steps.IndexOf(t)).Where(i => i >= 0).OrderByDescending(i => i).ToList();
        if (indices.Count == 0)
        {
            return;
        }

        PushUndoSnapshot();
        foreach (var idx in indices)
        {
            _workingScript.Steps.RemoveAt(idx);
        }

        var nextSel = Math.Min(indices[^1], _workingScript.Steps.Count - 1);
        RebuildStepViewModels(selectIndex: nextSel);
        MarkDirty();
    }

    public void MoveSelectedStep(int delta)
    {
        if (_workingScript is null || SelectedStep is null)
        {
            return;
        }

        var idx = Steps.IndexOf(SelectedStep);
        var targetIdx = idx + delta;
        if (idx < 0 || targetIdx < 0 || targetIdx >= _workingScript.Steps.Count)
        {
            return;
        }

        PushUndoSnapshot();
        var item = _workingScript.Steps[idx];
        _workingScript.Steps.RemoveAt(idx);
        _workingScript.Steps.Insert(targetIdx, item);
        RebuildStepViewModels(selectIndex: targetIdx);
        MarkDirty();
    }

    public void CompressTrajectory(bool removeAllMoves)
    {
        if (_workingScript is null || _workingScript.Steps.Count == 0)
        {
            return;
        }

        var beforeCount = _workingScript.Steps.Count;
        var s = _coordinator.Settings;
        var compressed = TrajectoryOptimizer.CompressMoves(
            _workingScript.Steps,
            s.MouseSampleIntervalMs,
            s.MouseMinDistancePx,
            removeAllMoves);

        if (compressed.Count == beforeCount)
        {
            StatusDetail = "当前脚本已足够精简，无需压缩。";
            return;
        }

        PushUndoSnapshot();
        _workingScript.Steps = compressed;
        RebuildStepViewModels(selectIndex: compressed.Count > 0 ? 0 : -1);
        MarkDirty();
        StatusDetail = $"轨迹优化完成：步骤从 {beforeCount} 步精简至 {compressed.Count} 步（总时长保持守恒，可 Ctrl+Z 撤销）。";
    }

    public void ScaleAllDelays(double factor)
    {
        if (_workingScript is null || _workingScript.Steps.Count == 0)
        {
            return;
        }

        PushUndoSnapshot();
        _workingScript.Steps = TrajectoryOptimizer.ScaleDelays(_workingScript.Steps, factor);
        RebuildStepViewModels(selectIndex: SelectedStep is not null ? Steps.IndexOf(SelectedStep) : -1);
        MarkDirty();
        StatusDetail = $"已将所有步骤等待耗时按 {factor:0.##}x 缩放。";
    }

    public void Undo()
    {
        if (_workingScript is null || _undoStack.Count == 0)
        {
            return;
        }

        _redoStack.Push(_workingScript.Steps.Select(s => s.Clone()).ToList());
        _workingScript.Steps = _undoStack.Pop();
        RebuildStepViewModels();
        MarkDirty();
        NotifyUndoRedoChanged();
    }

    public void Redo()
    {
        if (_workingScript is null || _redoStack.Count == 0)
        {
            return;
        }

        _undoStack.Push(_workingScript.Steps.Select(s => s.Clone()).ToList());
        _workingScript.Steps = _redoStack.Pop();
        RebuildStepViewModels();
        MarkDirty();
        NotifyUndoRedoChanged();
    }

    // Schedule Operations
    public void SaveSchedule(ScheduleTask task) => _coordinator.AddOrUpdateSchedule(task);

    public void DeleteSelectedSchedule()
    {
        if (SelectedSchedule is null)
        {
            return;
        }

        _coordinator.DeleteSchedule(SelectedSchedule.Id);
    }

    public async Task RunScheduleNowAsync(ScheduleItemViewModel item)
    {
        var script = _scriptRepo.GetById(item.Model.ScriptId);
        if (script is null)
        {
            StatusDetail = "该定时任务绑定的脚本不存在或已被删除。";
            return;
        }

        await _coordinator.StartReplayAsync(script, item.Model.ReplayOptions.Clone(), ExecutionSource.Manual, item.Model);
    }

    public void ClearHistory()
    {
        _coordinator.ClearExecutionHistory();
        ReloadHistory();
    }

    public void ApplySettings(AppSettings updated)
    {
        _coordinator.UpdateSettings(updated);
        _selectedRecordingMode = updated.DefaultRecordingMode;
        OnPropertyChanged(nameof(SelectedRecordingMode));
        OnPropertyChanged(nameof(HotkeyHintText));
        SettingsUpdated?.Invoke(updated);
    }

    public void Dispose()
    {
        _uiSecondTimer.Stop();
        _coordinator.StateChanged -= OnCoordinatorStateChanged;
        _coordinator.RecordCountdownTick -= OnRecordCountdownTick;
        _coordinator.RecordingProgressChanged -= OnRecordingProgressChanged;
        _coordinator.ReplayProgressChanged -= OnReplayProgressChanged;
        _coordinator.ScriptRecorded -= OnScriptRecorded;
        _coordinator.ExecutionLogged -= OnExecutionLogged;
        _coordinator.SchedulesChanged -= OnSchedulesChanged;
    }

    private void LoadScriptsFromDisk(string? selectId = null)
    {
        _allScripts.Clear();
        _allScripts.AddRange(_scriptRepo.LoadAll());
        RefreshFilteredScripts(selectId);
    }

    private void RefreshFilteredScripts(string? preferSelectId = null)
    {
        var currentId = preferSelectId ?? _selectedScriptItem?.Id;
        FilteredScripts.Clear();

        var query = _searchText.Trim();
        var matching = string.IsNullOrEmpty(query)
            ? _allScripts
            : _allScripts.Where(s =>
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Description.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var script in matching)
        {
            FilteredScripts.Add(new ScriptListItemViewModel(script));
        }

        var target = FilteredScripts.FirstOrDefault(i => i.Id == currentId) ?? FilteredScripts.FirstOrDefault();
        _selectedScriptItem = target;
        OnPropertyChanged(nameof(SelectedScriptItem));
        LoadWorkingScript(target?.Id);
    }

    private void LoadWorkingScript(string? scriptId)
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _executingStepIndex = -1;

        var source = string.IsNullOrEmpty(scriptId) ? null : _scriptRepo.GetById(scriptId);
        _workingScript = source?.Clone();
        HasUnsavedChanges = false;

        RebuildStepViewModels();
        UpdateScreenMismatchWarning();
        NotifyUndoRedoChanged();
        OnPropertyChanged(nameof(WorkingScriptName));
        OnPropertyChanged(nameof(HasWorkingScript));
        OnPropertyChanged(nameof(IsEditingEnabled));
        OnPropertyChanged(nameof(CanToggleReplay));
        OnPropertyChanged(nameof(ScriptHeaderSummary));
    }

    private void RebuildStepViewModels(int selectIndex = -1)
    {
        Steps.Clear();
        if (_workingScript is not null)
        {
            for (var i = 0; i < _workingScript.Steps.Count; i++)
            {
                Steps.Add(new StepItemViewModel(_workingScript.Steps[i], i + 1, OnInlineStepEdited));
            }
        }

        SelectedStep = selectIndex >= 0 && selectIndex < Steps.Count ? Steps[selectIndex] : null;
        UpdateValidationWarnings();
        OnPropertyChanged(nameof(ScriptHeaderSummary));
        OnPropertyChanged(nameof(CanToggleReplay));
    }

    private void OnInlineStepEdited()
    {
        MarkDirty();
        OnPropertyChanged(nameof(ScriptHeaderSummary));
    }

    private void PushUndoSnapshot()
    {
        if (_workingScript is null)
        {
            return;
        }

        _undoStack.Push(_workingScript.Steps.Select(s => s.Clone()).ToList());
        if (_undoStack.Count > MaxUndoDepth)
        {
            var trimmed = _undoStack.Take(MaxUndoDepth).Reverse().ToList();
            _undoStack.Clear();
            foreach (var snap in trimmed)
            {
                _undoStack.Push(snap);
            }
        }

        _redoStack.Clear();
        NotifyUndoRedoChanged();
    }

    private void NotifyUndoRedoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void MarkDirty()
    {
        HasUnsavedChanges = true;
        UpdateValidationWarnings();
    }

    private void UpdateValidationWarnings()
    {
        if (_workingScript is null || _workingScript.Steps.Count == 0)
        {
            ValidationWarningText = string.Empty;
            return;
        }

        var warnings = TrajectoryOptimizer.FindUnbalancedPresses(_workingScript.Steps);
        ValidationWarningText = warnings.Count > 0 ? string.Join("  ", warnings) : string.Empty;
    }

    private void UpdateScreenMismatchWarning()
    {
        if (_workingScript is null || !_workingScript.RecordedScreen.IsValid)
        {
            ScreenMismatchText = string.Empty;
            return;
        }

        var current = _screenMetrics.GetVirtualScreen();
        if (_workingScript.RecordedScreen != current)
        {
            ScreenMismatchText =
                $"提示：脚本录制桌面为 {_workingScript.RecordedScreen.Width}×{_workingScript.RecordedScreen.Height}，当前桌面为 {current.Width}×{current.Height}，可按需切换“比例缩放”坐标模式。";
        }
        else
        {
            ScreenMismatchText = string.Empty;
        }
    }

    private void ReloadSchedules()
    {
        var selectedId = SelectedSchedule?.Id;
        var nameLookup = _allScripts.ToDictionary(s => s.Id, s => s.Name);
        Schedules.Clear();

        foreach (var task in _coordinator.GetSchedules())
        {
            var scriptName = nameLookup.TryGetValue(task.ScriptId, out var name) ? name : "(未找到脚本)";
            Schedules.Add(new ScheduleItemViewModel(task, scriptName, (id, enabled) => _coordinator.SetScheduleEnabled(id, enabled)));
        }

        SelectedSchedule = Schedules.FirstOrDefault(s => s.Id == selectedId) ?? Schedules.FirstOrDefault();
    }

    private void ReloadHistory()
    {
        ExecutionHistory.Clear();
        foreach (var rec in _coordinator.GetExecutionHistory())
        {
            ExecutionHistory.Add(new ExecutionRecordViewModel(rec));
        }
    }

    private void RefreshScheduleCountdowns()
    {
        var now = DateTimeOffset.Now;
        foreach (var item in Schedules)
        {
            item.RefreshCountdown(now);
        }

        OnPropertyChanged(nameof(PendingQueueBadge));
    }

    private void PersistDefaultReplayOptions()
    {
        var s = _coordinator.Settings;
        s.DefaultReplayOptions = _replayOptions.Clone();
        _coordinator.UpdateSettings(s);
    }

    private void OnCoordinatorStateChanged(AutomationState newState)
    {
        _dispatcher.BeginInvoke(() =>
        {
            State = newState;
            ClearExecutingStepHighlight();

            switch (newState)
            {
                case AutomationState.Idle:
                    StatusHeadline = "空闲待命";
                    OverlayText = "空闲待命";
                    ReplayProgressPercent = 0;
                    IsReplayIndeterminate = false;
                    LoopProgressText = string.Empty;
                    break;
                case AutomationState.CountdownToRecord:
                    StatusHeadline = "录制准备倒计时...";
                    OverlayText = "录制准备中...";
                    break;
                case AutomationState.Recording:
                    StatusHeadline = "正在录制键鼠操作";
                    StatusDetail = $"按 {KeyNameResolver.FormatHotkey(_coordinator.Settings.RecordHotkey)} 或点击“停止录制”结束。";
                    OverlayText = "录制中 · 0 步";
                    IsReplayIndeterminate = true;
                    break;
                case AutomationState.Replaying:
                    StatusHeadline = "正在重放脚本";
                    StatusDetail = $"按 {KeyNameResolver.FormatHotkey(_coordinator.Settings.ReplayPauseHotkey)} 暂停，按 {KeyNameResolver.FormatHotkey(_coordinator.Settings.EmergencyStopHotkey)} 或 F12 急停。";
                    OverlayText = "重放运行中...";
                    IsReplayIndeterminate = false;
                    break;
                case AutomationState.Paused:
                    StatusHeadline = "重放已暂停";
                    StatusDetail = $"按 {KeyNameResolver.FormatHotkey(_coordinator.Settings.ReplayPauseHotkey)} 继续重放，或按急停中止。";
                    OverlayText = "已暂停";
                    break;
                case AutomationState.Stopping:
                    StatusHeadline = "正在安全停止...";
                    OverlayText = "正在停止...";
                    break;
            }
        });
    }

    private void OnRecordCountdownTick(int remainingSeconds)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (remainingSeconds > 0)
            {
                StatusHeadline = $"录制倒计时：{remainingSeconds} 秒";
                OverlayText = $"将在 {remainingSeconds} 秒后开始录制";
            }
        });
    }

    private void OnRecordingProgressChanged(int stepCount, long elapsedMs)
    {
        _dispatcher.BeginInvoke(() =>
        {
            var dur = DisplayFormatters.FormatDuration(elapsedMs);
            StatusDetail = $"已采集 {stepCount} 步 · 时长 {dur}";
            OverlayText = $"录制中 · {stepCount} 步 ({dur})";
        });
    }

    private void OnReplayProgressChanged(ReplayProgress progress)
    {
        _dispatcher.BeginInvoke(() =>
        {
            var loopDisplay = progress.TargetLoops <= 0
                ? $"第 {progress.CurrentLoop} 轮 (无限)"
                : $"第 {progress.CurrentLoop} / {progress.TargetLoops} 轮";

            LoopProgressText = $"{loopDisplay} · 步骤 {progress.CurrentStepIndex + 1}/{progress.TotalSteps}";
            ReplayProgressPercent = progress.TotalSteps > 0
                ? (progress.CurrentStepIndex + 1) * 100.0 / progress.TotalSteps
                : 0;
            OverlayText = progress.IsPaused
                ? $"已暂停 · {LoopProgressText}"
                : $"重放中 · {LoopProgressText}";

            HighlightExecutingStep(progress.CurrentStepIndex);
        });
    }

    private void OnScriptRecorded(MacroScript script)
    {
        _dispatcher.BeginInvoke(() =>
        {
            LoadScriptsFromDisk(selectId: script.Id);
            StatusDetail = $"录制完成，已自动保存脚本“{script.Name}”（共 {script.StepCount} 步）。";
            ReloadSchedules();
        });
    }

    private void OnExecutionLogged(ExecutionRecord record)
    {
        _dispatcher.BeginInvoke(() =>
        {
            ExecutionHistory.Insert(0, new ExecutionRecordViewModel(record));
            while (ExecutionHistory.Count > JsonStateStore.MaxHistoryRecords)
            {
                ExecutionHistory.RemoveAt(ExecutionHistory.Count - 1);
            }

            StatusDetail = record.Message;
            OnPropertyChanged(nameof(PendingQueueBadge));
        });
    }

    private void OnSchedulesChanged()
    {
        _dispatcher.BeginInvoke(ReloadSchedules);
    }

    private void HighlightExecutingStep(int stepIndex)
    {
        if (_executingStepIndex >= 0 && _executingStepIndex < Steps.Count)
        {
            Steps[_executingStepIndex].IsCurrentlyExecuting = false;
        }

        if (stepIndex >= 0 && stepIndex < Steps.Count)
        {
            _executingStepIndex = stepIndex;
            Steps[stepIndex].IsCurrentlyExecuting = true;
            if (FollowExecutingStep)
            {
                ScrollToStepRequested?.Invoke(stepIndex);
            }
        }
        else
        {
            _executingStepIndex = -1;
        }
    }

    private void ClearExecutingStepHighlight()
    {
        if (_executingStepIndex >= 0 && _executingStepIndex < Steps.Count)
        {
            Steps[_executingStepIndex].IsCurrentlyExecuting = false;
        }

        _executingStepIndex = -1;
    }
}
