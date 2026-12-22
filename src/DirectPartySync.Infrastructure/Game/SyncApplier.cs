using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;
using DirectPartySync.Contracts;

namespace DirectPartySync.Infrastructure;

internal static partial class GameFiles
{
    /// <summary>Applies a verified package. Every change is in a journal on disk before the first one is made, so
    /// it can be undone after a failure or a crash.</summary>
    internal static string Apply(Package package)
    {
        SafeFiles.CheckPath(Game, package.Folder);
        package.ValidateStaged();
        using var held = Journal.Lock(Work);
        var manager = SaveManager.Instance;
        var settings = manager.SettingsSave.ModSettings ?? throw new InvalidOperationException(T("game.error.noModSettings"));
        var store = new GameModList();
        var before = store.Read();
        var after = GameModList.ToJson(BuildSettings(package.Plan.Mods, settings.ModList));
        var desiredIds = package.Plan.Mods.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string destination = Path.Combine(Mods, PlanRules.InstalledFolder);
        string backup = Path.Combine(Work, Journal.Prefix + Guid.NewGuid().ToString("N"));
        SafeFiles.CheckPath(Game, backup);
        SafeFiles.CheckPath(Game, destination);
        // The plan of the party goes in with its files.
        File.WriteAllText(Path.Combine(package.Folder, PartyPlan), System.Text.Json.JsonSerializer.Serialize(package.Plan));
        // Plugins that are here already act now; the others after the restart has loaded them.
        var plugins = Extension.ApplyExtensions(package.Plan, ApplyPhase.BeforeRestart, new HashSet<string>());
        File.WriteAllText(Path.Combine(package.Folder, AppliedPlugins), System.Text.Json.JsonSerializer.Serialize(plugins.Plugins));

        var steps = new List<Step>();
        // The user's own copies of the received MODs step aside.
        foreach (var (path, id) in ModFiles.FindManifests(Mods)
                     .Where(p => desiredIds.Contains(p.Value) && !PlanRules.Inside(destination, p.Key)))
        {
            Aside(path);
            foreach (string extension in new[] { ".pck", ".dll" })
            {
                string asset = Path.Combine(Path.GetDirectoryName(path)!, id + extension);
                if (Path.GetFileName(asset) == id + extension && File.Exists(asset))
                    Aside(asset);
            }
        }
        if (Directory.Exists(destination))
            foreach (string file in Directory.GetFiles(destination, "*", SearchOption.AllDirectories))
            {
                SafeFiles.CheckPath(Mods, file);
                steps.Add(Step.Move(file, Path.Combine(backup, "previous-party", Path.GetRelativePath(destination, file))));
            }
        foreach (string file in Directory.GetFiles(package.Folder, "*", SearchOption.AllDirectories))
        {
            SafeFiles.CheckPath(Game, file);
            steps.Add(Step.Move(file, Path.Combine(destination, Path.GetRelativePath(package.Folder, file)), disposable: true));
        }
        // The list on disk has to be the one in memory: the restore tool works on the file.
        SaveSettings(manager);
        steps.Add(Step.ModList(SettingsFile(), before, after));
        steps.AddRange(plugins.Steps);
        // Writing what is there already puts the file under the journal: restoring brings it back.
        var written = steps.Select(step => step.Target).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Extension.Preserved(package.Plan))
        {
            string path = Path.GetFullPath(Path.Combine(OS.GetUserDataDir(), name));
            SafeFiles.CheckPath(OS.GetUserDataDir(), path);
            if (File.Exists(path) && !written.Contains(path))
                steps.Add(Step.File(path, File.ReadAllText(path)));
        }

        var journal = Journal.Create(backup, destination, [Game, OS.GetUserDataDir()], steps);
        try
        {
            journal.Apply(store);
            return backup;
        }
        catch (Exception error)
        {
            try { journal.Restore(store, Resolution.Keep); }
            catch (Exception undo)
            { throw new AggregateException(T("game.error.restoreFailed", backup), error, undo); }
            throw;
        }

