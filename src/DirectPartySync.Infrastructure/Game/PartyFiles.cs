namespace DirectPartySync.Infrastructure;

internal sealed class PartyFiles : IPartyFiles
{
    public (Plan Plan, Dictionary<string, string> Assets) Snapshot(IReadOnlySet<string> shared, string profile,
        IReadOnlySet<string>? keptToHost = null) => GameFiles.Snapshot(shared, profile, keptToHost);
    public string[] Reusable() => GameFiles.Reusable();
    public bool MatchesActivePlan(Plan offered) => GameFiles.MatchesActivePlan(offered);
    public string Verify() => GameFiles.Verify();
    public string QuickVerify() => GameFiles.Verify(deep: false) is var result && result == GameFiles.VerifiedText ? "" : result;
    public bool CompleteExtensions() => GameFiles.CompleteExtensions();
    public void SettingsAtStart() => GameFiles.SettingsAtStart();
    public void RestoreSettings() => GameFiles.Extension.RestoreSettings();
    public SettingsCheck PrepareSettings(Plan plan, CancellationToken stop) => GameFiles.PrepareSettings(plan, stop);
    public SettingsCheck CheckSettings(Plan plan) => GameFiles.CheckSettings(plan);
    public bool HasSettings(Plan plan) => GameFiles.HasSettings(plan);
    public System.Text.Json.Nodes.JsonObject? CurrentSettings() => GameFiles.Extension.CurrentSettings();
    public SettingsCheck PrepareSettingsData(System.Text.Json.Nodes.JsonObject data, CancellationToken stop) =>
        GameFiles.Extension.PrepareData(data, stop);
    public SettingsCheck CheckSettingsData(System.Text.Json.Nodes.JsonObject data) => GameFiles.Extension.CheckData(data);
    public IEnumerable<string> DescribeCurrentSettings() => GameFiles.Extension.DescribeCurrentSettings();

    private sealed class RecordFile : IRunRecordStore
    {
        private static string Path_ => Path.Combine(GameFiles.Work, "run-settings.json");
        public string? Read() => File.Exists(Path_) ? File.ReadAllText(Path_) : null;
        public void Write(string json) => ProfileManager.Write(Path_, json);
    }
    private static readonly RunSettingsRecords Records = new(new RecordFile(), () => DateTime.UtcNow);
    public System.Text.Json.Nodes.JsonObject? RecordedSettings(string runId) => Records.Find(runId);
    public void RecordSettings(string runId, System.Text.Json.Nodes.JsonObject data) => Records.Bind(runId, data);

    public string? RunSavedSince(DateTime since) => NewestRun(since);
    public string? LatestRunId() => NewestRun(null);

    // The multiplayer save of the profile being played, where the game itself keeps it (modded or not). Other profiles
    // have saves of their own, and a newer one of those is not the run about to be hosted.
    private static string? NewestRun(DateTime? since)
    {
        try
        {
            var file = new FileInfo(Godot.ProjectSettings.GlobalizePath(
                MegaCrit.Sts2.Core.Saves.SaveManager.Instance.GetProfileScopedPath("saves/current_run_mp.save")));
            if (!file.Exists || since != null && file.LastWriteTimeUtc < since) return null;
            return SavedRun.IdOf(File.ReadAllText(file.FullName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
    public bool CanRestore => GameFiles.CanRestore;
    public string Apply(IStagedPackage package) => GameFiles.Apply((Package)package);
    public string[] RestoreConflicts() => GameFiles.RestoreConflicts();
    public int RestoreOriginal(Resolution resolution = Resolution.Keep) => GameFiles.RestoreOriginal(resolution);
    public (int Undone, string[] Kept) RecoverInterrupted() => GameFiles.RecoverInterrupted();
    public ModListRewrite KeepWorkshopDuplicatesDisabled() => GameFiles.KeepWorkshopDuplicatesDisabled();

    public string NewWorkFolder()
    {
        string path = Path.Combine(GameFiles.Work, Journal.Incoming + Guid.NewGuid().ToString("N"));
        SafeFiles.CheckPath(Path.GetDirectoryName(GameFiles.Work)!, path);
        Directory.CreateDirectory(GameFiles.Work);
        return path;
    }
}
