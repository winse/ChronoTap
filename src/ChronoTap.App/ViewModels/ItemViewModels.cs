using System.Windows.Media;
using ChronoTap.App.Infrastructure;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.App.ViewModels;

public sealed class ScriptListItemViewModel : ObservableObject
{
    private string _name;
    private int _stepCount;
    private long _totalDurationMs;
    private RecordingMode _recordingMode;
    private DateTimeOffset _updatedAt;
    private bool _isDirty;

    public string Id { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (SetProperty(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string DisplayTitle => IsDirty ? $"{Name} *" : Name;

    public int StepCount
    {
        get => _stepCount;
        set
        {
            if (SetProperty(ref _stepCount, value))
            {
                OnPropertyChanged(nameof(MetaSummary));
            }
        }
    }

    public long TotalDurationMs
    {
        get => _totalDurationMs;
        set
        {
            if (SetProperty(ref _totalDurationMs, value))
            {
                OnPropertyChanged(nameof(MetaSummary));
            }
        }
    }

    public RecordingMode RecordingMode
    {
        get => _recordingMode;
        set
        {
            if (SetProperty(ref _recordingMode, value))
            {
                OnPropertyChanged(nameof(ModeBadge));
            }
        }
    }

    public DateTimeOffset UpdatedAt
    {
        get => _updatedAt;
        set
        {
            if (SetProperty(ref _updatedAt, value))
            {
                OnPropertyChanged(nameof(UpdatedAtDisplay));
            }
        }
    }

    public string MetaSummary => $"{StepCount} 步 · {DisplayFormatters.FormatDuration(TotalDurationMs)}";
    public string ModeBadge => RecordingMode == RecordingMode.ClicksAndKeysOnly ? "精简" : "完整";
    public string UpdatedAtDisplay => UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm");

    public ScriptListItemViewModel(MacroScript script)
    {
        Id = script.Id;
        _name = script.Name;
        _stepCount = script.StepCount;
        _totalDurationMs = script.TotalDurationMs;
        _recordingMode = script.RecordingMode;
        _updatedAt = script.UpdatedAt;
    }

    public void RefreshFrom(MacroScript script, bool isDirty)
    {
        Name = script.Name;
        StepCount = script.StepCount;
        TotalDurationMs = script.TotalDurationMs;
        RecordingMode = script.RecordingMode;
        UpdatedAt = script.UpdatedAt;
        IsDirty = isDirty;
    }
}

public sealed class StepItemViewModel : ObservableObject
{
    private static readonly SolidColorBrush MoveBrush = new(Color.FromRgb(0x64, 0x74, 0x8B));
    private static readonly SolidColorBrush ClickBrush = new(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush WheelBrush = new(Color.FromRgb(0x08, 0x91, 0xB2));
    private static readonly SolidColorBrush KeyBrush = new(Color.FromRgb(0x7C, 0x3A, 0xED));
    private static readonly SolidColorBrush WaitBrush = new(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly SolidColorBrush TextBrush = new(Color.FromRgb(0x05, 0x96, 0x69));

    private readonly Action _onEdited;
    private int _index;
    private bool _isCurrentlyExecuting;

    public MacroStep Model { get; }

    public int Index
    {
        get => _index;
        set => SetProperty(ref _index, value);
    }

    public bool IsCurrentlyExecuting
    {
        get => _isCurrentlyExecuting;
        set => SetProperty(ref _isCurrentlyExecuting, value);
    }

    public int DelayMs
    {
        get => Model.DelayMs;
        set
        {
            var clamped = Math.Max(0, value);
            if (Model.DelayMs != clamped)
            {
                Model.DelayMs = clamped;
                OnPropertyChanged();
                _onEdited();
            }
        }
    }

    public string Note
    {
        get => Model.Note ?? string.Empty;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (Model.Note != normalized)
            {
                Model.Note = normalized;
                OnPropertyChanged();
                _onEdited();
            }
        }
    }

    public MacroActionType Action => Model.Action;

    public string ActionLabel => Model.Action switch
    {
        MacroActionType.MouseMove => "鼠标移动",
        MacroActionType.MouseDown => "鼠标按下",
        MacroActionType.MouseUp => "鼠标抬起",
        MacroActionType.MouseWheel => "纵向滚轮",
        MacroActionType.MouseHWheel => "横向滚轮",
        MacroActionType.KeyDown => "按键按下",
        MacroActionType.KeyUp => "按键抬起",
        MacroActionType.Wait => "纯等待",
        MacroActionType.TextInput => "文本输入",
        _ => Model.Action.ToString()
    };

    public Brush ActionBadgeBrush => Model.Action switch
    {
        MacroActionType.MouseMove => MoveBrush,
        MacroActionType.MouseDown or MacroActionType.MouseUp => ClickBrush,
        MacroActionType.MouseWheel or MacroActionType.MouseHWheel => WheelBrush,
        MacroActionType.KeyDown or MacroActionType.KeyUp => KeyBrush,
        MacroActionType.Wait => WaitBrush,
        MacroActionType.TextInput => TextBrush,
        _ => MoveBrush
    };

    public string CoordinatesDisplay =>
        Model.X.HasValue && Model.Y.HasValue ? $"{Model.X}, {Model.Y}" : "-";

    public string DetailDisplay => Model.Action switch
    {
        MacroActionType.MouseDown or MacroActionType.MouseUp => Model.Button switch
        {
            MouseButtonKind.Left => "左键",
            MouseButtonKind.Right => "右键",
            MouseButtonKind.Middle => "中键",
            MouseButtonKind.XButton1 => "侧键 1",
            MouseButtonKind.XButton2 => "侧键 2",
            _ => "左键"
        },
        MacroActionType.MouseWheel => (Model.WheelDelta ?? 0) >= 0 ? $"向上 ({Model.WheelDelta})" : $"向下 ({Model.WheelDelta})",
        MacroActionType.MouseHWheel => (Model.WheelDelta ?? 0) >= 0 ? $"向右 ({Model.WheelDelta})" : $"向左 ({Model.WheelDelta})",
        MacroActionType.KeyDown or MacroActionType.KeyUp => Model.VirtualKey.HasValue
            ? KeyNameResolver.GetKeyName(Model.VirtualKey.Value, Model.ScanCode ?? 0, Model.IsExtendedKey)
            : "-",
        MacroActionType.TextInput => string.IsNullOrEmpty(Model.Text) ? "(空文本)" : $"\"{Model.Text}\"",
        MacroActionType.Wait => $"停顿 {Model.DelayMs} ms",
        _ => "-"
    };

    public StepItemViewModel(MacroStep model, int index, Action onEdited)
    {
        Model = model;
        _index = index;
        _onEdited = onEdited;
    }

    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(DelayMs));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(Action));
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(ActionBadgeBrush));
        OnPropertyChanged(nameof(CoordinatesDisplay));
        OnPropertyChanged(nameof(DetailDisplay));
    }
}

