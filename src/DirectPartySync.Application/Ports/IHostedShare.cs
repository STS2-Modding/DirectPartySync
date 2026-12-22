namespace DirectPartySync.Application;

/// <summary>Which MODs the host shares with the lobby it is about to open; null sets no limit. Plugins see it
/// through their session.</summary>
internal interface IHostedShare
{
    void Shared(string[]? mods);
}
