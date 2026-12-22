using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;

namespace DirectPartySync.Infrastructure;

internal static partial class GameFiles
{
    internal static bool CanRestore => File.Exists(Path.Combine(Work, ActiveBackup));

    /// <summary>Undoes what a crash left half done. Never overwrites what someone else changed.</summary>
    internal static (int Undone, string[] Kept) RecoverInterrupted()
    {
        if (!Directory.Exists(Work)) return (0, []);
        using var held = Journal.Lock(Work);
        return RecoveryUseCase.Recover(Journal.Interrupted(Work).ToArray(), journal => journal.Restore(new GameModList(),
            journal.Status.State == JournalState.Restoring ? journal.Status.Resolution : Resolution.Keep));
    }

    /// <summary>What restoring would find changed since, over every journal that is still to be undone.</summary>
    internal static string[] RestoreConflicts()
    {
        var found = new List<string>();
        var seen = new HashSet<string>();
        for (string? name = Journal.Active(Work); name != null && seen.Add(name);)
        {
            if (Journal.Load(Path.Combine(Work, name)) is not { } journal) break;
            found.AddRange(journal.Conflicts(new GameModList()));
            name = journal.Previous;
        }
        return found.Distinct().ToArray();
    }

    // Each party sync keeps its own backup. Undo all of them to reach the environment from
    // before the first one; a failure or a crash on the way can be continued later.
    internal static int RestoreOriginal(Resolution resolution = Resolution.Keep) =>
        RestoreUseCase.RestoreOriginal(() => Journal.Active(Work), () => Restore(resolution));

    /// <summary>Undoes the latest sync only.</summary>
    internal static void Restore(Resolution resolution = Resolution.Keep)
    {
        using var held = Journal.Lock(Work);
        string name = Journal.Active(Work) ?? throw new InvalidOperationException(T("backup.error.none"));
        if (Journal.Load(Path.Combine(Work, name)) is { } journal)
            foreach (string changed in journal.Restore(new GameModList(), resolution))
                GD.Print($"[DirectPartySync] restore: {(resolution == Resolution.Keep ? "kept" : "saved a copy of")} {changed}");
        else
            RestoreLegacy();
        // The player's own settings of other MODs; a failure here does not undo the restore.
        try { Extension.RestoreSettings(); }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] settings restore: {error}"); }
    }

    // Backups made before there was a journal.
    private static void RestoreLegacy()
    {
        string pointer = Path.Combine(Work, ActiveBackup);
        string name = File.ReadAllText(pointer);
        if (!name.StartsWith("backup-", StringComparison.Ordinal) || Path.GetFileName(name) != name)
            throw new InvalidDataException(T("backup.error.ref"));
        string backup = Path.Combine(Work, name);
        SafeFiles.CheckPath(Game, backup);
        string current = Path.Combine(Mods, PlanRules.InstalledFolder);
        string held = Path.Combine(backup, "restored-party");
        string old = Path.Combine(backup, "previous-party");
        string local = Path.Combine(backup, "local");
        var manager = SaveManager.Instance;
        var settings = manager.SettingsSave.ModSettings!;
        var previous = settings.ModList;
        var restored = System.Text.Json.JsonSerializer.Deserialize<List<SettingsSaveMod>>(
            File.ReadAllText(Path.Combine(backup, "mod-list.json"))) ?? throw new InvalidDataException(T("backup.error.modSettings"));
        var rollback = new Stack<Action>();
        try
        {
            if (Directory.Exists(current))
                MoveDirectory(current, held);
            if (Directory.Exists(old))
                MoveDirectory(old, current);
            if (Directory.Exists(local))
                foreach (var source in SafeFiles.Files(local).ToArray())
                {
                    string destination = Path.Combine(Mods, Path.GetRelativePath(local, source));
                    SafeFiles.CheckPath(Mods, destination);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Move(source, destination);
                    rollback.Push(() => File.Move(destination, source));
                }
            settings.ModList = restored;
            rollback.Push(() => { settings.ModList = previous; SaveSettings(manager); });
            SaveSettings(manager);
            Extension.Restore(backup, rollback);
            string keptSkins = Path.Combine(backup, "skin_changer.json");
            if (File.Exists(keptSkins))
            {
                byte[]? now = File.Exists(SkinChangerFile) ? File.ReadAllBytes(SkinChangerFile) : null;
                rollback.Push(() => { if (now != null) File.WriteAllBytes(SkinChangerFile, now); });
                Directory.CreateDirectory(Path.GetDirectoryName(SkinChangerFile)!);
                File.Copy(keptSkins, SkinChangerFile, true);
            }
            string older = Path.Combine(backup, "previous-backup.txt");
            if (File.Exists(older))
                File.Copy(older, pointer, true);
            else
                File.Delete(pointer);
        }
        catch (Exception error)
        {
            var errors = new List<Exception> { error };
            while (rollback.TryPop(out var undo))
            {
                try { undo(); }
                catch (Exception ex) { errors.Add(ex); }
            }
            throw new AggregateException(T("backup.error.aborted"), errors);
        }

        void MoveDirectory(string from, string to)
        {
            SafeFiles.CheckPath(Game, from);
            SafeFiles.CheckPath(Game, to);
            SafeFiles.MoveTree(from, to);
            rollback.Push(() => SafeFiles.MoveTree(to, from));
        }
    }
}
