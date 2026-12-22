namespace DirectPartySync.Application;

internal interface IGameEnvironment
{
    /// <summary>"version/commit" of the running game.</summary>
    string Build();
    string? SteamBranch();
    /// <summary>DPS's own folder next to the game.</summary>
    string Work { get; }
    void Restart();
}
