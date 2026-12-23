using ChronoTap.Core.Models;
using ChronoTap.Core.Storage;

namespace ChronoTap.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ChronoTapTests_{Guid.NewGuid():N}");

    [Fact]
    public void ScriptRepository_SaveExportImport_PreservesUtf8ChineseAndRegeneratesDuplicateId()
    {
        var paths = new DataPathResolver(_tempDir);
        var repo = new JsonScriptRepository(paths);

        var original = new MacroScript
        {
            Name = "每日打卡流程",
            Description = "包含中文说明与坐标",
            Steps =
            [
                new MacroStep { DelayMs = 0, Action = MacroActionType.MouseDown, X = 120, Y = 240, Button = MouseButtonKind.Left, Note = "点击按钮" },
                new MacroStep { DelayMs = 80, Action = MacroActionType.MouseUp, X = 120, Y = 240, Button = MouseButtonKind.Left },
                new MacroStep { DelayMs = 100, Action = MacroActionType.TextInput, Text = "你好 ChronoTap" }
            ]
        };

        repo.Save(original);

        var exportPath = Path.Combine(_tempDir, "exported.json");
        repo.ExportToFile(original, exportPath);

        var rawJson = File.ReadAllText(exportPath);
        Assert.Contains("每日打卡流程", rawJson); // Unescaped readable Chinese
        Assert.Contains("\"MouseDown\"", rawJson); // Human-readable string enum

        var imported = repo.ImportFromFile(exportPath);
        Assert.NotEqual(original.Id, imported.Id);
        Assert.Equal(original.Name, imported.Name);
        Assert.Equal(3, imported.Steps.Count);
        Assert.Equal("你好 ChronoTap", imported.Steps[2].Text);
    }

    [Fact]
    public void ScriptRepository_ImportInvalidJsonOrNegativeDelay_ThrowsInvalidDataException()
    {
        var paths = new DataPathResolver(_tempDir);
        var repo = new JsonScriptRepository(paths);

        var badJsonPath = Path.Combine(_tempDir, "bad.json");
        File.WriteAllText(badJsonPath, "{ not valid json");
        Assert.Throws<InvalidDataException>(() => repo.ImportFromFile(badJsonPath));

        var badStepPath = Path.Combine(_tempDir, "bad_step.json");
        File.WriteAllText(badStepPath, """{"SchemaVersion":1,"Name":"Bad","Steps":[{"DelayMs":-5,"Action":"Wait"}]}""");
        Assert.Throws<InvalidDataException>(() => repo.ImportFromFile(badStepPath));
    }

    [Fact]
    public void StateStore_HistoryRollingCap_NeverExceedsMaxHistoryRecords()
    {
        var paths = new DataPathResolver(_tempDir);
        var store = new JsonStateStore(paths);

        for (var i = 0; i < 515; i++)
        {
            store.AppendHistory(new ExecutionRecord
            {
                StartedAt = DateTimeOffset.Now.AddSeconds(i),
                FinishedAt = DateTimeOffset.Now.AddSeconds(i + 1),
                ScriptName = $"Script-{i}",
                Outcome = ExecutionOutcome.Completed
            });
        }

        var loaded = store.LoadHistory();
        Assert.Equal(JsonStateStore.MaxHistoryRecords, loaded.Count);
        Assert.Equal("Script-514", loaded[0].ScriptName);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