public sealed class ScheduleItemViewModel : ObservableObject
{
    private readonly Action<string, bool> _onToggleEnabled;
    private bool _isEnabled;
    private string _countdownDisplay = "-";

    public ScheduleTask Model { get; }
    public string Id => Model.Id;
    public string Name => Model.Name;
    public string ScriptName { get; }
    public string RuleSummary { get; }
    public string ReplaySummary { get; }
    public string NextRunDisplay => Model.NextRunAt.HasValue
        ? Model.NextRunAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "未安排";
    public string LastRunDisplay => Model.LastRunAt.HasValue
        ? Model.LastRunAt.Value.ToLocalTime().ToString("MM-dd HH:mm:ss")
        : "-";
    public string LastStatusMessage => Model.LastStatusMessage;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                Model.IsEnabled = value;
                _onToggleEnabled(Model.Id, value);
            }
        }
    }

    public string CountdownDisplay
    {
        get => _countdownDisplay;
        private set => SetProperty(ref _countdownDisplay, value);
    }

    public ScheduleItemViewModel(ScheduleTask model, string scriptName, Action<string, bool> onToggleEnabled)
    {
        Model = model;
        ScriptName = scriptName;
        _onToggleEnabled = onToggleEnabled;
        _isEnabled = model.IsEnabled;
        RuleSummary = BuildRuleSummary(model);
        ReplaySummary = BuildReplaySummary(model.ReplayOptions);
        RefreshCountdown(DateTimeOffset.Now);
    }

    public void RefreshCountdown(DateTimeOffset now)
    {
        if (!Model.IsEnabled || !Model.NextRunAt.HasValue)
        {
            CountdownDisplay = Model.IsEnabled ? "待计算" : "已停用";
            return;
        }

        var diff = Model.NextRunAt.Value - now;
        if (diff <= TimeSpan.Zero)
        {
            CountdownDisplay = "即将触发";
            return;
        }

        if (diff.TotalDays >= 1)
        {
            CountdownDisplay = $"{(int)diff.TotalDays}天 {diff.Hours:D2}:{diff.Minutes:D2}:{diff.Seconds:D2}";
        }
        else
        {
            CountdownDisplay = $"{diff.Hours:D2}:{diff.Minutes:D2}:{diff.Seconds:D2}";
        }
    }

    private static string BuildRuleSummary(ScheduleTask t) => t.TriggerType switch
    {
        ScheduleTriggerType.OneTime => t.OneTimeRunAt.HasValue
            ? $"单次 · {t.OneTimeRunAt.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
            : "单次 · 未设置时间",
        ScheduleTriggerType.Countdown => $"倒计时 · {t.CountdownDuration:hh\\:mm\\:ss}",
        ScheduleTriggerType.Daily => $"每天 · {t.TimeOfDay:hh\\:mm\\:ss}",
        ScheduleTriggerType.Weekly =>
            $"每周 ({string.Join("/", t.DaysOfWeek.OrderBy(d => d == DayOfWeek.Sunday ? 7 : (int)d).Select(DisplayFormatters.FormatDayOfWeekShort))}) · {t.TimeOfDay:hh\\:mm\\:ss}",
        ScheduleTriggerType.Interval =>
            $"每隔 {FormatInterval(t.Interval)}" +
            (t.ActiveWindowStart.HasValue && t.ActiveWindowEnd.HasValue
                ? $" ({t.ActiveWindowStart.Value:hh\\:mm}-{t.ActiveWindowEnd.Value:hh\\:mm})"
                : string.Empty),
        _ => t.TriggerType.ToString()
    };

    private static string FormatInterval(TimeSpan span)
    {
        if (span.TotalHours >= 1 && span.Minutes == 0 && span.Seconds == 0)
            return $"{(int)span.TotalHours} 小时";
        if (span.TotalMinutes >= 1 && span.Seconds == 0)
            return $"{(int)span.TotalMinutes} 分钟";
        return $"{(int)span.TotalSeconds} 秒";
    }

    private static string BuildReplaySummary(ReplayOptions opt)
    {
        var loop = opt.LoopCount <= 0 ? "无限循环" : $"循环 {opt.LoopCount} 次";
        return $"{loop} · {opt.GetEffectiveSpeed():0.0}x";
    }
}

public sealed class ExecutionRecordViewModel
{
    public ExecutionRecord Model { get; }
    public string StartedAtDisplay => Model.StartedAt.ToLocalTime().ToString("MM-dd HH:mm:ss");
    public string SourceDisplay => DisplayFormatters.FormatSource(Model.Source);
    public string TargetDisplay => string.IsNullOrWhiteSpace(Model.ScheduleTaskName)
        ? Model.ScriptName
        : $"[{Model.ScheduleTaskName}] {Model.ScriptName}";
    public ExecutionOutcome Outcome => Model.Outcome;
    public string OutcomeDisplay => DisplayFormatters.FormatOutcome(Model.Outcome);
    public string LoopsDisplay => Model.TargetLoops <= 0
        ? $"{Model.CompletedLoops} / ∞"
        : $"{Model.CompletedLoops} / {Model.TargetLoops}";
    public string DurationDisplay => DisplayFormatters.FormatDuration(
        Math.Max(0, (long)(Model.FinishedAt - Model.StartedAt).TotalMilliseconds));
    public string Message => Model.Message;

    public ExecutionRecordViewModel(ExecutionRecord model)
    {
        Model = model;
    }
}
