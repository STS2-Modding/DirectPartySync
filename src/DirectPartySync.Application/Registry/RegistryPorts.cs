namespace DirectPartySync.Application;

internal interface IRegistryProvider
{
    /// <summary>The registry text from the network. Throws on any failure, so that the caller keeps what it has.</summary>
    Task<string> Fetch(CancellationToken stop);
}

/// <summary>Where the registry data and the player's choices about it are kept.</summary>
internal interface IRegistryStore
{
    /// <summary>The copy that ships inside this MOD.</summary>
    string? Bundled();
    /// <summary>The newest copy fetched earlier, if there is one.</summary>
    string? Cache();
    /// <summary>Replaces the cache in one step: a reader sees the old file or the new one, never half of it.</summary>
    void SaveCache(string json);
    /// <summary>Advice the player hid, by advice ID, with the situation it was hidden in.</summary>
    Dictionary<string, string> Ignored();
    void SaveIgnored(Dictionary<string, string> ignored);
}
