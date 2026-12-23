using System.Diagnostics;
using System.Threading.Channels;
using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.Core.Recording;

public sealed class RecordingSettings
{
    public RecordingMode Mode { get; init; } = RecordingMode.FullTrajectory;
    public int MouseSampleIntervalMs { get; init; } = 16;
    public int MouseMinDistancePx { get; init; } = 2;
    public IReadOnlyList<HotkeyBinding> ExcludedHotkeys { get; init; } = [];
    public bool ExcludeF12Key { get; init; } = true;
    public bool ExcludeEscKey { get; init; } = false;
}

public sealed class InputRecorder : IDisposable
{
    private const int InitialStrayReleaseGraceMs = 150;
    private const int TrailingSelfMoveTrimWindowMs = 1500;

    private sealed record CapturedEntry(MacroStep Step, bool IsSelfProcess);

    private readonly IInputHookSource _hookSource;
    private readonly IScreenMetricsProvider _screenMetrics;
    private readonly double _ticksToMs;
    private readonly Lock _stateGate = new();

    private Channel<RawInputEvent>? _channel;
    private Task? _consumerTask;
    private RecordingSettings _settings = new();
    private readonly List<CapturedEntry> _entries = [];
    private VirtualScreenRect _startScreen;
    private DateTimeOffset _startedAt;
    private long _startTimestampTicks;
    private long _lastRecordedTicks;
    private long _lastMoveTicks;
    private int? _lastMoveX;
    private int? _lastMoveY;
    private readonly HashSet<ushort> _recordedDownKeys = [];
    private readonly HashSet<MouseButtonKind> _recordedDownButtons = [];
    private readonly HashSet<ushort> _swallowedHotkeys = [];
    private volatile bool _isRecording;
    private bool _disposed;

    public bool IsRecording => _isRecording;
    public event Action<int, long>? ProgressUpdated;

    public InputRecorder(
        IInputHookSource hookSource,
        IScreenMetricsProvider screenMetrics,
        long? timestampFrequency = null)
    {
        _hookSource = hookSource;
        _screenMetrics = screenMetrics;
        var freq = timestampFrequency ?? Stopwatch.Frequency;
        _ticksToMs = 1000.0 / Math.Max(1L, freq);
    }

