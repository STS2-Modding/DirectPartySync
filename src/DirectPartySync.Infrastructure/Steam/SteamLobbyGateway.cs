using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Godot;
using Steamworks;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using MegaCrit.Sts2.Core.Platform.Steam;

namespace DirectPartySync.Infrastructure;

internal static partial class SteamParty
{
    // A lobby is a Direct Party Sync lobby when this key holds this mark. It never changes, so that every version,
    // old or new, can tell a DPS lobby from a plain one.
    internal const string LobbyKey = "dps_party";
    internal const string LobbyMark = "1";
    // What decides whether two players can sync. 2: the version before the transfer moved to its own
    // SteamNetworkingSockets connection (it kept this number under LegacyKey); 3: that connection.
    internal const string ProtocolKey = "dps_party_protocol";
    internal const int Protocol = 3;
    // For people to read, never to decide.
    internal const string VersionKey = "dps_party_version";
    internal static string ProductVersion = "";
    // Versions up to 0.3.15 had one key for both jobs, holding the protocol number.
    private const string LegacyKey = "dps_party_wire";

    internal static LobbyOffer OfferOf(CSteamID lobby)
    {
        if (SteamMatchmaking.GetLobbyData(lobby, LobbyKey) == LobbyMark)
        {
            int.TryParse(SteamMatchmaking.GetLobbyData(lobby, ProtocolKey), out int protocol);
            return new LobbyOffer(true, protocol, SteamMatchmaking.GetLobbyData(lobby, VersionKey));
        }
        if (int.TryParse(SteamMatchmaking.GetLobbyData(lobby, LegacyKey), out int legacy))
            return new LobbyOffer(true, legacy, "");
        return new LobbyOffer(false, 0, "");
    }

    /// <summary>Told when a lobby cannot be joined with a sync because the two sides do not speak the same protocol.</summary>
    internal static Func<LobbyOffer, ProtocolMatch, CancellationToken, Task>? IncompatibleNotice;
    // Apart from the game's own virtual port 0.
    private const int Port = 57;
    private const int MaxPayload = 32 * 1024;
    private const int Reliable = 8;
    private const byte Data = 2, Done = 4;
    // Steam does not find the rate by itself: a connection sends at what it is told. So each one starts
    // at Rate and is moved up or down here according to how the data gets through.
    internal static int Rate = 8 * 1024 * 1024;
    internal static RateMode Mode = RateMode.Adaptive; // the benchmark compares the three
    private const int Slowest = 512 * 1024, Fastest = 100 * 1024 * 1024;
    private const int Floor = 2 * 1024 * 1024; // the adaptive rate never goes below this
    // Steam picks the route by ping (in ms) and keeps the one it has unless another is clearly quicker, so a relay with
    // the same ping keeps a much faster direct line out. This makes a relay count as this much slower. It exceeds the
    // 100 a side adds to a route the other side has not chosen; a direct line that fails is still given up for the relay.
    private const int RelayPenalty = 500;
    private const int SendBuffer = 16 * 1024 * 1024;
    // Steam keeps 1 MiB of what has arrived and throws away the rest, although the sender has been told it
    // got there. So everything is taken out as it comes, and what Steam may hold between two frames is large.
    private const int ReceiveBuffer = 64 * 1024 * 1024, ReceiveMessages = 1 << 16;
    private static readonly Dictionary<uint, Pipe> Pipes = [];
    private static HSteamListenSocket listen;
    private static readonly Dictionary<ulong, string> Statuses = [];
    private static readonly HashSet<ulong> Verified = [];
    private static readonly nint[] Packets = new nint[48];
    private static Callback<SteamNetConnectionStatusChangedCallback_t>? changes;
    private static Callback<LobbyChatUpdate_t>? membership;
    private static SceneTree? tree;
    private static SteamHost? activeHost;
    private static string? package;
    private static ulong activeLobby;
    private static DateTimeOffset deadline;
    internal static bool Ready => SteamInitializer.Initialized;
    internal static bool Prepared => package != null;
    internal static bool Hosting => activeLobby != 0;

    // The lobby this player last joined through the game, for as long as Steam still lists them in it.
    internal static ulong JoinedLobby;

