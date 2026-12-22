namespace DirectPartySync.Application;

/// <summary>What a lobby says about itself: whether it is a Direct Party Sync lobby, the protocol it speaks and the
/// product version of its host (empty when an old version did not say).</summary>
internal sealed record LobbyOffer(bool IsDps, int Protocol, string Version);

/// <summary>The Steam lobby and the transfer connection. Players and lobbies are Steam IDs.</summary>
internal interface ILobbyGateway
{
    bool Ready { get; }
    bool Prepared { get; }
    bool Hosting { get; }
    ulong Self { get; }
    void Prepare(string archive);
    void Reset();
    void Invite();
    string[] Progress();
    /// <summary>Called before the game joins a lobby that offers a sync: (lobby, host). False stops the join.</summary>
    void SetJoinGate(Func<ulong, ulong, CancellationToken, Task<bool>> gate);
    Task<Stream> Connect(ulong lobby, ulong host, CancellationToken stop);
    Task ReportVerified(Stream stream, CancellationToken stop);
    /// <summary>Whether this player is in a lobby now (as a guest, or hosting).</summary>
    bool InLobby { get; }
    /// <summary>Host: told once, after 30 s without every confirmation, who is missing.</summary>
    void OnStartOverdue(Action<string[]> handler);
    /// <summary>Host: the wait goes on for another limit (true) or the start is dropped (false).</summary>
    void AnswerOverdue(bool wait);
    void PollStart();
    /// <summary>Host: told when every guest has confirmed and the run begins.</summary>
    void OnStarting(Action handler);
    /// <summary>Guest: leaves the lobby it joined.</summary>
    void LeaveLobby();
    ulong OwnerOf(ulong lobby);
    void RequestData(ulong lobby);
    /// <summary>A sync lobby this version can join.</summary>
    bool Advertises(ulong lobby);
    LobbyOffer Offer(ulong lobby);
    /// <summary>What is told to the player when a lobby is a DPS lobby of another protocol.</summary>
    void SetIncompatibleNotice(Func<LobbyOffer, ProtocolMatch, CancellationToken, Task> notice);
    void SetProductVersion(string version);
    bool Full(ulong lobby);
    string Name(ulong player);
    bool IsFriend(ulong player);
}