    public void Start(RecordingSettings settings, long? startTimestampTicks = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_stateGate)
        {
            if (_isRecording)
            {
                throw new InvalidOperationException("录制器已在运行中。");
            }

            _settings = settings;
            _entries.Clear();
            _recordedDownKeys.Clear();
            _recordedDownButtons.Clear();
            _swallowedHotkeys.Clear();
            _startScreen = _screenMetrics.GetVirtualScreen();
            _startedAt = DateTimeOffset.Now;
            _startTimestampTicks = startTimestampTicks ?? Stopwatch.GetTimestamp();
            _lastRecordedTicks = 0;
            _lastMoveTicks = 0;
            _lastMoveX = null;
            _lastMoveY = null;

            _channel = Channel.CreateUnbounded<RawInputEvent>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            _isRecording = true;
            _consumerTask = Task.Run(() => ConsumeLoopAsync(_channel.Reader));
            _hookSource.InputReceived += OnRawInputReceived;

            try
            {
                _hookSource.Start(captureMouse: true, captureKeyboard: true);
            }
            catch
            {
                _hookSource.InputReceived -= OnRawInputReceived;
                _isRecording = false;
                _channel.Writer.TryComplete();
                throw;
            }
        }
    }

    public async Task<MacroScript> StopAsync(bool trimTrailingSelfClicks = true, string? scriptName = null)
    {
        Task? consumerToWait;

        lock (_stateGate)
        {
            if (!_isRecording)
            {
                return new MacroScript
                {
                    Name = scriptName ?? $"录制脚本 {DateTime.Now:MM-dd HH:mm:ss}",
                    RecordingMode = _settings.Mode,
                    RecordedScreen = _startScreen.IsValid ? _startScreen : _screenMetrics.GetVirtualScreen()
                };
            }

            _isRecording = false;
            _hookSource.InputReceived -= OnRawInputReceived;
            _hookSource.Stop();
            _channel?.Writer.TryComplete();
            consumerToWait = _consumerTask;
        }

        if (consumerToWait is not null)
        {
            await consumerToWait.ConfigureAwait(false);
        }

        lock (_stateGate)
        {
            var entries = new List<CapturedEntry>(_entries);
            if (trimTrailingSelfClicks)
            {
                TrimTrailingSelfProcessClicks(entries);
            }

            var steps = entries.Select(e => e.Step).ToList();
            if (steps.Count > 0)
            {
                steps[0].DelayMs = 0;
            }

            var now = DateTimeOffset.Now;
            return new MacroScript
            {
                SchemaVersion = MacroScript.CurrentSchemaVersion,
                Id = Guid.NewGuid().ToString("N"),
                Name = string.IsNullOrWhiteSpace(scriptName)
                    ? $"录制脚本 {_startedAt:MM-dd HH:mm:ss}"
                    : scriptName.Trim(),
                Description = $"录制于 {_startedAt:yyyy-MM-dd HH:mm:ss}，共 {steps.Count} 步",
                CreatedAt = _startedAt,
                UpdatedAt = now,
                RecordingMode = _settings.Mode,
                RecordedScreen = _startScreen,
                Steps = steps
            };
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_isRecording)
        {
            _isRecording = false;
            _hookSource.InputReceived -= OnRawInputReceived;
            _hookSource.Stop();
            _channel?.Writer.TryComplete();
        }
    }

    private void OnRawInputReceived(RawInputEvent evt)
    {
        if (!_isRecording)
        {
            return;
        }

        _channel?.Writer.TryWrite(evt);
    }

    private async Task ConsumeLoopAsync(ChannelReader<RawInputEvent> reader)
    {
        await foreach (var evt in reader.ReadAllAsync().ConfigureAwait(false))
        {
            ProcessRawEvent(evt);
        }
    }

    private void ProcessRawEvent(RawInputEvent evt)
    {
        if (evt.IsInjected)
        {
            return;
        }

        var sinceStartMs = Math.Max(0, (int)Math.Round((evt.TimestampTicks - _startTimestampTicks) * _ticksToMs));

        // Handle control hotkeys cleanly (swallow both Down and matching Up)
        if (evt.Action is MacroActionType.KeyDown or MacroActionType.KeyUp)
        {
            if (IsControlHotkeyEvent(evt))
            {
                if (evt.Action == MacroActionType.KeyDown)
                {
                    _swallowedHotkeys.Add(evt.VirtualKey);
                }
                else
                {
                    _swallowedHotkeys.Remove(evt.VirtualKey);
                }

                return;
            }

            if (evt.Action == MacroActionType.KeyUp && _swallowedHotkeys.Remove(evt.VirtualKey))
            {
                return;
            }

            if (evt.Action == MacroActionType.KeyUp &&
                sinceStartMs <= InitialStrayReleaseGraceMs &&
                !_recordedDownKeys.Contains(evt.VirtualKey))
            {
                return;
            }

            if (evt.Action == MacroActionType.KeyDown)
            {
                _recordedDownKeys.Add(evt.VirtualKey);
            }
            else
            {
                _recordedDownKeys.Remove(evt.VirtualKey);
            }
        }
        else if (evt.Action == MacroActionType.MouseUp && evt.Button.HasValue)
        {
            if (sinceStartMs <= InitialStrayReleaseGraceMs &&
                !_recordedDownButtons.Contains(evt.Button.Value))
            {
                return;
            }

            _recordedDownButtons.Remove(evt.Button.Value);
        }
        else if (evt.Action == MacroActionType.MouseDown && evt.Button.HasValue)
        {
            _recordedDownButtons.Add(evt.Button.Value);
        }

        // Trajectory sampling filter for MouseMove
        if (evt.Action == MacroActionType.MouseMove)
        {
            if (_settings.Mode == RecordingMode.ClicksAndKeysOnly)
            {
                return;
            }

            if (_lastMoveX.HasValue && _lastMoveY.HasValue)
            {
                var moveElapsedMs = (evt.TimestampTicks - _lastMoveTicks) * _ticksToMs;
                long dx = evt.X - _lastMoveX.Value;
                long dy = evt.Y - _lastMoveY.Value;
                var distSq = dx * dx + dy * dy;
                var minDistSq = (long)_settings.MouseMinDistancePx * _settings.MouseMinDistancePx;

                if (moveElapsedMs < _settings.MouseSampleIntervalMs || distSq < minDistSq)
                {
                    return;
                }
            }

            _lastMoveTicks = evt.TimestampTicks;
            _lastMoveX = evt.X;
            _lastMoveY = evt.Y;
        }
        else if (evt.Action is MacroActionType.MouseDown or MacroActionType.MouseUp or MacroActionType.MouseWheel or MacroActionType.MouseHWheel)
        {
            _lastMoveTicks = evt.TimestampTicks;
            _lastMoveX = evt.X;
            _lastMoveY = evt.Y;
        }

        var delayMs = _lastRecordedTicks == 0
            ? 0
            : Math.Max(0, (int)Math.Round((evt.TimestampTicks - _lastRecordedTicks) * _ticksToMs));

        _lastRecordedTicks = evt.TimestampTicks;

        var step = new MacroStep
        {
            DelayMs = delayMs,
            Action = evt.Action,
            X = evt.Action is MacroActionType.MouseMove or MacroActionType.MouseDown or MacroActionType.MouseUp or MacroActionType.MouseWheel or MacroActionType.MouseHWheel
                ? evt.X
                : null,
            Y = evt.Action is MacroActionType.MouseMove or MacroActionType.MouseDown or MacroActionType.MouseUp or MacroActionType.MouseWheel or MacroActionType.MouseHWheel
                ? evt.Y
                : null,
            Button = evt.Button,
            WheelDelta = evt.Action is MacroActionType.MouseWheel or MacroActionType.MouseHWheel ? evt.WheelDelta : null,
            VirtualKey = evt.Action is MacroActionType.KeyDown or MacroActionType.KeyUp ? evt.VirtualKey : null,
            ScanCode = evt.Action is MacroActionType.KeyDown or MacroActionType.KeyUp ? evt.ScanCode : null,
            IsExtendedKey = evt.IsExtendedKey
        };

        int count;
        lock (_stateGate)
        {
            _entries.Add(new CapturedEntry(step, evt.TargetBelongsToCurrentProcess));
            count = _entries.Count;
        }

        ProgressUpdated?.Invoke(count, sinceStartMs);
    }

    private bool IsControlHotkeyEvent(RawInputEvent evt)
    {
        if (_settings.ExcludeF12Key && evt.VirtualKey == Win32Interop.VK_F12)
        {
            return true;
        }

        if (_settings.ExcludeEscKey && evt.VirtualKey == Win32Interop.VK_ESCAPE)
        {
            return true;
        }

        foreach (var hotkey in _settings.ExcludedHotkeys)
        {
            if (hotkey.VirtualKey != 0 && hotkey.Matches(evt.ActiveModifiers, evt.VirtualKey))
            {
                return true;
            }
        }

        return false;
    }

    private static void TrimTrailingSelfProcessClicks(List<CapturedEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var lastNonMoveIndex = entries.Count - 1;
        while (lastNonMoveIndex >= 0 && entries[lastNonMoveIndex].Step.Action == MacroActionType.MouseMove)
        {
            lastNonMoveIndex--;
        }

        if (lastNonMoveIndex < 0 || !entries[lastNonMoveIndex].IsSelfProcess)
        {
            return;
        }

        // Remove trailing moves after the self-click and the self-click MouseUp/MouseDown actions
        var cutIndex = lastNonMoveIndex;
        while (cutIndex > 0 && entries[cutIndex - 1].IsSelfProcess &&
               entries[cutIndex - 1].Step.Action is MacroActionType.MouseDown or MacroActionType.MouseUp)
        {
            cutIndex--;
        }

        // Also remove the mouse trajectory leading directly into clicking our "Stop" button (up to 1.5s)
        var accumulatedLeadMs = 0;
        while (cutIndex > 0 && entries[cutIndex - 1].Step.Action == MacroActionType.MouseMove)
        {
            accumulatedLeadMs += entries[cutIndex - 1].Step.DelayMs;
            if (accumulatedLeadMs > TrailingSelfMoveTrimWindowMs)
            {
                break;
            }

            cutIndex--;
        }

        entries.RemoveRange(cutIndex, entries.Count - cutIndex);
    }
}
