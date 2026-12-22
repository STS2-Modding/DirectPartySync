using DirectPartySync.Contracts;
using DirectPartySync.Infrastructure;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync;

/// <summary>The plugins and the settings engine, as the core sees them.</summary>
internal sealed class SyncExtensions(PluginSync plugins, SettingsEngine settings) : ISyncExtension
{
    public void AddProviders(List<Mod> shared, Mod[] loaded)
    {
        var ids = plugins.Needed(shared.Where(mod => mod.manifest?.id != null).Select(Seen).ToArray())
            .Concat(settings.Capture(shared.Select(mod => mod.manifest?.id).OfType<string>().ToHashSet()).Plugins
                .Select(plugins.ModIdOf).OfType<string>()).Distinct();
        foreach (string id in ids)
            if (loaded.FirstOrDefault(mod => mod.manifest?.id == id) is { } needed && !shared.Contains(needed))
                shared.Add(needed);
    }

    public (PlanFeature[] Features, Dictionary<string, PlanExtension> Extensions) CaptureExtensions(Entry[] offered) =>
        WithSettings(plugins.Capture(offered.Select(mod => new SharedMod(mod.Id, mod.Version)).ToArray()), offered);
    public bool IsPlugin(string id) => plugins.IsPlugin(id);
    public (Step[] Steps, string[] Plugins, bool Restart) ApplyExtensions(Plan plan, ApplyPhase phase, IReadOnlySet<string> done) =>
        plugins.Apply(plan, phase, done);

    public ShareCategory? Category(ModFacts mod) =>
        plugins.Category(mod) is { } known ? Enum.Parse<ShareCategory>(known.ToString()) : null;
    public IEnumerable<string> PackageFiles(string folder, IReadOnlyList<string> files) => plugins.PackageFiles(folder, files);
    public IEnumerable<string> Preserved(Plan plan) => plugins.Preserved(plan);
    public IEnumerable<string> Verify(Plan plan) => plugins.Verify(plan);

    public bool HasSettings(Plan plan) => Settings(plan) != null;

    public SettingsCheck PrepareSettings(Plan plan, CancellationToken stop) =>
        Settings(plan) is { } data ? PrepareData(data, stop) : new SettingsCheck([], [], 0);

    public SettingsCheck PrepareData(JsonObject data, CancellationToken stop)
    {
        var result = settings.Apply(data, stop);
        foreach (string problem in result.Blocking.Concat(result.Notes)) GD.PushWarning($"[DPS Settings] {problem}");
        return result;
    }

    public SettingsCheck CheckSettings(Plan plan) =>
        Settings(plan) is { } data ? settings.Check(data) : new SettingsCheck([], [], 0);
    public SettingsCheck CheckData(JsonObject data) => settings.Check(data);

    private static HashSet<string> Loaded() =>
        ModManager.GetLoadedMods().Select(mod => mod.manifest?.id).OfType<string>().ToHashSet();
    public JsonObject? CurrentSettings() => settings.Capture(Loaded()).Data;
    public IEnumerable<string> DescribeCurrentSettings() => settings.DescribeCurrent(Loaded());

    public void RestoreSettings()
    {
        int waiting = settings.Restore();
        if (waiting > 0) GD.Print($"[DPS Settings] {waiting} value(s) wait for their MOD");
    }

    private static JsonObject? Settings(Plan plan) =>
        plan.Extensions?.GetValueOrDefault(PlanRules.SettingsExtension)?.Data;

    // A game rule that cannot be taken along stops the hosting: a guest must never start without it unnoticed.
    private (PlanFeature[] Features, Dictionary<string, PlanExtension> Extensions) WithSettings(
        (PlanFeature[] Features, Dictionary<string, PlanExtension> Extensions) captured, Entry[] offered)
    {
        var result = settings.Capture(offered.Select(mod => mod.Id).ToHashSet());
        if (result.Unsynced.Count > 0)
            throw new InvalidOperationException(T("host.error.unsyncedRules") + "\n" +
                string.Join("\n", result.Unsynced.Take(8).Select(line => T("list.bullet", line))));
        if (result.Data is { } data) captured.Extensions[PlanRules.SettingsExtension] = new PlanExtension(1, data);
        return captured;
    }

    public void Restore(string backup, Stack<Action> rollback)
    {
        GameplaySettings.Restore(backup, rollback);
        // Backups from before the journal kept CVC's selection this way; putting a file back needs no plugin.
        string kept = Path.Combine(backup, "cvc-selection-before.json");
        if (!File.Exists(kept)) return;
        string selection = Path.Combine(OS.GetUserDataDir(), "cross_version_compat_selection.json");
        string? current = File.Exists(selection) ? File.ReadAllText(selection) : null;
        Write(selection, JsonSerializer.Deserialize<string?>(File.ReadAllText(kept)));
        rollback.Push(() => Write(selection, current));

        static void Write(string path, string? content)
        {
            SafeFiles.CheckPath(OS.GetUserDataDir(), path);
            if (content == null) File.Delete(path);
            else ProfileManager.Write(path, content);
        }
    }

    public IEnumerable<string> Describe() => plugins.Describe();
    public IEnumerable<string> Review(Plan plan) => plugins.Review(plan).Concat(Settings(plan) is { } data ? settings.Describe(data) : []);

    private static SharedMod Seen(Mod mod) => new(mod.manifest!.id!, mod.manifest.version ?? "");
}
