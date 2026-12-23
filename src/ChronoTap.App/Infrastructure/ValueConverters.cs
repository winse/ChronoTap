using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ChronoTap.Core.Models;

namespace ChronoTap.App.Infrastructure;

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && (Invert ? v != Visibility.Visible : v == Visibility.Visible);
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is not null && (value is not string s || !string.IsNullOrWhiteSpace(s));
        if (Invert) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class AutomationStateBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush IdleBrush = new(Color.FromRgb(0x64, 0x74, 0x8B));
    private static readonly SolidColorBrush CountdownBrush = new(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush RecordingBrush = new(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush ReplayingBrush = new(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush PausedBrush = new(Color.FromRgb(0xF5, 0x9E, 0x0B));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is AutomationState state
            ? state switch
            {
                AutomationState.Recording => RecordingBrush,
                AutomationState.Replaying => ReplayingBrush,
                AutomationState.Paused => PausedBrush,
                AutomationState.CountdownToRecord => CountdownBrush,
                _ => IdleBrush
            }
            : IdleBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class ExecutionOutcomeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush OkBrush = new(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush WarnBrush = new(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush NeutralBrush = new(Color.FromRgb(0x64, 0x74, 0x8B));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ExecutionOutcome outcome
            ? outcome switch
            {
                ExecutionOutcome.Completed => OkBrush,
                ExecutionOutcome.Failed => ErrorBrush,
                ExecutionOutcome.CancelledByFailSafe => ErrorBrush,
                ExecutionOutcome.SkippedLockedDesktop or ExecutionOutcome.SkippedBusy or ExecutionOutcome.Preempted => WarnBrush,
                _ => NeutralBrush
            }
            : NeutralBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public static class DisplayFormatters
{
    public static string FormatDuration(long totalMs)
    {
        if (totalMs < 1000)
        {
            return $"{totalMs} ms";
        }

        var ts = TimeSpan.FromMilliseconds(totalMs);
        if (ts.TotalHours >= 1)
        {
            return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds / 100}";
        }

        return $"{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds / 100}";
    }

    public static string FormatOutcome(ExecutionOutcome outcome) => outcome switch
    {
        ExecutionOutcome.Completed => "成功",
        ExecutionOutcome.CancelledByUser => "手动停止",
        ExecutionOutcome.CancelledByFailSafe => "左上角急停",
        ExecutionOutcome.Preempted => "被高优接管",
        ExecutionOutcome.SkippedBusy => "繁忙跳过",
        ExecutionOutcome.SkippedLockedDesktop => "锁屏跳过",
        ExecutionOutcome.Failed => "失败",
        _ => outcome.ToString()
    };

    public static string FormatSource(ExecutionSource source) => source switch
    {
        ExecutionSource.Manual => "手动",
        ExecutionSource.Hotkey => "热键",
        ExecutionSource.Schedule => "定时",
        _ => source.ToString()
    };

    public static string FormatDayOfWeekShort(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "一",
        DayOfWeek.Tuesday => "二",
        DayOfWeek.Wednesday => "三",
        DayOfWeek.Thursday => "四",
        DayOfWeek.Friday => "五",
        DayOfWeek.Saturday => "六",
        DayOfWeek.Sunday => "日",
        _ => day.ToString()
    };
}
