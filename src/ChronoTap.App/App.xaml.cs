using System.Windows;
using Microsoft.Win32;
using ChronoTap.App.Services;
using ChronoTap.App.ViewModels;
using ChronoTap.Core.Coordination;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;
using ChronoTap.Core.Storage;

namespace ChronoTap.App;

public partial class App : Application
{
    static App()
    {
        try
        {
            Win32Interop.SetProcessDpiAwarenessContext(Win32Interop.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Ignore on older OS builds
        }
    }

    private SingleInstanceService? _singleInstance;
    private Win32HookThread? _hookThread;
    private AutomationCoordinator? _coordinator;
    private MainViewModel? _mainViewModel;
    private TrayService? _trayService;
    private MainWindow? _mainWindow;
    private bool _isExplicitExit;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquirePrimaryInstance())
        {
            Shutdown(0);
            return;
        }

        var paths = new DataPathResolver();
        var scriptRepo = new JsonScriptRepository(paths);
        var stateStore = new JsonStateStore(paths);

        DispatcherUnhandledException += (_, args) =>
        {
            stateStore.WriteDiagnosticLog("FATAL", "UI 线程未捕获异常", args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                stateStore.WriteDiagnosticLog("FATAL", "后台线程未捕获异常", ex);
            }
        };

        _hookThread = new Win32HookThread();
        var injector = new Win32InputInjector();
        var screenMetrics = new Win32ScreenMetricsProvider();
        var systemEnv = new Win32SystemEnvironment();

        _coordinator = new AutomationCoordinator(
            _hookThread,
            injector,
            screenMetrics,
            systemEnv,
            scriptRepo,
            stateStore);

        _mainViewModel = new MainViewModel(_coordinator, scriptRepo, paths, screenMetrics, systemEnv);

        _trayService = new TrayService();
        _trayService.ShowWindowRequested += () => Dispatcher.BeginInvoke(BringMainWindowToFront);
        _trayService.ToggleRecordRequested += () => Dispatcher.BeginInvoke(async () =>
            await _mainViewModel.ToggleRecordAsync(initiatedByUiButton: false));
        _trayService.ToggleReplayPauseRequested += () => Dispatcher.BeginInvoke(async () =>
            await _mainViewModel.ToggleReplayPauseAsync(ExecutionSource.Manual));
        _trayService.EmergencyStopRequested += () => Dispatcher.BeginInvoke(async () =>
            await _mainViewModel.EmergencyStopAsync());
        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(RequestExplicitExit);

        _coordinator.StateChanged += state => Dispatcher.BeginInvoke(() => _trayService?.UpdateState(state));
        _coordinator.NotificationRequested += note => Dispatcher.BeginInvoke(() =>
        {
            if (_coordinator.Settings.ShowTrayNotifications)
            {
                _trayService?.ShowBalloon(note.Title, note.Message, note.IsWarning);
            }
        });

        _singleInstance.ActivateWindowRequested += () => Dispatcher.BeginInvoke(BringMainWindowToFront);

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.TimeChanged += OnSystemTimeChanged;

        _mainWindow = new MainWindow(_mainViewModel, _trayService, RequestExplicitExit);
        MainWindow = _mainWindow;
        _mainWindow.Show();

        _coordinator.StartScheduler();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _coordinator?.NotifySystemClockOrPowerChanged();
        }
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e)
    {
        _coordinator?.NotifySystemClockOrPowerChanged();
    }

    private void BringMainWindowToFront()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    public async void RequestExplicitExit()
    {
        if (_isExplicitExit)
        {
            return;
        }

        if (_mainWindow is not null && !_mainWindow.ConfirmSaveBeforeExit())
        {
            return;
        }

        _isExplicitExit = true;

        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.TimeChanged -= OnSystemTimeChanged;

        if (_coordinator is not null)
        {
            await _coordinator.EmergencyStopAsync();
            await _coordinator.StopSchedulerAsync();
        }

        _mainWindow?.PrepareForceClose();
        _mainWindow?.Close();

        _mainViewModel?.Dispose();
        _trayService?.Dispose();
        _coordinator?.Dispose();
        _hookThread?.Dispose();
        _singleInstance?.Dispose();

        Shutdown(0);
    }
}
