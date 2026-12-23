using System.Windows;
using System.Windows.Controls;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.App.Views;

public partial class StepEditDialog : Window
{
    private readonly bool _isEditExisting;

    public List<MacroStep> ResultSteps { get; } = [];

    public StepEditDialog(MacroStep? existingStep = null, string? defaultTemplateTag = null)
    {
        InitializeComponent();

        _isEditExisting = existingStep is not null;
        Title = _isEditExisting ? "编辑步骤" : "插入新步骤";

        ActionCombo.ItemsSource = Enum.GetValues<MacroActionType>();
        MouseButtonCombo.ItemsSource = Enum.GetValues<MouseButtonKind>();
        KeyCombo.ItemsSource = KeyNameResolver.CommonKeys;

        ActionCombo.SelectedItem = MacroActionType.MouseDown;
        MouseButtonCombo.SelectedItem = MouseButtonKind.Left;
        KeyCombo.SelectedIndex = 0;

        if (_isEditExisting && existingStep is not null)
        {
            TemplatePanel.Visibility = Visibility.Collapsed;
            RawActionPanel.Visibility = Visibility.Visible;
            ModifiersPanel.Visibility = Visibility.Collapsed;

            ActionCombo.SelectedItem = existingStep.Action;
            DelayBox.Text = existingStep.DelayMs.ToString();
            NoteBox.Text = existingStep.Note ?? string.Empty;
            XBox.Text = (existingStep.X ?? 0).ToString();
            YBox.Text = (existingStep.Y ?? 0).ToString();
            MouseButtonCombo.SelectedItem = existingStep.Button ?? MouseButtonKind.Left;
            WheelBox.Text = (existingStep.WheelDelta ?? 120).ToString();
            TextInputBox.Text = existingStep.Text ?? string.Empty;

            if (existingStep.VirtualKey.HasValue)
            {
                var found = KeyNameResolver.CommonKeys.FirstOrDefault(k => k.VirtualKey == existingStep.VirtualKey.Value);
                if (found.VirtualKey != 0)
                {
                    KeyCombo.SelectedValue = found.VirtualKey;
                }
            }
        }
        else
        {
            TemplatePanel.Visibility = Visibility.Visible;
            if (!string.IsNullOrEmpty(defaultTemplateTag))
            {
                foreach (ComboBoxItem item in TemplateCombo.Items)
                {
                    if (Equals(item.Tag, defaultTemplateTag))
                    {
                        TemplateCombo.SelectedItem = item;
                        break;
                    }
                }
            }
        }

        UpdateFieldVisibility();
    }

