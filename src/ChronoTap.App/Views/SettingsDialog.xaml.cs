using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ChronoTap.App.Services;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.App.Views;

public partial class SettingsDialog : Window
{
    private readonly string _dataDirectory;
    public AppSettings ResultSettings { get; }
    public bool RequestedElevationRestart { get; private set; }

    public SettingsDialog(AppSettings currentSettings, string dataDirectory, bool isAdmin)
    {
        InitializeComponent();
        _dataDirectory = dataDirectory;
        ResultSettings = currentSettings.Clone();

        RefreshHotkeyBoxes();
        AllowF12Check.IsChecked = ResultSettings.AllowF12EmergencyStopDuringRun;
        AllowEscCheck.IsChecked = ResultSettings.AllowEscEmergencyStopDuringRun;

        SampleIntervalBox.Text = ResultSettings.MouseSampleIntervalMs.ToString();
        MinDistanceBox.Text = ResultSettings.MouseMinDistancePx.ToString();
        CountdownSecBox.Text = ResultSettings.RecordCountdownSeconds.ToString();
        MinimizeOnRecordCheck.IsChecked = ResultSettings.MinimizeMainWindowOnRecord;
        ShowHudCheck.IsChecked = ResultSettings.ShowFloatingOverlayHud;

        MinimizeToTrayCheck.IsChecked = ResultSettings.MinimizeToTrayOnClose;
        TrayNotifyCheck.IsChecked = ResultSettings.ShowTrayNotifications;
        MaxQueueBox.Text = ResultSettings.MaxPendingScheduleQueue.ToString();

        foreach (ComboBoxItem item in ConflictPolicyCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), ResultSettings.ScheduleConflictPolicy.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                ConflictPolicyCombo.SelectedItem = item;
                break;
            }
        }

        DataDirLabel.Text = $"当前存储路径：{dataDirectory}";
        PrivilegeLabel.Text = isAdmin
            ? "当前权限：管理员模式（支持录制/重放提权窗口）"
            : "当前权限：标准用户模式（若需操作管理员窗口请提权重启）";
        ElevateButton.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshHotkeyBoxes()
    {
        RecordHotkeyBox.Text = KeyNameResolver.FormatHotkey(ResultSettings.RecordHotkey);
        ReplayHotkeyBox.Text = KeyNameResolver.FormatHotkey(ResultSettings.ReplayPauseHotkey);
        StopHotkeyBox.Text = KeyNameResolver.FormatHotkey(ResultSettings.EmergencyStopHotkey);
    }

    private void OnHotkeyCapture(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0 || KeyNameResolver.IsModifierVirtualKey(vk))
        {
            return;
        }

        var mods = HotkeyModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Control;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;

        var binding = new HotkeyBinding(mods, vk);
        var tag = (sender as FrameworkElement)?.Tag?.ToString();
        switch (tag)
        {
            case "Record":
                ResultSettings.RecordHotkey = binding;
                break;
            case "Replay":
                ResultSettings.ReplayPauseHotkey = binding;
                break;
            case "Stop":
                ResultSettings.EmergencyStopHotkey = binding;
                break;
        }

        RefreshHotkeyBoxes();
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        ResultSettings.RecordHotkey = defaults.RecordHotkey.Clone();
        ResultSettings.ReplayPauseHotkey = defaults.ReplayPauseHotkey.Clone();
        ResultSettings.EmergencyStopHotkey = defaults.EmergencyStopHotkey.Clone();
        AllowF12Check.IsChecked = defaults.AllowF12EmergencyStopDuringRun;
        AllowEscCheck.IsChecked = defaults.AllowEscEmergencyStopDuringRun;
        RefreshHotkeyBoxes();
    }

    private void OnOpenDataDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _dataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法打开目录：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnElevateClick(object sender, RoutedEventArgs e)
    {
        if (PrivilegeHelper.TryRestartAsAdministrator())
        {
            RequestedElevationRestart = true;
            DialogResult = false;
            Close();
        }
        else
        {
            MessageBox.Show(this, "管理员提权已取消或启动失败。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ResultSettings.RecordHotkey.Matches(ResultSettings.ReplayPauseHotkey.Modifiers, ResultSettings.ReplayPauseHotkey.VirtualKey) ||
            ResultSettings.RecordHotkey.Matches(ResultSettings.EmergencyStopHotkey.Modifiers, ResultSettings.EmergencyStopHotkey.VirtualKey) ||
            ResultSettings.ReplayPauseHotkey.Matches(ResultSettings.EmergencyStopHotkey.Modifiers, ResultSettings.EmergencyStopHotkey.VirtualKey))
        {
            MessageBox.Show(this, "三个全局热键不能重复，请修改后再保存。", "热键冲突", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(SampleIntervalBox.Text.Trim(), out var intervalMs) || intervalMs < 4 || intervalMs > 200)
        {
            MessageBox.Show(this, "移动采样间隔需在 4 ~ 200 ms 之间。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(MinDistanceBox.Text.Trim(), out var minDist) || minDist < 0 || minDist > 50)
        {
            MessageBox.Show(this, "最小移动距离需在 0 ~ 50 px 之间。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(CountdownSecBox.Text.Trim(), out var cdSec) || cdSec < 0 || cdSec > 15)
        {
            MessageBox.Show(this, "录制倒计时需在 0 ~ 15 秒之间。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(MaxQueueBox.Text.Trim(), out var maxQueue) || maxQueue < 1 || maxQueue > 50)
        {
            MessageBox.Show(this, "最大排队深度需在 1 ~ 50 之间。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ResultSettings.AllowF12EmergencyStopDuringRun = AllowF12Check.IsChecked == true;
        ResultSettings.AllowEscEmergencyStopDuringRun = AllowEscCheck.IsChecked == true;
        ResultSettings.MouseSampleIntervalMs = intervalMs;
        ResultSettings.MouseMinDistancePx = minDist;
        ResultSettings.RecordCountdownSeconds = cdSec;
        ResultSettings.MinimizeMainWindowOnRecord = MinimizeOnRecordCheck.IsChecked == true;
        ResultSettings.ShowFloatingOverlayHud = ShowHudCheck.IsChecked == true;
        ResultSettings.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;
        ResultSettings.ShowTrayNotifications = TrayNotifyCheck.IsChecked == true;
        ResultSettings.MaxPendingScheduleQueue = maxQueue;

        var policyTag = (ConflictPolicyCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Queue";
        ResultSettings.ScheduleConflictPolicy = Enum.Parse<ConflictPolicy>(policyTag);

        DialogResult = true;
        Close();
    }
}
