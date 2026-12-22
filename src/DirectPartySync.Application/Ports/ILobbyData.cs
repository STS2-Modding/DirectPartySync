namespace DirectPartySync.Application;

/// <summary>What the lobby this game is in keeps for each member.</summary>
internal interface ILobbyData
{
    /// <summary>0 outside a lobby.</summary>
    ulong Current { get; }
    ulong Self { get; }
    ulong Owner { get; }
    ulong[] Members { get; }
    string Name(ulong member);
    /// <summary>Empty when there is none.</summary>
    string Get(ulong member, string key);
    void Set(string key, string value);
}
