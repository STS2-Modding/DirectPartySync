namespace DirectPartySync.Application;

internal interface IGameMods
{
    string ModsFolder { get; }
    InstalledMod[] Installed();
    bool IsLoaded(string id);
    LoadedMod[] LoadedWithCode();
    ManagedMod[] Catalog();
    void SaveChoices(ModChoice[] choices);
    IEnumerable<string> Files(string path);
    Inspection Inspect(string root, IEnumerable<string> files);
    /// <summary>Whether load order proposals should put it first: a known library, or a plugin says it is one.</summary>
    bool IsLibrary(ManagedMod mod);
    /// <summary>The loaded MODs the registry contradicts itself about, so that it gives no answer for them.</summary>
    IEnumerable<string> RegistryReview();
    /// <summary>The loaded MODs, classified for the share screen. Files are read on another thread.</summary>
    Task<ScannedMod[]> ScanShareCandidates();
    /// <summary>Keeps gameplay MODs that are not sent out of what the host announces to guests.</summary>
    void HideFromGuests(Plan plan, IReadOnlySet<string> keptToHost);
    void HideNothing();
    IEnumerable<string> DescribeCompatibility();
    /// <summary>What plugins have to say about a host's plan.</summary>
    IEnumerable<string> ReviewExtensions(Plan plan);
}