    internal static ulong CurrentLobby()
    {
        if (!Ready) return 0;
        if (activeLobby != 0) return activeLobby;
        if (JoinedLobby == 0) return 0;
        var lobby = new CSteamID(JoinedLobby);
        var me = SteamUser.GetSteamID();
        for (int i = 0; i < SteamMatchmaking.GetNumLobbyMembers(lobby); i++)
            if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i) == me) return JoinedLobby;
        return JoinedLobby = 0;
    }
    internal static Func<CSteamID, CSteamID, CancellationToken, Task<bool>>? BeforeJoin;
    internal static string[] Progress() => Statuses.Select(row => $"{SteamFriends.GetFriendPersonaName(new CSteamID(row.Key))}  {row.Value}").ToArray();

    internal static void Prepare(string archive)
    {
        if (!Ready) throw new InvalidOperationException(T("steam.error.notLaunched"));
        Reset();
        EnsurePump();
        package = archive;
        deadline = DateTimeOffset.UtcNow.AddMinutes(30);
    }

    internal static void Bind(SteamHost host)
    {
        if (!Prepared || !Ready || host.LobbyId is not { } lobby || SteamMatchmaking.GetLobbyOwner(lobby) != SteamUser.GetSteamID())
        {
            GD.Print($"[DPS Steam] not advertising the lobby: prepared={Prepared} ready={Ready} lobby={host.LobbyId?.m_SteamID} owner={(host.LobbyId is { } id ? SteamMatchmaking.GetLobbyOwner(id).m_SteamID : 0)} me={(Ready ? SteamUser.GetSteamID().m_SteamID : 0)}");
            return;
        }
        activeHost = host;
        activeLobby = lobby.m_SteamID;
        listen = SteamNetworkingSockets.CreateListenSocketP2P(Port, 0, []);
        GD.Print($"[DPS Steam] advertising lobby {lobby.m_SteamID}");
        if (!SteamMatchmaking.SetLobbyData(lobby, LobbyKey, LobbyMark) ||
            !SteamMatchmaking.SetLobbyData(lobby, ProtocolKey, Protocol.ToString()) ||
            !SteamMatchmaking.SetLobbyData(lobby, VersionKey, ProductVersion))
        {
            Reset();
            throw new InvalidOperationException(T("steam.error.register"));
        }
    }

    internal static void Invite()
    {
        if (!Hosting) throw new InvalidOperationException(T("steam.error.notHosting"));
        SteamFriends.ActivateGameOverlayInviteDialog(new CSteamID(activeLobby));
    }

    internal static void Reset()
    {
        if (Ready && activeLobby != 0 && SteamMatchmaking.GetLobbyOwner(new CSteamID(activeLobby)) == SteamUser.GetSteamID())
        {
            foreach (string key in new[] { LobbyKey, ProtocolKey, VersionKey })
                SteamMatchmaking.DeleteLobbyData(new CSteamID(activeLobby), key);
        }
        activeHost = null;
        activeLobby = 0;
        foreach (var pipe in Pipes.Values.ToArray()) pipe.Dispose();
        if (listen.m_HSteamListenSocket != 0 && Ready) SteamNetworkingSockets.CloseListenSocket(listen);
        listen = default;
        Statuses.Clear();
        Verified.Clear();
        Gate.Reset();
        lastPlayers = [];
        var archive = package;
        package = null;
        if (archive != null)
        {
            try { File.Delete(archive); }
            catch (IOException error) { GD.PushWarning(error.Message); }
            catch (UnauthorizedAccessException error) { GD.PushWarning(error.Message); }
        }
    }

    // True for a connection of this transfer, which the game must not take for one of its players.
    internal static bool Owns(HSteamNetConnection connection, HSteamListenSocket socket) =>
        Pipes.ContainsKey(connection.m_HSteamNetConnection) ||
        socket.m_HSteamListenSocket != 0 && socket == listen;

    /// <summary>How long the host waits for the guests' confirmations before asking what to do.</summary>
    internal static readonly StartGate Gate = new(() => DateTime.UtcNow, TimeSpan.FromSeconds(30));
    /// <summary>Told once the wait has run out: who is still unconfirmed, and what they last reported.</summary>
    internal static Action<string[]>? Overdue;
    /// <summary>Every guest has confirmed and the run is about to begin.</summary>
    internal static Action? Started;
    private static ulong[] lastPlayers = [];

    internal static bool AllowStart(string? lobby, IEnumerable<ulong> players)
    {
        if (!Hosting || lobby != activeLobby.ToString(System.Globalization.CultureInfo.InvariantCulture)) return true;
        lastPlayers = players.ToArray();
        bool ready = Waiting().Length == 0;
        if (!ready) GD.PushWarning("[DPS Steam] 同期結果を確認していない参加者がいるため、開始を保留しました。");
        Judge(ready);
        if (ready) Started?.Invoke();
        return ready;
    }

    /// <summary>Called by a timer while hosting: the deadline must not wait for the game to ask again.</summary>
    internal static void PollStart()
    {
        if (!Hosting || !Gate.Pending) return;
        Judge(Waiting().Length == 0);
    }

    private static string[] Waiting()
    {
        ulong own = SteamUser.GetSteamID().m_SteamID;
        return lastPlayers.Where(player => player != own && !(Verified.Contains(player) && IsMember(activeLobby, player)))
            .Select(player => $"{SteamFriends.GetFriendPersonaName(new CSteamID(player))}  {(Statuses.TryGetValue(player, out var status) ? status : T("sync.status.unknown"))}")
            .ToArray();
    }

    private static void Judge(bool ready)
    {
        if (Gate.Check(ready) == StartVerdict.Overdue) Overdue?.Invoke(Waiting());
    }

    internal static bool IsMember(ulong lobby, ulong player)
    {
        if (!Ready || lobby == 0 || player == 0) return false;
        ulong own = SteamUser.GetSteamID().m_SteamID;
        if (player != own && SteamFriends.GetFriendRelationship(new CSteamID(player)) !=
            EFriendRelationship.k_EFriendRelationshipFriend)
            return false;
        return Contains(player) && Contains(own);

        bool Contains(ulong id)
        {
            var key = new CSteamID(lobby);
            int count = SteamMatchmaking.GetNumLobbyMembers(key);
            for (int i = 0; i < count; i++)
                if (SteamMatchmaking.GetLobbyMemberByIndex(key, i).m_SteamID == id) return true;
            return false;
        }
    }
}

