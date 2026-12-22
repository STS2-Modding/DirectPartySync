namespace DirectPartySync.Contracts;

/// <param name="NetId">The game's ID of the player, as on their character in a run.</param>
public sealed record Peer(ulong NetId, string Name, bool IsHost, bool IsSelf);

/// <summary>A value every player publishes for themselves. A new <see cref="Major"/> is a different channel.</summary>
/// <param name="MaxBytes">Larger values are neither sent nor read.</param>
public sealed record Channel<T>(string Name, int Major, int Minor, int MaxBytes);

/// <summary>The latest value of each player. What others publish is unverified input.</summary>
public interface IPeerState
{
    void Publish<T>(Channel<T> channel, T value);
    /// <summary>Called on the main thread for every player, this one included, whose value is new.</summary>
    IDisposable Subscribe<T>(Channel<T> channel, Action<Peer, T> handler);
    bool TryGet<T>(Peer peer, Channel<T> channel, out T value);
}

/// <summary>One stay in a lobby, from the moment the host's side of it is known.</summary>
public interface ISession
{
    Peer Self { get; }
    IReadOnlyList<Peer> Peers { get; }
    /// <summary>The MODs the host shares; null when the host set no limit.</summary>
    IReadOnlyList<SharedMod>? SharedMods { get; }
    IPeerState State { get; }
    /// <summary>Cancelled when the lobby is left. Release what the session made then; nothing can be published after.</summary>
    CancellationToken Ended { get; }
}

public interface ISessionParticipant : ICapability
{
    void Joined(ISession session);
}