    private string CurrentModeTag =>
        _isEditExisting
            ? "RawStep"
            : (TemplateCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Click";

    private void OnTemplateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateFieldVisibility();
        }
    }

    private void OnRawActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateFieldVisibility();
        }
    }

    private void UpdateFieldVisibility()
    {
        var mode = CurrentModeTag;
        RawActionPanel.Visibility = mode == "RawStep" ? Visibility.Visible : Visibility.Collapsed;
        ModifiersPanel.Visibility = mode == "KeyCombo" ? Visibility.Visible : Visibility.Collapsed;

        switch (mode)
        {
            case "Click":
            case "DoubleClick":
                MousePanel.Visibility = Visibility.Visible;
                MouseButtonPanel.Visibility = Visibility.Visible;
                WheelPanel.Visibility = Visibility.Collapsed;
                KeyboardPanel.Visibility = Visibility.Collapsed;
                TextPanel.Visibility = Visibility.Collapsed;
                break;

            case "KeyCombo":
                MousePanel.Visibility = Visibility.Collapsed;
                KeyboardPanel.Visibility = Visibility.Visible;
                TextPanel.Visibility = Visibility.Collapsed;
                break;

            case "TextInput":
                MousePanel.Visibility = Visibility.Collapsed;
                KeyboardPanel.Visibility = Visibility.Collapsed;
                TextPanel.Visibility = Visibility.Visible;
                break;

            case "Wait":
                MousePanel.Visibility = Visibility.Collapsed;
                KeyboardPanel.Visibility = Visibility.Collapsed;
                TextPanel.Visibility = Visibility.Collapsed;
                break;

            default:
            {
                var action = ActionCombo.SelectedItem is MacroActionType a ? a : MacroActionType.Wait;
                var isMouse = action is MacroActionType.MouseMove or MacroActionType.MouseDown or MacroActionType.MouseUp
                    or MacroActionType.MouseWheel or MacroActionType.MouseHWheel;

                MousePanel.Visibility = isMouse ? Visibility.Visible : Visibility.Collapsed;
                MouseButtonPanel.Visibility = action is MacroActionType.MouseDown or MacroActionType.MouseUp
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                WheelPanel.Visibility = action is MacroActionType.MouseWheel or MacroActionType.MouseHWheel
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                KeyboardPanel.Visibility = action is MacroActionType.KeyDown or MacroActionType.KeyUp
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                TextPanel.Visibility = action == MacroActionType.TextInput
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                break;
            }
        }
    }

    private void OnPickCoordClick(object sender, RoutedEventArgs e)
    {
        var picker = new CoordinatePickerWindow();
        if (picker.ShowDialog() == true)
        {
            XBox.Text = picker.PickedX.ToString();
            YBox.Text = picker.PickedY.ToString();
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(DelayBox.Text.Trim(), out var delayMs) || delayMs < 0)
        {
            MessageBox.Show(this, "等待延迟必须是非负整数 (ms)。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var note = string.IsNullOrWhiteSpace(NoteBox.Text) ? null : NoteBox.Text.Trim();
        var mode = CurrentModeTag;
        ResultSteps.Clear();

        switch (mode)
        {
            case "Click":
            case "DoubleClick":
            {
                if (!TryReadCoords(out var x, out var y)) return;
                var btn = MouseButtonCombo.SelectedItem is MouseButtonKind b ? b : MouseButtonKind.Left;

                ResultSteps.Add(new MacroStep { DelayMs = delayMs, Action = MacroActionType.MouseDown, X = x, Y = y, Button = btn, Note = note });
                ResultSteps.Add(new MacroStep { DelayMs = 35, Action = MacroActionType.MouseUp, X = x, Y = y, Button = btn });

                if (mode == "DoubleClick")
                {
                    ResultSteps.Add(new MacroStep { DelayMs = 60, Action = MacroActionType.MouseDown, X = x, Y = y, Button = btn });
                    ResultSteps.Add(new MacroStep { DelayMs = 35, Action = MacroActionType.MouseUp, X = x, Y = y, Button = btn });
                }

                break;
            }

            case "KeyCombo":
            {
                if (KeyCombo.SelectedItem is not KeyOption keyOpt)
                {
                    MessageBox.Show(this, "请选择主按键。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var modKeys = new List<(ushort Vk, bool Ext)>();
                if (ModCtrlCheck.IsChecked == true) modKeys.Add((0xA2, false));
                if (ModAltCheck.IsChecked == true) modKeys.Add((0xA4, false));
                if (ModShiftCheck.IsChecked == true) modKeys.Add((0xA0, false));
                if (ModWinCheck.IsChecked == true) modKeys.Add((0x5B, true));

                var first = true;
                foreach (var (vk, ext) in modKeys)
                {
                    ResultSteps.Add(new MacroStep
                    {
                        DelayMs = first ? delayMs : 15,
                        Action = MacroActionType.KeyDown,
                        VirtualKey = vk,
                        IsExtendedKey = ext,
                        Note = first ? note : null
                    });
                    first = false;
                }

                ResultSteps.Add(new MacroStep
                {
                    DelayMs = first ? delayMs : 20,
                    Action = MacroActionType.KeyDown,
                    VirtualKey = keyOpt.VirtualKey,
                    IsExtendedKey = keyOpt.IsExtended,
                    Note = first ? note : null
                });
                ResultSteps.Add(new MacroStep
                {
                    DelayMs = 35,
                    Action = MacroActionType.KeyUp,
                    VirtualKey = keyOpt.VirtualKey,
                    IsExtendedKey = keyOpt.IsExtended
                });

                for (var i = modKeys.Count - 1; i >= 0; i--)
                {
                    ResultSteps.Add(new MacroStep
                    {
                        DelayMs = 15,
                        Action = MacroActionType.KeyUp,
                        VirtualKey = modKeys[i].Vk,
                        IsExtendedKey = modKeys[i].Ext
                    });
                }

                break;
            }

            case "TextInput":
            {
                ResultSteps.Add(new MacroStep
                {
                    DelayMs = delayMs,
                    Action = MacroActionType.TextInput,
                    Text = TextInputBox.Text,
                    Note = note
                });
                break;
            }

            case "Wait":
            {
                ResultSteps.Add(new MacroStep
                {
                    DelayMs = delayMs,
                    Action = MacroActionType.Wait,
                    Note = note
                });
                break;
            }

            default:
            {
                var action = ActionCombo.SelectedItem is MacroActionType a ? a : MacroActionType.Wait;
                var step = new MacroStep { DelayMs = delayMs, Action = action, Note = note };

                if (action is MacroActionType.MouseMove or MacroActionType.MouseDown or MacroActionType.MouseUp
                    or MacroActionType.MouseWheel or MacroActionType.MouseHWheel)
                {
                    if (!TryReadCoords(out var x, out var y)) return;
                    step.X = x;
                    step.Y = y;
                }

                if (action is MacroActionType.MouseDown or MacroActionType.MouseUp)
                {
                    step.Button = MouseButtonCombo.SelectedItem is MouseButtonKind b ? b : MouseButtonKind.Left;
                }

                if (action is MacroActionType.MouseWheel or MacroActionType.MouseHWheel)
                {
                    if (!int.TryParse(WheelBox.Text.Trim(), out var delta) || delta == 0)
                    {
                        MessageBox.Show(this, "请输入非零的滚轮增量整数。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    step.WheelDelta = delta;
                }

                if (action is MacroActionType.KeyDown or MacroActionType.KeyUp)
                {
                    if (KeyCombo.SelectedItem is not KeyOption keyOpt)
                    {
                        MessageBox.Show(this, "请选择按键。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    step.VirtualKey = keyOpt.VirtualKey;
                    step.IsExtendedKey = keyOpt.IsExtended;
                }

                if (action == MacroActionType.TextInput)
                {
                    step.Text = TextInputBox.Text;
                }

                ResultSteps.Add(step);
                break;
            }
        }

        DialogResult = true;
        Close();
    }

    private bool TryReadCoords(out int x, out int y)
    {
        if (!int.TryParse(XBox.Text.Trim(), out x) || !int.TryParse(YBox.Text.Trim(), out y))
        {
            MessageBox.Show(this, "X / Y 坐标必须是整数。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            y = 0;
            return false;
        }

        return true;
    }
}
