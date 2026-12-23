using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ChronoTap.App.Services;
using ChronoTap.App.ViewModels;
using ChronoTap.App.Views;
using ChronoTap.Core.Models;

namespace ChronoTap.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly TrayService _trayService;
    private readonly Action _requestAppExit;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private OverlayWindow? _overlayWindow;
    private bool _forceClose;
    private bool _suppressSelectionChange;
    private bool _minimizedForRecord;

    public MainWindow(MainViewModel viewModel, TrayService trayService, Action requestAppExit)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _trayService = trayService;
        _requestAppExit = requestAppExit;
        DataContext = _viewModel;

        SyncComboSelectionsFromViewModel();

        _viewModel.ScrollToStepRequested += OnScrollToStepRequested;
        _viewModel.SettingsUpdated += ApplyHotkeys;
        _viewModel.Coordinator.StateChanged += OnCoordinatorStateChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hotkeyService.Attach(this);
        _hotkeyService.RecordHotkeyPressed += () => Dispatcher.BeginInvoke(async () =>
            await _viewModel.ToggleRecordAsync(initiatedByUiButton: false));
        _hotkeyService.ReplayPauseHotkeyPressed += () => Dispatcher.BeginInvoke(async () =>
            await _viewModel.ToggleReplayPauseAsync(ExecutionSource.Hotkey));
        _hotkeyService.EmergencyStopHotkeyPressed += () => Dispatcher.BeginInvoke(async () =>
            await _viewModel.EmergencyStopAsync());

        ApplyHotkeys(_viewModel.Coordinator.Settings);
    }

    public void PrepareForceClose() => _forceClose = true;

    public bool ConfirmSaveBeforeExit()
    {
        if (!_viewModel.HasUnsavedChanges)
        {
            return true;
        }

        var result = MessageBox.Show(
            this,
            $"脚本“{_viewModel.WorkingScriptName}”有未保存的编辑修改，是否先保存？",
            "未保存更改",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Cancel)
        {
            return false;
        }

        if (result == MessageBoxResult.Yes)
        {
            _viewModel.SaveCurrentScript();
        }

        return true;
    }

    private void ApplyHotkeys(AppSettings settings)
    {
        var warnings = _hotkeyService.ApplySettings(settings);
        _viewModel.HotkeyWarningBanner = warnings.Count > 0 ? string.Join(" ", warnings) : string.Empty;
    }

    private void SyncComboSelectionsFromViewModel()
    {
        SelectComboByTag(RecordingModeCombo, _viewModel.SelectedRecordingMode.ToString());
        SelectComboByTag(CoordModeCombo, _viewModel.SelectedCoordinateMode.ToString());
    }

    private void OnCoordinatorStateChanged(AutomationState state)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var settings = _viewModel.Coordinator.Settings;

            if (state != AutomationState.Idle && settings.ShowFloatingOverlayHud)
            {
                _overlayWindow ??= new OverlayWindow(_viewModel);
                if (!_overlayWindow.IsVisible)
                {
                    _overlayWindow.Show();
                }
            }
            else if (_overlayWindow is not null && _overlayWindow.IsVisible)
            {
                _overlayWindow.Hide();
            }

            if (state == AutomationState.Recording && settings.MinimizeMainWindowOnRecord && WindowState != WindowState.Minimized)
            {
                _minimizedForRecord = true;
                WindowState = WindowState.Minimized;
            }
            else if (state == AutomationState.Idle && _minimizedForRecord)
            {
                _minimizedForRecord = false;
                if (IsVisible && WindowState == WindowState.Minimized)
                {
                    WindowState = WindowState.Normal;
                    Activate();
                }
            }
        });
    }

    private void OnScrollToStepRequested(int stepIndex)
    {
        if (stepIndex >= 0 && stepIndex < StepsGrid.Items.Count)
        {
            StepsGrid.ScrollIntoView(StepsGrid.Items[stepIndex]);
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_forceClose)
        {
            _overlayWindow?.Close();
            _hotkeyService.Dispose();
            _viewModel.Coordinator.StateChanged -= OnCoordinatorStateChanged;
            return;
        }

        if (_viewModel.Coordinator.Settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            if (_viewModel.Coordinator.Settings.ShowTrayNotifications)
            {
                _trayService.ShowBalloon("ChronoTap 已最小化到托盘", "后台将继续监听全局热键与定时重放任务，双击托盘图标可恢复窗口。");
            }
        }
        else
        {
            e.Cancel = true;
            _requestAppExit();
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.S && _viewModel.HasUnsavedChanges)
            {
                _viewModel.SaveCurrentScript();
                e.Handled = true;
            }
            else if (e.Key == Key.Z && _viewModel.CanUndo && Keyboard.FocusedElement is not TextBox)
            {
                _viewModel.Undo();
                e.Handled = true;
            }
            else if (e.Key == Key.Y && _viewModel.CanRedo && Keyboard.FocusedElement is not TextBox)
            {
                _viewModel.Redo();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Delete && StepsGrid.IsKeyboardFocusWithin && Keyboard.FocusedElement is not TextBox)
        {
            DeleteSelectedStepsInternal();
            e.Handled = true;
        }
    }

    // Header Actions
    private async void OnRecordClick(object sender, RoutedEventArgs e) =>
        await _viewModel.ToggleRecordAsync(initiatedByUiButton: true);

    private async void OnReplayClick(object sender, RoutedEventArgs e) =>
        await _viewModel.ToggleReplayPauseAsync(ExecutionSource.Manual);

    private async void OnEmergencyStopClick(object sender, RoutedEventArgs e) =>
        await _viewModel.EmergencyStopAsync();

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialog(
            _viewModel.Coordinator.Settings,
            _viewModel.Paths.RootDirectory,
            _viewModel.IsAdmin)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true)
        {
            _viewModel.ApplySettings(dlg.ResultSettings);
            SyncComboSelectionsFromViewModel();
        }
        else if (dlg.RequestedElevationRestart)
        {
            _requestAppExit();
        }
    }

    private void OnElevateQuickClick(object sender, RoutedEventArgs e)
    {
        if (PrivilegeHelper.TryRestartAsAdministrator())
        {
            _requestAppExit();
        }
    }

    // Script Library Actions
    private void OnScriptSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChange)
        {
            return;
        }

        var next = ScriptListBox.SelectedItem as ScriptListItemViewModel;
        if (next == _viewModel.SelectedScriptItem)
        {
            return;
        }

        if (_viewModel.HasUnsavedChanges)
        {
            var answer = MessageBox.Show(
                this,
                $"当前脚本“{_viewModel.WorkingScriptName}”有未保存的修改，切换前是否保存？",
                "未保存提示",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Cancel)
            {
                _suppressSelectionChange = true;
                ScriptListBox.SelectedItem = _viewModel.SelectedScriptItem;
                _suppressSelectionChange = false;
                return;
            }

            if (answer == MessageBoxResult.Yes)
            {
                _viewModel.SaveCurrentScript();
            }
        }

        _viewModel.SelectedScriptItem = next;
    }

    private void OnNewScriptClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmSwitchIfDirty()) return;
        _viewModel.CreateBlankScript();
    }

    private void OnSaveScriptClick(object sender, RoutedEventArgs e) => _viewModel.SaveCurrentScript();

    private void OnRenameScriptClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.WorkingScript is null) return;
        var prompt = new InputPromptDialog("重命名脚本", "请输入新的脚本名称：", _viewModel.WorkingScriptName) { Owner = this };
        if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.InputText))
        {
            _viewModel.RenameCurrentScript(prompt.InputText);
        }
    }

    private void OnDuplicateScriptClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmSwitchIfDirty()) return;
        _viewModel.DuplicateCurrentScript();
    }

    private void OnDeleteScriptClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.WorkingScript is null) return;
        var res = MessageBox.Show(
            this,
            $"确定永久删除脚本“{_viewModel.WorkingScriptName}”吗？",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
        {
            _viewModel.DeleteCurrentScript();
        }
    }

    private void OnImportScriptClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmSwitchIfDirty()) return;
        var dlg = new OpenFileDialog
        {
            Title = "导入 JSON 操作脚本",
            Filter = "JSON 脚本 (*.json)|*.json|所有文件 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                _viewModel.ImportScript(dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"导入脚本失败：{ex.Message}", "导入错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnExportScriptClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.WorkingScript is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "导出 JSON 操作脚本",
            Filter = "JSON 脚本 (*.json)|*.json",
            FileName = $"{_viewModel.WorkingScriptName}.json"
        };

        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                _viewModel.ExportCurrentScript(dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"导出失败：{ex.Message}", "导出错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    // Visual Step Editor Actions
    private void OnInsertStepClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsEditingEnabled) return;
        var dlg = new StepEditDialog { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultSteps.Count > 0)
        {
            _viewModel.InsertSteps(dlg.ResultSteps, insertAfterSelection: true);
        }
    }

    private void OnEditStepClick(object sender, RoutedEventArgs e) => EditSelectedStep();

    private void OnStepsGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only open full edit dialog when double-clicking read-only columns (not inline editable DelayMs/Note)
        if (StepsGrid.CurrentColumn is not null && StepsGrid.CurrentColumn.IsReadOnly)
        {
            EditSelectedStep();
        }
    }

    private void EditSelectedStep()
    {
        if (!_viewModel.IsEditingEnabled || _viewModel.SelectedStep is null) return;
        var target = _viewModel.SelectedStep;
        var dlg = new StepEditDialog(target.Model) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultSteps.Count > 0)
        {
            _viewModel.ReplaceStep(target, dlg.ResultSteps[0]);
        }
    }

    private void OnPickCoordForSelectedStepClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsEditingEnabled || _viewModel.SelectedStep is null) return;
        var picker = new CoordinatePickerWindow();
        if (picker.ShowDialog() == true)
        {
            _viewModel.UpdateSelectedStepCoordinates(picker.PickedX, picker.PickedY);
        }
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => _viewModel.MoveSelectedStep(-1);
    private void OnMoveDownClick(object sender, RoutedEventArgs e) => _viewModel.MoveSelectedStep(1);
    private void OnDeleteStepsClick(object sender, RoutedEventArgs e) => DeleteSelectedStepsInternal();
    private void OnUndoClick(object sender, RoutedEventArgs e) => _viewModel.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => _viewModel.Redo();
    private void OnThinMovesClick(object sender, RoutedEventArgs e) => _viewModel.CompressTrajectory(removeAllMoves: false);
    private void OnStripAllMovesClick(object sender, RoutedEventArgs e) => _viewModel.CompressTrajectory(removeAllMoves: true);

    private void OnScaleDelaysClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsEditingEnabled) return;
        var prompt = new InputPromptDialog("批量缩放等待延迟", "请输入缩放倍率（例如 0.5 表示加快一倍，1.5 表示放慢 50%）：", "0.5")
        {
            Owner = this
        };

        if (prompt.ShowDialog() == true &&
            double.TryParse(prompt.InputText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) &&
            factor >= 0.05 && factor <= 20.0)
        {
            _viewModel.ScaleAllDelays(factor);
        }
    }

    private void DeleteSelectedStepsInternal()
    {
        if (!_viewModel.IsEditingEnabled) return;
        var selected = StepsGrid.SelectedItems.OfType<StepItemViewModel>().ToList();
        if (selected.Count > 0)
        {
            _viewModel.DeleteSteps(selected);
        }
    }

    private void OnRecordingModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if ((RecordingModeCombo.SelectedItem as ComboBoxItem)?.Tag is string tag &&
            Enum.TryParse<RecordingMode>(tag, out var mode))
        {
            _viewModel.SelectedRecordingMode = mode;
        }
    }

    private void OnCoordModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if ((CoordModeCombo.SelectedItem as ComboBoxItem)?.Tag is string tag &&
            Enum.TryParse<CoordinateMode>(tag, out var mode))
        {
            _viewModel.SelectedCoordinateMode = mode;
        }
    }

    // Schedule Tab Actions
    private void OnAddScheduleClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.AllScripts.Count == 0)
        {
            MessageBox.Show(this, "请先录制或新建至少一个脚本，再创建定时重放任务。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new ScheduleEditDialog(
            _viewModel.AllScripts,
            existing: null,
            defaultScriptId: _viewModel.WorkingScript?.Id,
            defaultReplayOptions: _viewModel.GetCurrentReplayOptions())
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true)
        {
            _viewModel.SaveSchedule(dlg.ResultTask);
        }
    }

    private void OnEditScheduleClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSchedule is null) return;
        var dlg = new ScheduleEditDialog(_viewModel.AllScripts, _viewModel.SelectedSchedule.Model)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true)
        {
            _viewModel.SaveSchedule(dlg.ResultTask);
        }
    }

    private async void OnRunScheduleNowClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSchedule is null) return;
        await _viewModel.RunScheduleNowAsync(_viewModel.SelectedSchedule);
    }

    private void OnDeleteScheduleClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSchedule is null) return;
        var res = MessageBox.Show(
            this,
            $"确定删除定时任务“{_viewModel.SelectedSchedule.Name}”吗？",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
        {
            _viewModel.DeleteSelectedSchedule();
        }
    }

    private void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "确定清空所有历史执行日志吗？", "确认清空", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _viewModel.ClearHistory();
        }
    }

    private bool ConfirmSwitchIfDirty()
    {
        if (!_viewModel.HasUnsavedChanges) return true;
        var res = MessageBox.Show(
            this,
            $"当前脚本“{_viewModel.WorkingScriptName}”尚未保存，是否先保存？",
            "未保存修改",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Cancel) return false;
        if (res == MessageBoxResult.Yes) _viewModel.SaveCurrentScript();
        return true;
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
