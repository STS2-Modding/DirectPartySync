namespace DirectPartySync.Contracts;

/// <summary>Where a plugin may read and write. ModSettings is the game's user data folder.</summary>
public enum FileRoot { ModSettings }

public readonly record struct SafePath(FileRoot Root, string Relative);

/// <summary>The settings files a plugin writes. Only these can be written, and only these are read.</summary>
public sealed record SettingsFiles(IReadOnlyList<string> Paths) : ICapability;

public interface IPluginFiles
{
    string? ReadText(SafePath path);
    IFileTransaction Begin(string reason);
}

public interface IFileTransaction
{
    /// <summary>A JSON object. Restoring compares and puts back only the keys that change here.</summary>
    void WriteJson(SafePath path, string json);
    /// <summary>Hands the writes to the journal; they happen when it is on disk.</summary>
    void Commit();
}
