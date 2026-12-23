using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ChronoTap.Core.Models;

namespace ChronoTap.App.Views;

public partial class ScheduleEditDialog : Window
{
    public ScheduleTask ResultTask { get; }

    public ScheduleEditDialog(IReadOnlyList<MacroScript> scripts, ScheduleTask? existing = null, string? defaultScriptId = null, ReplayOptions? defaultReplayOptions = null)
    {
        InitializeComponent();

        ResultTask = existing?.Clone() ?? new ScheduleTask
        {
            Name = "新建定时任务",
            ScriptId = defaultScriptId ?? scripts.FirstOrDefault()?.Id ?? string.Empty,
            TriggerType = ScheduleTriggerType.Daily,
            OneTimeRunAt = DateTimeOffset.Now.AddMinutes(10),
            TimeOfDay = DateTime.Now.AddMinutes(5).TimeOfDay,
            ReplayOptions = defaultReplayOptions?.Clone() ?? new ReplayOptions()
        };

        Title = existing is null ? "新建定时重放任务" : "编辑定时重放任务";
        ScriptCombo.ItemsSource = scripts;
        ScriptCombo.SelectedValue = string.IsNullOrEmpty(ResultTask.ScriptId)
            ? scripts.FirstOrDefault()?.Id
            : ResultTask.ScriptId;

        TaskNameBox.Text = ResultTask.Name;
        EnabledCheck.IsChecked = ResultTask.IsEnabled;

        SelectComboByTag(TriggerTypeCombo, ResultTask.TriggerType.ToString());
        SelectComboByTag(MisfirePolicyCombo, ResultTask.MisfirePolicy.ToString());
        MisfireGraceBox.Text = ResultTask.MisfireGraceMinutes.ToString();

        var oneTime = ResultTask.OneTimeRunAt ?? DateTimeOffset.Now.AddMinutes(10);
        OneTimeDatePicker.SelectedDate = oneTime.LocalDateTime.Date;
        OneTimeTimeBox.Text = oneTime.LocalDateTime.ToString("HH:mm:ss");

        CountdownHoursBox.Text = ((int)ResultTask.CountdownDuration.TotalHours).ToString();
        CountdownMinutesBox.Text = ResultTask.CountdownDuration.Minutes.ToString();
        CountdownSecondsBox.Text = ResultTask.CountdownDuration.Seconds.ToString();

        TimeOfDayBox.Text = $"{ResultTask.TimeOfDay.Hours:D2}:{ResultTask.TimeOfDay.Minutes:D2}:{ResultTask.TimeOfDay.Seconds:D2}";
        DayMon.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Monday);
        DayTue.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Tuesday);
        DayWed.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Wednesday);
        DayThu.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Thursday);
        DayFri.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Friday);
        DaySat.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Saturday);
        DaySun.IsChecked = ResultTask.DaysOfWeek.Contains(DayOfWeek.Sunday);

        if (ResultTask.Interval.TotalHours >= 1 && ResultTask.Interval.Minutes == 0 && ResultTask.Interval.Seconds == 0)
        {
            IntervalValueBox.Text = ((int)ResultTask.Interval.TotalHours).ToString();
            SelectComboByTag(IntervalUnitCombo, "Hours");
        }
        else if (ResultTask.Interval.TotalMinutes >= 1 && ResultTask.Interval.Seconds == 0)
        {
            IntervalValueBox.Text = ((int)ResultTask.Interval.TotalMinutes).ToString();
            SelectComboByTag(IntervalUnitCombo, "Minutes");
        }
        else
        {
            IntervalValueBox.Text = Math.Max(1, (int)ResultTask.Interval.TotalSeconds).ToString();
            SelectComboByTag(IntervalUnitCombo, "Seconds");
        }

        MaxCountBox.Text = ResultTask.MaxTriggerCount?.ToString() ?? string.Empty;
        UseActiveWindowCheck.IsChecked = ResultTask.ActiveWindowStart.HasValue && ResultTask.ActiveWindowEnd.HasValue;
        WindowStartBox.Text = (ResultTask.ActiveWindowStart ?? new TimeSpan(9, 0, 0)).ToString(@"hh\:mm");
        WindowEndBox.Text = (ResultTask.ActiveWindowEnd ?? new TimeSpan(18, 0, 0)).ToString(@"hh\:mm");

        var opt = ResultTask.ReplayOptions;
        SpeedBox.Text = opt.GetEffectiveSpeed().ToString("0.0", CultureInfo.InvariantCulture);
        LoopCountBox.Text = opt.LoopCount.ToString();
        LoopIntervalBox.Text = opt.LoopIntervalMs.ToString();
        DelayJitterCheck.IsChecked = opt.EnableRandomDelayJitter;
        PosJitterCheck.IsChecked = opt.EnableRandomPositionJitter;
        ProportionalCheck.IsChecked = opt.CoordinateMode == CoordinateMode.ProportionalScale;
        PreventSleepCheck.IsChecked = opt.PreventSleepDuringReplay;
        FailSafeCheck.IsChecked = opt.EnableCornerFailSafe;

        UpdateTriggerPanels();
    }

    private void OnTriggerTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateTriggerPanels();
        }
    }

    private void UpdateTriggerPanels()
    {
        var tag = (TriggerTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Daily";
        OneTimePanel.Visibility = tag == "OneTime" ? Visibility.Visible : Visibility.Collapsed;
        CountdownPanel.Visibility = tag == "Countdown" ? Visibility.Visible : Visibility.Collapsed;
        DailyWeeklyPanel.Visibility = tag is "Daily" or "Weekly" ? Visibility.Visible : Visibility.Collapsed;
        WeekdaysPanel.Visibility = tag == "Weekly" ? Visibility.Visible : Visibility.Collapsed;
        IntervalPanel.Visibility = tag == "Interval" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ScriptCombo.SelectedValue is not string scriptId || string.IsNullOrWhiteSpace(scriptId))
        {
            MessageBox.Show(this, "请选择要定时重放的脚本。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var name = string.IsNullOrWhiteSpace(TaskNameBox.Text) ? "未命名定时任务" : TaskNameBox.Text.Trim();
        var triggerTag = (TriggerTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Daily";
        var triggerType = Enum.Parse<ScheduleTriggerType>(triggerTag);

        ResultTask.Name = name;
        ResultTask.ScriptId = scriptId;
        ResultTask.IsEnabled = EnabledCheck.IsChecked == true;
        ResultTask.TriggerType = triggerType;

        switch (triggerType)
        {
            case ScheduleTriggerType.OneTime:
            {
                var date = OneTimeDatePicker.SelectedDate ?? DateTime.Today;
                if (!TimeSpan.TryParse(OneTimeTimeBox.Text.Trim(), out var tod))
                {
                    MessageBox.Show(this, "请按 HH:mm:ss 格式输入执行时刻。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ResultTask.OneTimeRunAt = new DateTimeOffset(date.Date + tod, TimeZoneInfo.Local.GetUtcOffset(date.Date + tod));
                break;
            }

            case ScheduleTriggerType.Countdown:
            {
                if (!int.TryParse(CountdownHoursBox.Text.Trim(), out var h) || h < 0 ||
                    !int.TryParse(CountdownMinutesBox.Text.Trim(), out var m) || m < 0 ||
                    !int.TryParse(CountdownSecondsBox.Text.Trim(), out var s) || s < 0)
                {
                    MessageBox.Show(this, "倒计时小时/分钟/秒必须为非负整数。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var span = new TimeSpan(h, m, s);
                if (span < TimeSpan.FromSeconds(1))
                {
                    MessageBox.Show(this, "倒计时至少为 1 秒。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ResultTask.CountdownDuration = span;
                ResultTask.CountdownTargetUtc = DateTimeOffset.UtcNow + span;
                break;
            }

            case ScheduleTriggerType.Daily:
            case ScheduleTriggerType.Weekly:
            {
                if (!TimeSpan.TryParse(TimeOfDayBox.Text.Trim(), out var tod) || tod < TimeSpan.Zero || tod >= TimeSpan.FromDays(1))
                {
                    MessageBox.Show(this, "请按 HH:mm:ss 格式输入 00:00:00 ~ 23:59:59 之间的时刻。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ResultTask.TimeOfDay = tod;
                if (triggerType == ScheduleTriggerType.Weekly)
                {
                    var days = new List<DayOfWeek>();
                    if (DayMon.IsChecked == true) days.Add(DayOfWeek.Monday);
                    if (DayTue.IsChecked == true) days.Add(DayOfWeek.Tuesday);
                    if (DayWed.IsChecked == true) days.Add(DayOfWeek.Wednesday);
                    if (DayThu.IsChecked == true) days.Add(DayOfWeek.Thursday);
                    if (DayFri.IsChecked == true) days.Add(DayOfWeek.Friday);
                    if (DaySat.IsChecked == true) days.Add(DayOfWeek.Saturday);
                    if (DaySun.IsChecked == true) days.Add(DayOfWeek.Sunday);
                    if (days.Count == 0)
                    {
                        MessageBox.Show(this, "每周定时任务至少需勾选一天。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    ResultTask.DaysOfWeek = days;
                }

                break;
            }

            case ScheduleTriggerType.Interval:
            {
                if (!int.TryParse(IntervalValueBox.Text.Trim(), out var val) || val <= 0)
                {
                    MessageBox.Show(this, "间隔数值必须为正整数。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var unit = (IntervalUnitCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Minutes";
                ResultTask.Interval = unit switch
                {
                    "Seconds" => TimeSpan.FromSeconds(val),
                    "Hours" => TimeSpan.FromHours(val),
                    _ => TimeSpan.FromMinutes(val)
                };

                if (string.IsNullOrWhiteSpace(MaxCountBox.Text))
                {
                    ResultTask.MaxTriggerCount = null;
                }
                else if (int.TryParse(MaxCountBox.Text.Trim(), out var maxC) && maxC > 0)
                {
                    ResultTask.MaxTriggerCount = maxC;
                }
                else
                {
                    MessageBox.Show(this, "最大触发次数需为空或正整数。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (UseActiveWindowCheck.IsChecked == true)
                {
                    if (!TimeSpan.TryParse(WindowStartBox.Text.Trim(), out var ws) ||
                        !TimeSpan.TryParse(WindowEndBox.Text.Trim(), out var we))
                    {
                        MessageBox.Show(this, "生效时间窗请使用 HH:mm 格式。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    ResultTask.ActiveWindowStart = ws;
                    ResultTask.ActiveWindowEnd = we;
                }
                else
                {
                    ResultTask.ActiveWindowStart = null;
                    ResultTask.ActiveWindowEnd = null;
                }

                break;
            }
        }

        var misfireTag = (MisfirePolicyCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "SkipAndAdvance";
        ResultTask.MisfirePolicy = Enum.Parse<MisfirePolicy>(misfireTag);
        ResultTask.MisfireGraceMinutes = int.TryParse(MisfireGraceBox.Text.Trim(), out var gm) ? Math.Clamp(gm, 1, 720) : 5;

        if (!double.TryParse(SpeedBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) || speed < 0.5 || speed > 5.0)
        {
            MessageBox.Show(this, "倍速必须在 0.5 到 5.0 之间。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(LoopCountBox.Text.Trim(), out var loops) || loops < 0)
        {
            MessageBox.Show(this, "循环次数必须是非负整数 (0 表示无限循环)。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(LoopIntervalBox.Text.Trim(), out var intervalMs) || intervalMs < 0)
        {
            MessageBox.Show(this, "轮次间隔必须是非负整数 (ms)。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ResultTask.ReplayOptions.SpeedMultiplier = speed;
        ResultTask.ReplayOptions.LoopCount = loops;
        ResultTask.ReplayOptions.LoopIntervalMs = intervalMs;
        ResultTask.ReplayOptions.EnableRandomDelayJitter = DelayJitterCheck.IsChecked == true;
        ResultTask.ReplayOptions.EnableRandomPositionJitter = PosJitterCheck.IsChecked == true;
        ResultTask.ReplayOptions.CoordinateMode = ProportionalCheck.IsChecked == true
            ? CoordinateMode.ProportionalScale
            : CoordinateMode.AbsolutePixel;
        ResultTask.ReplayOptions.PreventSleepDuringReplay = PreventSleepCheck.IsChecked == true;
        ResultTask.ReplayOptions.EnableCornerFailSafe = FailSafeCheck.IsChecked == true;

        DialogResult = true;
        Close();
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }
}
