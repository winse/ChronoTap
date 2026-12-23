namespace ChronoTap.Core.Storage;

public sealed class DataPathResolver
{
    public string RootDirectory { get; }
    public string ScriptsDirectory { get; }
    public string LogsDirectory { get; }
    public string SettingsPath { get; }
    public string SchedulesPath { get; }
    public string HistoryPath { get; }
    public bool IsPortableMode { get; }

    public DataPathResolver(string? explicitRootDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRootDirectory))
        {
            RootDirectory = explicitRootDirectory;
            IsPortableMode = true;
        }
        else
        {
            var portableDir = Path.Combine(AppContext.BaseDirectory, "Data");
            if (TryEnsureWritable(portableDir))
            {
                RootDirectory = portableDir;
                IsPortableMode = true;
            }
            else
            {
                var fallbackDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ChronoTap",
                    "Data");
                Directory.CreateDirectory(fallbackDir);
                RootDirectory = fallbackDir;
                IsPortableMode = false;
            }
        }

        ScriptsDirectory = Path.Combine(RootDirectory, "Scripts");
        LogsDirectory = Path.Combine(RootDirectory, "Logs");
        SettingsPath = Path.Combine(RootDirectory, "settings.json");
        SchedulesPath = Path.Combine(RootDirectory, "schedules.json");
        HistoryPath = Path.Combine(RootDirectory, "history.json");

        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(ScriptsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }

    private static bool TryEnsureWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probeFile = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}.tmp");
            using (var fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0x2A);
            }

            File.Delete(probeFile);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
