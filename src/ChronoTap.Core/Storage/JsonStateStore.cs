using ChronoTap.Core.Models;

namespace ChronoTap.Core.Storage;

public sealed class JsonStateStore
{
    public const int MaxHistoryRecords = 500;

    private sealed class SchedulesEnvelope
    {
        public int SchemaVersion { get; set; } = 1;
        public List<ScheduleTask> Tasks { get; set; } = [];
    }

    private sealed class HistoryEnvelope
    {
        public int SchemaVersion { get; set; } = 1;
        public List<ExecutionRecord> Records { get; set; } = [];
    }

    private readonly DataPathResolver _paths;
    private readonly Lock _gate = new();

    public JsonStateStore(DataPathResolver paths)
    {
        _paths = paths;
    }

    public AppSettings LoadSettings()
    {
        lock (_gate)
        {
            try
            {
                var settings = AtomicFileStore.ReadJson<AppSettings>(_paths.SettingsPath);
                if (settings is not null)
                {
                    settings.MouseSampleIntervalMs = Math.Clamp(settings.MouseSampleIntervalMs, 4, 200);
                    settings.MouseMinDistancePx = Math.Clamp(settings.MouseMinDistancePx, 0, 50);
                    settings.RecordCountdownSeconds = Math.Clamp(settings.RecordCountdownSeconds, 0, 15);
                    settings.MaxPendingScheduleQueue = Math.Clamp(settings.MaxPendingScheduleQueue, 1, 50);
                    settings.DefaultReplayOptions ??= new ReplayOptions();
                    return settings;
                }
            }
            catch
            {
                // Fall back to default settings if corrupt
            }

            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_gate)
        {
            settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
            AtomicFileStore.WriteJson(_paths.SettingsPath, settings);
        }
    }

    public List<ScheduleTask> LoadSchedules()
    {
        lock (_gate)
        {
            try
            {
                var envelope = AtomicFileStore.ReadJson<SchedulesEnvelope>(_paths.SchedulesPath);
                if (envelope?.Tasks is not null)
                {
                    foreach (var task in envelope.Tasks)
                    {
                        task.ReplayOptions ??= new ReplayOptions();
                        task.DaysOfWeek ??= [];
                    }

                    return envelope.Tasks;
                }
            }
            catch
            {
                // Return empty list if corrupt
            }

            return [];
        }
    }

    public void SaveSchedules(IEnumerable<ScheduleTask> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        lock (_gate)
        {
            var envelope = new SchedulesEnvelope
            {
                SchemaVersion = 1,
                Tasks = tasks.Select(t => t.Clone()).ToList()
            };
            AtomicFileStore.WriteJson(_paths.SchedulesPath, envelope);
        }
    }

    public List<ExecutionRecord> LoadHistory()
    {
        lock (_gate)
        {
            try
            {
                var envelope = AtomicFileStore.ReadJson<HistoryEnvelope>(_paths.HistoryPath);
                if (envelope?.Records is not null)
                {
                    return envelope.Records
                        .OrderByDescending(r => r.StartedAt)
                        .Take(MaxHistoryRecords)
                        .ToList();
                }
            }
            catch
            {
                // Return empty list if corrupt
            }

            return [];
        }
    }

    public void AppendHistory(ExecutionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_gate)
        {
            var list = LoadHistory();
            list.Insert(0, record);
            if (list.Count > MaxHistoryRecords)
            {
                list.RemoveRange(MaxHistoryRecords, list.Count - MaxHistoryRecords);
            }

            AtomicFileStore.WriteJson(_paths.HistoryPath, new HistoryEnvelope
            {
                SchemaVersion = 1,
                Records = list
            });
        }
    }

    public void ClearHistory()
    {
        lock (_gate)
        {
            AtomicFileStore.WriteJson(_paths.HistoryPath, new HistoryEnvelope());
        }
    }

    public void WriteDiagnosticLog(string level, string message, Exception? ex = null)
    {
        try
        {
            var fileName = $"app-{DateTime.Now:yyyyMMdd}.log";
            var path = Path.Combine(_paths.LogsDirectory, fileName);
            var line = ex is null
                ? $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}"
                : $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message} | {ex}{Environment.NewLine}";

            lock (_gate)
            {
                Directory.CreateDirectory(_paths.LogsDirectory);
                File.AppendAllText(path, line);
                TrimOldLogs();
            }
        }
        catch
        {
            // Never crash on diagnostic logging
        }
    }

    private void TrimOldLogs()
    {
        var files = Directory.EnumerateFiles(_paths.LogsDirectory, "app-*.log")
            .OrderByDescending(f => f)
            .Skip(14)
            .ToList();

        foreach (var old in files)
        {
            try
            {
                File.Delete(old);
            }
            catch
            {
                // Ignore
            }
        }
    }
}
