using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ChronoTap.App.ViewModels;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.App.Views;

public partial class OverlayWindow : Window
{
    private readonly MainViewModel _viewModel;

    public OverlayWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - 360;
        Top = workArea.Top + 20;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE);
        var updated = new IntPtr(exStyle.ToInt64() | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TOOLWINDOW);
        Win32Interop.SetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE, updated);
    }

    private void OnDragMove(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private async void OnPauseOrResumeClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.ToggleReplayPauseAsync(ExecutionSource.Manual);
    }

    private async void OnStopClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.State == AutomationState.Recording)
        {
            await _viewModel.ToggleRecordAsync(initiatedByUiButton: true);
        }
        else
        {
            await _viewModel.EmergencyStopAsync();
        }
    }
}
