using DirectPartySync.Domain;
using MegaCrit.Sts2.Core.Modding;

using DirectPartySync.Contracts;

namespace DirectPartySync.Infrastructure;

/// <summary>The parts of a sync that belong to one other MOD each (CVC's repair targets, gameplay settings). The core only knows that there are such parts.</summary>
internal interface ISyncExtension
{
    /// <summary>Adds MODs the shared ones need although their manifests do not say so.</summary>
    void AddProviders(List<Mod> shared, Mod[] loaded);
    /// <summary>Features and data of the plugins for the MODs that are being shared.</summary>
    (PlanFeature[] Features, Dictionary<string, PlanExtension> Extensions) CaptureExtensions(Entry[] offered);
    /// <summary>A plugin is shared when a feature needs it, never by the host's choice.</summary>
    bool IsPlugin(string id);
    /// <summary>The plugins' changes for this phase as journal steps, and which plugins they are of.</summary>
    (Step[] Steps, string[] Plugins, bool Restart) ApplyExtensions(Plan plan, ApplyPhase phase, IReadOnlySet<string> done);
    /// <summary>What a plugin that knows this MOD says it is; null when none does.</summary>
    ShareCategory? Category(ModFacts mod);
    /// <summary>Files the plugins want sent with the MODs in this folder.</summary>
    IEnumerable<string> PackageFiles(string folder, IReadOnlyList<string> files);
    /// <summary>Settings files to keep for undoing this sync, relative to the user data folder.</summary>
    IEnumerable<string> Preserved(Plan plan);
    IEnumerable<string> Verify(Plan plan);
    /// <summary>For backups made before there was a journal.</summary>
    void Restore(string backup, Stack<Action> rollback);
    bool HasSettings(Plan plan);
    /// <summary>Puts the host's settings of other MODs into effect and says what is not. A late result after
    /// <see cref="RestoreSettings"/> writes nothing.</summary>
    SettingsCheck PrepareSettings(Plan plan, CancellationToken stop);
    /// <summary>Whether the host's settings are in effect now; read only.</summary>
    SettingsCheck CheckSettings(Plan plan);
    /// <summary>The host's own shared settings now (of the MODs loaded), for the record of a run; null when none.</summary>
    System.Text.Json.Nodes.JsonObject? CurrentSettings();
    SettingsCheck PrepareData(System.Text.Json.Nodes.JsonObject data, CancellationToken stop);
    SettingsCheck CheckData(System.Text.Json.Nodes.JsonObject data);
    /// <summary>The host's own values with what they do, to show before a saved run without a record is hosted.</summary>
    IEnumerable<string> DescribeCurrentSettings();
    /// <summary>Gives the player's own settings back.</summary>
    void RestoreSettings();
    IEnumerable<string> Describe();
    IEnumerable<string> Review(Plan plan);
}