internal sealed class SteamLobbyGateway : ILobbyGateway
{
    public bool Ready => SteamParty.Ready;
    public bool Prepared => SteamParty.Prepared;
    public bool Hosting => SteamParty.Hosting;
    public ulong Self => SteamUser.GetSteamID().m_SteamID;
    public void Prepare(string archive) => SteamParty.Prepare(archive);
    public void Reset() => SteamParty.Reset();
    public void Invite() => SteamParty.Invite();
    public string[] Progress() => SteamParty.Progress();
    public void SetJoinGate(Func<ulong, ulong, CancellationToken, Task<bool>> gate) =>
        SteamParty.BeforeJoin = (lobby, host, stop) => gate(lobby.m_SteamID, host.m_SteamID, stop);
    public Task<Stream> Connect(ulong lobby, ulong host, CancellationToken stop) =>
        SteamParty.Connect(new CSteamID(lobby), new CSteamID(host), stop);
    public Task ReportVerified(Stream stream, CancellationToken stop) => SteamParty.ReportVerified(stream, stop);
    public bool InLobby => SteamParty.CurrentLobby() != 0;
    public void OnStartOverdue(Action<string[]> handler) => SteamParty.Overdue = handler;
    public void AnswerOverdue(bool wait) { if (wait) SteamParty.Gate.Extend(); else SteamParty.Gate.Reset(); }
    public void PollStart() => SteamParty.PollStart();
    public void OnStarting(Action handler) => SteamParty.Started = handler;
    public void LeaveLobby()
    {
        if (!SteamParty.Ready || SteamParty.JoinedLobby == 0 || SteamParty.Hosting) return;
        SteamMatchmaking.LeaveLobby(new CSteamID(SteamParty.JoinedLobby));
        SteamParty.JoinedLobby = 0;
    }
    public ulong OwnerOf(ulong lobby) => SteamMatchmaking.GetLobbyOwner(new CSteamID(lobby)).m_SteamID;
    public void RequestData(ulong lobby) => SteamMatchmaking.RequestLobbyData(new CSteamID(lobby));
    public bool Advertises(ulong lobby) => Offer(lobby) is { IsDps: true } offer &&
        ProtocolCompatibility.Check(SteamParty.Protocol, offer.Protocol) == ProtocolMatch.Same;
    public LobbyOffer Offer(ulong lobby) => SteamParty.OfferOf(new CSteamID(lobby));
    public void SetIncompatibleNotice(Func<LobbyOffer, ProtocolMatch, CancellationToken, Task> notice) => SteamParty.IncompatibleNotice = notice;
    public void SetProductVersion(string version) => SteamParty.ProductVersion = version;
    public bool Full(ulong lobby)
    {
        var id = new CSteamID(lobby);
        int limit = SteamMatchmaking.GetLobbyMemberLimit(id);
        return limit > 0 && SteamMatchmaking.GetNumLobbyMembers(id) >= limit;
    }
    public string Name(ulong player) => SteamFriends.GetFriendPersonaName(new CSteamID(player));
    public bool IsFriend(ulong player) =>
        SteamFriends.GetFriendRelationship(new CSteamID(player)) == EFriendRelationship.k_EFriendRelationshipFriend;
}
