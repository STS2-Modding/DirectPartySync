using DirectPartySync.Infrastructure;
using System.Text.Json;
using Godot;

namespace DirectPartySync;

/// <summary>Restores other MODs' settings files from the journal that earlier sync backups carry. Nothing writes such
/// files any more; settings travel by the settings engine.</summary>
internal static class GameplaySettings
{
    private static readonly string Data = OS.GetUserDataDir();
    private static readonly string Configs = Path.Combine(Data, "mod_configs");
    private const string JournalName = "gameplay-settings.json";
    private sealed record Saved(string Id, string? Before);

    private const string LegacyRelicChoice = "RelicRewardChoice";

    private static string ConfigPath(string id)
    {
        if (id.Length is 0 or > 100 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '_' and not '-'))
            throw new InvalidDataException(T("gameplay.error.modId"));
        string path = id == LegacyRelicChoice
            ? Path.Combine(Data, "ModConfig", id + ".json")
            : Path.Combine(Configs, id + ".cfg");
        SafeFiles.CheckPath(Data, path);
        return path;
    }

    private static string? Read(string path)
    {
        if (!File.Exists(path))
            return null;
        if (new FileInfo(path).Length > 256 * 1024)
            throw new InvalidDataException(T("gameplay.error.tooLarge"));
        return File.ReadAllText(path);
    }

    internal static void Restore(string backup, Stack<Action> rollback)
    {
        string journal = Path.Combine(backup, JournalName);
        if (!File.Exists(journal))
            return;
        var entries = JsonSerializer.Deserialize<Saved[]>(File.ReadAllText(journal)) ?? [];
        foreach (var item in entries)
        {
            string path = ConfigPath(item.Id);
            string? current = Read(path);
            rollback.Push(() => Write(path, current));
            Write(path, item.Before);
        }
    }

    private static void Write(string path, string? content)
    {
        if (content == null)
        {
            File.Delete(path);
            return;
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