        void Aside(string path)
        {
            SafeFiles.CheckPath(Mods, path);
            steps.Add(Step.Move(path, Path.Combine(backup, "local", Path.GetRelativePath(Mods, path))));
        }
    }

    /// <summary>Runs, after the restart, the plugins that were not there before it. Their writes get a journal of
    /// their own on top of the sync's. True when a plugin asks for one more restart.</summary>
    internal static bool CompleteExtensions()
    {
        string root = Path.Combine(Mods, PlanRules.InstalledFolder);
        string planFile = PlanPath(root), appliedFile = Path.Combine(root, AppliedPlugins);
        if (!CanRestore || !File.Exists(planFile) || !File.Exists(appliedFile)) return false;
        Plan plan;
        using (var file = File.OpenRead(planFile)) plan = PlanRules.ReadPlan(file, Build());
        var done = System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(appliedFile))!.ToHashSet();
        var plugins = Extension.ApplyExtensions(plan, ApplyPhase.AfterRestart, done);
        if (plugins.Plugins.Length == 0) return false;

        using var held = Journal.Lock(Work);
        string backup = Path.Combine(Work, Journal.Prefix + Guid.NewGuid().ToString("N"));
        var steps = plugins.Steps.Append(Step.File(appliedFile,
            System.Text.Json.JsonSerializer.Serialize(done.Concat(plugins.Plugins).ToArray())));
        // It installs no files, so the folder it owns is one that never exists.
        var journal = Journal.Create(backup, Path.Combine(backup, "owned"), [Game, OS.GetUserDataDir()], steps);
        var store = new GameModList();
        try { journal.Apply(store); }
        catch
        {
            journal.Restore(store, Resolution.Keep);
            throw;
        }
        return plugins.Restart;
    }

    /// <summary>At the main menu nothing of the host's settings stays: a value an earlier run (or a crash) left is given
    /// back. They are put into effect only when joining, at the gate that checks them.</summary>
    internal static void SettingsAtStart() => Extension.RestoreSettings();

    /// <summary>Joining: puts the host's settings in effect and says what is not. Without an applied set there is nothing to do.</summary>
    internal static SettingsCheck PrepareSettings(Plan plan, CancellationToken stop) => Extension.PrepareSettings(plan, stop);
    internal static SettingsCheck CheckSettings(Plan plan) => Extension.CheckSettings(plan);
    internal static bool HasSettings(Plan plan) => Extension.HasSettings(plan);

    // The game does not say where it keeps the settings: it is the settings.save that was just written.
    private static string SettingsFile() =>
        Directory.EnumerateFiles(OS.GetUserDataDir(), "settings.save", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ??
        throw new InvalidOperationException(T("game.error.settingsPath"));

    /// <summary>The MOD list as the game holds it; writing also saves the game's settings.</summary>
    private sealed class GameModList : IModListStore
    {
        private static string Name(ModSource source) => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(source.ToString());

        internal static JsonArray ToJson(IEnumerable<SettingsSaveMod> list) => new(list.Select(mod => (JsonNode?)new JsonObject
            { ["id"] = mod.Id, ["is_enabled"] = mod.IsEnabled, ["source"] = Name(mod.Source) }).ToArray());

        public JsonArray Read() => ToJson(SaveManager.Instance.SettingsSave.ModSettings!.ModList);

        public void Write(JsonArray list)
        {
            var manager = SaveManager.Instance;
            var settings = manager.SettingsSave.ModSettings!;
            var previous = settings.ModList;
            settings.ModList = list.Select(node => new SettingsSaveMod
            {
                Id = (string)node!["id"]!,
                IsEnabled = (bool)node["is_enabled"]!,
                Source = Enum.GetValues<ModSource>().Single(source => Name(source) == (string)node["source"]!)
            }).ToList();
            try { SaveSettings(manager); }
            catch { settings.ModList = previous; throw; }
        }
    }

    internal static ModListRewrite KeepWorkshopDuplicatesDisabled()
    {
        string path = PlanPath(Path.Combine(Mods, PlanRules.InstalledFolder));
        if (!File.Exists(path))
            return ModListRewrite.None;

        using var file = File.OpenRead(path);
        var mods = PlanRules.ReadPlan(file, Build()).Mods;
        var manager = SaveManager.Instance;
        var settings = manager.SettingsSave.ModSettings;
        if (settings == null)
            return ModListRewrite.None;
        // STS2 rebuilds ModList after startup. Its sort uses the final position of an ID,
        // including disabled Workshop duplicates; keep each pair together for the next boot.
        var next = BuildSettings(mods, settings.ModList);
        if (settings.ModList.Select(Key).SequenceEqual(next.Select(Key)))
            return ModListRewrite.None;
        var previous = settings.ModList;
        settings.ModList = next;
        try { SaveSettings(manager); }
        catch { settings.ModList = previous; throw; }
        // Only a flipped enabled state is a change the player may have made on purpose;
        // reordering and newly added disabled duplicates are not reported.
        var before = previous.GroupBy(m => (m.Id.ToUpperInvariant(), m.Source)).ToDictionary(g => g.Key, g => g.First().IsEnabled);
        var toggled = next.Where(m => before.TryGetValue((m.Id.ToUpperInvariant(), m.Source), out var was) && was != m.IsEnabled)
            .Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // The load order is the order of the enabled MODs; compare only those present on both sides.
        var oldOrder = EnabledOrder(previous);
        var newOrder = EnabledOrder(next);
        var common = oldOrder.Intersect(newOrder, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool reordered = !oldOrder.Where(common.Contains).SequenceEqual(newOrder.Where(common.Contains), StringComparer.OrdinalIgnoreCase);
        return new ModListRewrite(toggled, reordered);

        static string[] EnabledOrder(List<SettingsSaveMod> list) =>
            list.Where(m => m.IsEnabled).Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        static (string Id, ModSource Source, bool Enabled) Key(SettingsSaveMod mod) => (mod.Id, mod.Source, mod.IsEnabled);
    }

    private static List<SettingsSaveMod> BuildSettings(Entry[] mods, List<SettingsSaveMod> previous)
    {
        var desiredIds = mods.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var live = ModManager.Mods.Where(m => m.manifest?.id is string id && id != PlanRules.Name).ToArray();
        var next = previous.Where(m => m.Id.Equals(PlanRules.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var mod in mods)
        {
            next.Add(new SettingsSaveMod { Id = mod.Id, Source = ModSource.ModsDirectory, IsEnabled = mod.Enabled });
            next.Add(new SettingsSaveMod { Id = mod.Id, Source = ModSource.SteamWorkshop, IsEnabled = false });
            next.AddRange(live.Where(m => m.modSource == ModSource.SteamWorkshop &&
                m.manifest!.id!.Equals(mod.Id, StringComparison.OrdinalIgnoreCase))
                .Select(m => new SettingsSaveMod(m) { IsEnabled = false }));
        }
        next.AddRange(live.Where(m => !desiredIds.Contains(m.manifest!.id!) &&
                (m.manifest.affectsGameplay || SubscriptionSyncIds.Contains(m.manifest.id!)))
            .Select(m => new SettingsSaveMod(m) { IsEnabled = false }));
        next.AddRange(previous.Where(m => !desiredIds.Contains(m.Id)));
        return next.DistinctBy(m => (m.Id.ToUpperInvariant(), m.Source)).ToList();
    }

    internal static void SaveOrder(string[] order)
    {
        var manager = SaveManager.Instance;
        var settings = manager.SettingsSave.ModSettings!;
        var indexes = order.Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        var previous = settings.ModList;
        settings.ModList = previous.OrderBy(m => indexes.GetValueOrDefault(m.Id, int.MaxValue)).ToList();
        try { SaveSettings(manager); }
        catch { settings.ModList = previous; throw; }
    }

    internal static void SaveSettings(SaveManager manager)
    {
        // The public wrapper logs write failures without propagating them.
        object store = AccessTools.Field(typeof(SaveManager), "_settingsSaveManager").GetValue(manager)!;
        AccessTools.Method(store.GetType(), "SaveSettings").Invoke(store, null);
    }
}
