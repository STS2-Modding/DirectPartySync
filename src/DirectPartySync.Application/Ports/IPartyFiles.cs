namespace DirectPartySync.Application;

/// <summary>What a party sync reads from and writes to this player's game.</summary>
internal interface IPartyFiles
{
    (Plan Plan, Dictionary<string, string> Assets) Snapshot(IReadOnlySet<string> shared, string profile, IReadOnlySet<string>? keptToHost = null);
    string[] Reusable();
    bool MatchesActivePlan(Plan offered);
    string Verify();
    /// <summary>Which MODs are loaded, in which order and version, against the applied set. Empty when nothing is applied or
    /// everything is as the host had it.</summary>
    string QuickVerify();
    /// <summary>What plugins that only arrived with the last sync still have to do. True: restart once more.</summary>
    bool CompleteExtensions();
    /// <summary>At the main menu: whatever an earlier run left of the host's settings is given back.</summary>
    void SettingsAtStart();
    /// <summary>The player's own values back, now (leaving, a join that fell through).</summary>
    void RestoreSettings();
    /// <summary>Joining: puts the host's settings in effect (once) and says what is not in effect.</summary>
    SettingsCheck PrepareSettings(Plan plan, CancellationToken stop);
    /// <summary>Read only: what of the host's settings is not in effect now.</summary>
    SettingsCheck CheckSettings(Plan plan);
    bool HasSettings(Plan plan);
    System.Text.Json.Nodes.JsonObject? CurrentSettings();
    SettingsCheck PrepareSettingsData(System.Text.Json.Nodes.JsonObject data, CancellationToken stop);
    SettingsCheck CheckSettingsData(System.Text.Json.Nodes.JsonObject data);
    IEnumerable<string> DescribeCurrentSettings();
    /// <summary>The id of the newest multiplayer run save written after <paramref name="since"/>; null when there is none.</summary>
    string? RunSavedSince(DateTime since);
    /// <summary>The id of the newest multiplayer run save, whenever it was written.</summary>
    string? LatestRunId();
    System.Text.Json.Nodes.JsonObject? RecordedSettings(string runId);
    void RecordSettings(string runId, System.Text.Json.Nodes.JsonObject data);
    bool CanRestore { get; }
    string Apply(IStagedPackage package);
    string[] RestoreConflicts();
    int RestoreOriginal(Resolution resolution = Resolution.Keep);
    (int Undone, string[] Kept) RecoverInterrupted();
    /// <summary>Returns what of the real MOD setup was put back to the applied sync; empty when nothing changed.</summary>
    ModListRewrite KeepWorkshopDuplicatesDisabled();
    string NewWorkFolder();
}
