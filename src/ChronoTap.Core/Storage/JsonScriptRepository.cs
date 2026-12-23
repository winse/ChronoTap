using System.Text.Json;
using ChronoTap.Core.Models;

namespace ChronoTap.Core.Storage;

public sealed class JsonScriptRepository
{
    private const long MaxImportFileBytes = 25 * 1024 * 1024;
    private readonly DataPathResolver _paths;
    private readonly Lock _gate = new();

    public JsonScriptRepository(DataPathResolver paths)
    {
        _paths = paths;
    }

    public List<MacroScript> LoadAll()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_paths.ScriptsDirectory);
            var scripts = new List<MacroScript>();

            foreach (var file in Directory.EnumerateFiles(_paths.ScriptsDirectory, "*.json"))
            {
                try
                {
                    var script = AtomicFileStore.ReadJson<MacroScript>(file);
                    if (script is not null && TryValidate(script, out _))
                    {
                        NormalizeScript(script);
                        scripts.Add(script);
                    }
                }
                catch
                {
                    // Skip unreadable/corrupt individual files so one bad file doesn't break the whole library
                }
            }

            return scripts.OrderByDescending(s => s.UpdatedAt).ToList();
        }
    }

    public MacroScript? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        lock (_gate)
        {
            var path = GetScriptPath(id);
            if (!File.Exists(path))
            {
                return null;
            }

            var script = AtomicFileStore.ReadJson<MacroScript>(path);
            if (script is null)
            {
                return null;
            }

            NormalizeScript(script);
            return script;
        }
    }

    public void Save(MacroScript script)
    {
        ArgumentNullException.ThrowIfNull(script);

        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(script.Id))
            {
                script.Id = Guid.NewGuid().ToString("N");
            }

            script.SchemaVersion = MacroScript.CurrentSchemaVersion;
            script.UpdatedAt = DateTimeOffset.Now;
            NormalizeScript(script);

            if (!TryValidate(script, out var error))
            {
                throw new InvalidOperationException($"脚本校验失败：{error}");
            }

            var path = GetScriptPath(script.Id);
            AtomicFileStore.WriteJson(path, script);
        }
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        lock (_gate)
        {
            var path = GetScriptPath(id);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
    }

    public MacroScript Duplicate(MacroScript source, string? newName = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        var copy = source.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = string.IsNullOrWhiteSpace(newName) ? $"{source.Name} (副本)" : newName.Trim();
        copy.CreatedAt = DateTimeOffset.Now;
        copy.UpdatedAt = copy.CreatedAt;

        Save(copy);
        return copy;
    }

    public void ExportToFile(MacroScript script, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var copy = script.Clone();
        copy.SchemaVersion = MacroScript.CurrentSchemaVersion;
        NormalizeScript(copy);
        AtomicFileStore.WriteJson(destinationPath, copy);
    }

    public MacroScript ImportFromFile(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var info = new FileInfo(sourcePath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("找不到指定的脚本文件。", sourcePath);
        }

        if (info.Length > MaxImportFileBytes)
        {
            throw new InvalidDataException($"脚本文件超过最大限制 ({MaxImportFileBytes / (1024 * 1024)} MB)。");
        }

        MacroScript? script;
        try
        {
            script = AtomicFileStore.ReadJson<MacroScript>(sourcePath);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"JSON 格式解析失败：{ex.Message}", ex);
        }

        if (script is null)
        {
            throw new InvalidDataException("脚本文件内容为空。");
        }

        if (!TryValidate(script, out var error))
        {
            throw new InvalidDataException($"脚本内容校验失败：{error}");
        }

        lock (_gate)
        {
            // Regenerate ID if empty or colliding with an existing stored script
            if (string.IsNullOrWhiteSpace(script.Id) || File.Exists(GetScriptPath(script.Id)))
            {
                script.Id = Guid.NewGuid().ToString("N");
            }

            if (string.IsNullOrWhiteSpace(script.Name))
            {
                script.Name = Path.GetFileNameWithoutExtension(sourcePath);
            }

            script.UpdatedAt = DateTimeOffset.Now;
            NormalizeScript(script);
            Save(script);
            return script;
        }
    }

    public static bool TryValidate(MacroScript script, out string error)
    {
        if (script.SchemaVersion < 1 || script.SchemaVersion > MacroScript.CurrentSchemaVersion)
        {
            error = $"不支持的脚本版本 SchemaVersion={script.SchemaVersion}。";
            return false;
        }

        if (script.Steps is null)
        {
            error = "步骤集合 Steps 不能为 null。";
            return false;
        }

        for (var i = 0; i < script.Steps.Count; i++)
        {
            var step = script.Steps[i];
            if (step is null)
            {
                error = $"第 {i + 1} 步不能为空。";
                return false;
            }

            if (step.DelayMs < 0)
            {
                error = $"第 {i + 1} 步等待时间 DelayMs 不能为负数。";
                return false;
            }

            if (!Enum.IsDefined(step.Action))
            {
                error = $"第 {i + 1} 步包含未知动作类型。";
                return false;
            }

            if (step.Button is not null && !Enum.IsDefined(step.Button.Value))
            {
                error = $"第 {i + 1} 步包含未知鼠标按键。";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static void NormalizeScript(MacroScript script)
    {
        script.Name = string.IsNullOrWhiteSpace(script.Name) ? "未命名脚本" : script.Name.Trim();
        script.Description ??= string.Empty;
        script.Steps ??= [];

        if (!script.RecordedScreen.IsValid)
        {
            script.RecordedScreen = new VirtualScreenRect(0, 0, 1920, 1080);
        }
    }

    private string GetScriptPath(string id)
    {
        var safeId = SanitizeFileToken(id);
        return Path.Combine(_paths.ScriptsDirectory, $"{safeId}.json");
    }

    private static string SanitizeFileToken(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return chars.Length == 0 ? Guid.NewGuid().ToString("N") : new string(chars);
    }
}
