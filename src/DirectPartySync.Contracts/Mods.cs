namespace DirectPartySync.Contracts;

/// <summary>What a MOD is to the one who shares: it decides the group it is listed in and whether it is shared by
/// default.</summary>
public enum ModCategory { Gameplay, Content, Library, Compatibility, CharacterSkin, CardSkin, Voice, Audio, Interface, Personal, Unclassified }

/// <summary>An installed MOD. <see cref="Files"/> are the full paths of what is in it.</summary>
public sealed record ModFacts(string Id, string Folder, bool AffectsGameplay, IReadOnlyList<string> Files);

/// <summary>Knows a kind of MOD better than the core's look at its files.</summary>
public interface IModClassifier : ICapability
{
    /// <summary>Null to leave it to the next one. May be called off the main thread.</summary>
    ModCategory? Classify(ModFacts mod);
}

/// <summary>Files that shared MODs need besides what the core takes by itself. Each has to be inside the folder
/// asked about and belong to a shared MOD; otherwise the set is not handed out.</summary>
public interface IPackageContributor : ICapability
{
    /// <param name="folder">A folder that holds shared MODs.</param>
    /// <param name="files">Full paths of the files in it.</param>
    IEnumerable<string> Files(string folder, IReadOnlyList<string> files);
}

/// <summary>Settings files that are put back as they were when a sync is undone, although the plugin does not write
/// them: another MOD may change them because the set of MODs changed. Paths are relative to the game's user data
/// folder and written as &lt;MOD ID&gt;/&lt;name&gt;.json.</summary>
public sealed record PreservedFiles(IReadOnlyList<string> Paths) : ICapability;
