using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>Gives the plugins that take part a session for each lobby, and carries what they publish. Without such a
/// plugin the lobby is not touched. <paramref name="hostShares"/> is asked only when this player hosts.</summary>
internal sealed class SessionHub(ILobbyData data, ExtensionRegistry registry, Func<IReadOnlyList<SharedMod>?> hostShares,
    Action<string, Exception?> report)
{
    // Steam takes 8192 bytes for one value; what is sent is ASCII.
    internal const int Chunk = 8000, MaxBytes = 256 * 1024;
    private const string RoomKey = "dps.mods";

    private readonly ILobbyData lobby = data;
    private ulong active;
    private bool announced;
    private Session[]? sessions;

    internal void Tick()
    {
        if (sessions == null && active == 0 && registry.Capabilities<ISessionParticipant>().Length == 0) return;
        ulong current = lobby.Current;
        if (current != active) Leave();
        active = current;
        if (current == 0) return;
        if (!announced && lobby.Owner == lobby.Self)
        {
            Write(RoomKey, JsonSerializer.Serialize(hostShares()));
            announced = true;
        }
        if (sessions == null)
        {
            if (Read(lobby.Owner, RoomKey) == null) return; // the host's side is not here, or not yet
            registry.Closed = true;
            var joined = registry.Capabilities<ISessionParticipant>()
                .Select(item => (Session: new Session(this, item.Plugin.Id), item.Value)).ToArray();
            sessions = joined.Select(item => item.Session).ToArray();
            foreach (var (session, participant) in joined)
                Safely(session.Plugin, () => participant.Joined(session));
        }
        foreach (var session in sessions) session.Poll();
    }

    private void Leave()
    {
        announced = false;
        var left = sessions;
        sessions = null;
        foreach (var session in left ?? []) session.End();
    }

    private void Safely(string plugin, Action action)
    {
        try { action(); }
        catch (Exception error) { report($"{plugin}: ロビーの処理に失敗しました。", error); }
    }

    // The head is written last and names what the parts have to add up to, so a value still arriving is not read.
    private void Write(string key, string value)
    {
        int count = Math.Max(1, (value.Length + Chunk - 1) / Chunk);
        for (int i = 0; i < count; i++)
            lobby.Set($"{key}.{i}", value.Substring(i * Chunk, Math.Min(Chunk, value.Length - i * Chunk)));
        lobby.Set(key, $"{count}:{value.Length}:{Digest(value)}");
    }

    private string? Read(ulong member, string key)
    {
        var head = lobby.Get(member, key).Split(':');
        if (head.Length != 3 || !int.TryParse(head[0], out int count) || !int.TryParse(head[1], out int length) ||
            count < 1 || count > MaxBytes / Chunk + 1 || length < 0 || length > MaxBytes) return null;
        var value = new StringBuilder();
        for (int i = 0; i < count && value.Length <= length; i++) value.Append(lobby.Get(member, $"{key}.{i}"));
        string whole = value.ToString();
        return whole.Length == length && Digest(whole) == head[2] ? whole : null;
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private sealed class Session : ISession, IPeerState
    {
        private abstract class Subscription(string key) : IDisposable
        {
            internal string Key => key;
            internal readonly Dictionary<ulong, string> Seen = [];
            internal bool Disposed;
            internal abstract void Deliver(Peer peer, string json);
            public void Dispose() => Disposed = true;
        }

        private sealed class Subscription<T>(string key, int limit, Action<Peer, T> handler) : Subscription(key)
        {
            internal override void Deliver(Peer peer, string json)
            {
                if (json.Length <= limit && JsonSerializer.Deserialize<T>(json) is { } value) handler(peer, value);
            }
        }

        private readonly SessionHub hub;
        private readonly CancellationTokenSource ended = new();
        private readonly List<Subscription> subscriptions = [];
        private readonly ulong self, owner;

        internal Session(SessionHub hub, string plugin)
        {
            this.hub = hub;
            Plugin = plugin;
            self = hub.lobby.Self;
            owner = hub.lobby.Owner;
            Ended = ended.Token;
        }

        internal string Plugin { get; }
        public CancellationToken Ended { get; }
        public IPeerState State => this;
        public Peer Self => Member(self);
        public IReadOnlyList<Peer> Peers => hub.lobby.Members.Select(Member).ToArray();

        public IReadOnlyList<SharedMod>? SharedMods
        {
            get
            {
                if (ended.IsCancellationRequested || hub.Read(owner, RoomKey) is not { } json) return null;
                try { return JsonSerializer.Deserialize<SharedMod[]>(json); }
                catch (JsonException) { return []; } // a host that says something else shares nothing
            }
        }

        public void Publish<T>(Channel<T> channel, T value)
        {
            Ended.ThrowIfCancellationRequested();
            string json = JsonSerializer.Serialize(value);
            if (json.Length > Math.Min(channel.MaxBytes, MaxBytes))
                throw new InvalidDataException($"{channel.Name}: the value is too large ({json.Length} bytes).");
            hub.Write(Key(channel), json);
        }

        public IDisposable Subscribe<T>(Channel<T> channel, Action<Peer, T> handler)
        {
            var added = new Subscription<T>(Key(channel), Math.Min(channel.MaxBytes, MaxBytes), handler);
            subscriptions.Add(added);
            return added;
        }

        public bool TryGet<T>(Peer peer, Channel<T> channel, out T value)
        {
            value = default!;
            if (ended.IsCancellationRequested || hub.Read(peer.NetId, Key(channel)) is not { } json ||
                json.Length > channel.MaxBytes) return false;
            try
            {
                if (JsonSerializer.Deserialize<T>(json) is not { } read) return false;
                value = read;
                return true;
            }
            catch (JsonException) { return false; }
        }

        internal void Poll()
        {
            var peers = Peers;
            foreach (var subscription in subscriptions.ToArray())
                foreach (var peer in peers)
                {
                    if (subscription.Disposed || ended.IsCancellationRequested) break;
                    if (hub.Read(peer.NetId, subscription.Key) is not { } json ||
                        subscription.Seen.GetValueOrDefault(peer.NetId) == json) continue;
                    subscription.Seen[peer.NetId] = json;
                    hub.Safely(Plugin, () => subscription.Deliver(peer, json));
                }
        }

        internal void End()
        {
            subscriptions.Clear();
            hub.Safely(Plugin, ended.Cancel);
        }

        private Peer Member(ulong id) => new(id, hub.lobby.Name(id), id == owner, id == self);
        private string Key<T>(Channel<T> channel) => $"dps.{Plugin}.{channel.Name}.{channel.Major}";
    }
}
