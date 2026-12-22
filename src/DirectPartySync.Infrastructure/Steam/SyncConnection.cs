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
    internal static void EnsurePump()
    {
        if (tree != null || !Ready) return;
        tree = (SceneTree)Engine.GetMainLoop();
        changes = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnChange);
        membership = Callback<LobbyChatUpdate_t>.Create(update =>
        {
            if (update.m_ulSteamIDLobby != activeLobby ||
                (update.m_rgfChatMemberStateChange & 0x1E) == 0) return;
            ulong player = update.m_ulSteamIDUserChanged;
            Verified.Remove(player);
            // Someone who has all the files leaves in order to restart with them.
            if (Statuses.TryGetValue(player, out var was) && was == T("transfer.status.received"))
                Statuses[player] = T("sync.status.restarting");
            else Statuses.Remove(player);
            foreach (var pipe in Pipes.Values.Where(pipe => pipe.Lobby == activeLobby && pipe.Player == player).ToArray())
                pipe.Dispose();
        });
        tree.ProcessFrame += Pump;
    }

    private static void OnChange(SteamNetConnectionStatusChangedCallback_t change)
    {
        var connection = change.m_hConn;
        var state = change.m_info.m_eState;
        Pipes.TryGetValue(connection.m_HSteamNetConnection, out var pipe);
        if (pipe == null)
        {
            // Someone knocking on the transfer's own port.
            if (state != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting ||
                listen.m_HSteamListenSocket == 0 || change.m_info.m_hListenSocket != listen) return;
            ulong player = change.m_info.m_identityRemote.GetSteamID64();
            if (package == null || !IsMember(activeLobby, player) || Pipes.Count >= 4 ||
                Pipes.Values.Any(item => item.Player == player) ||
                SteamNetworkingSockets.AcceptConnection(connection) != EResult.k_EResultOK)
            {
                SteamNetworkingSockets.CloseConnection(connection, 0, "refused", false);
                return;
            }
            Pipes.Add(connection.m_HSteamNetConnection, new Pipe(connection, activeLobby, player) { Serving = true });
            Tune(connection);
        }
        else if (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected)
        {
            GD.Print($"[DPS Steam] connected: {Settings(connection)}");
            Measure(pipe);
            pipe.Open();
            if (pipe.Serving && package is { } archive) _ = Share(pipe, archive, pipe.Player);
        }
        else if (state is ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer or
                 ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally)
        {
            // What had already arrived is still wanted.
            Receive(pipe);
            pipe.Ended($"{change.m_info.m_eEndReason} {change.m_info.m_szEndDebug}");
        }
    }

    private static void Pump()
    {
        try
        {
            if (!Ready) return;
            if (Prepared && ((!Hosting && DateTimeOffset.UtcNow >= deadline) || activeHost is { IsConnected: false })) Reset();
            foreach (var pipe in Pipes.Values.ToArray())
            {
                Receive(pipe);
                if (Mode == RateMode.Adaptive && pipe.Serving && pipe.AdaptDue()) Adapt(pipe);
                if (pipe.Due()) Measure(pipe);
            }
        }
        catch (Exception error) { GD.PushWarning($"[DPS Steam] {error.Message}"); }
    }

    private static void Receive(Pipe pipe)
    {
        while (true)
        {
            int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(pipe.Connection, Packets, Packets.Length);
            if (count <= 0) return;
            for (int index = 0; index < count; index++)
            {
                nint pointer = Packets[index];
                try
                {
                    var message = SteamNetworkingMessage_t.FromIntPtr(pointer);
                    int length = message.m_cbSize;
                    if (length < 1 || length > 1 + MaxPayload) continue;
                    var data = new byte[length];
                    Marshal.Copy(message.m_pData, data, 0, length);
                    if (data[0] == Data && length > 1) pipe.Feed(data);
                    if (data[0] == Done && pipe.Serving && pipe.Lobby == activeLobby && IsMember(activeLobby, pipe.Player))
                    {
                        Verified.Add(pipe.Player);
                        Statuses[pipe.Player] = T("sync.status.ready");
                    }
                }
                catch (Exception error) { GD.PushWarning($"[DPS Steam] {error.Message}"); }
                finally { SteamNetworkingMessage_t.Release(pointer); }
            }
        }
    }

    private static async Task Share(Pipe stream, string archive, ulong player)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await Transfer.Serve(stream, archive, status => Statuses[player] = Loc.Of(status), deadline.Token);
            GD.Print($"[DPS Steam] sent {stream.Chunks} chunks in {clock.Elapsed.TotalSeconds:N1}s, " +
                $"waited {stream.Waited.TotalSeconds:N1}s for the send queue");
        }
        catch (Exception error)
        {
            if (!Verified.Contains(player)) Statuses[player] = T("sync.status.aborted");
            GD.PushWarning($"[DPS Steam] {error.Message}");
        }
        finally { stream.Dispose(); }
    }

    internal static async Task<Stream> Connect(CSteamID lobby, CSteamID host, CancellationToken stop)
    {
        EnsurePump();
        if (!IsMember(lobby.m_SteamID, host.m_SteamID) || SteamMatchmaking.GetLobbyOwner(lobby) != host)
            throw Coded.IO(new Msg("steam.error.hostChanged"));
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID64(host.m_SteamID);
        var connection = SteamNetworkingSockets.ConnectP2P(ref identity, Port, 0, []);
        var stream = new Pipe(connection, lobby.m_SteamID, host.m_SteamID);
        Pipes.Add(connection.m_HSteamNetConnection, stream);
        Tune(connection);
        try
        {
            await stream.Opened.WaitAsync(TimeSpan.FromSeconds(20), stop);
            return stream;
        }
        catch (TimeoutException)
        {
            stream.Dispose();
            throw Coded.IO(new Msg("steam.error.noHost"));
        }
        catch { stream.Dispose(); throw; }
    }

    internal static async Task ReportVerified(Stream stream, CancellationToken stop)
    {
        if (stream is Pipe pipe) await pipe.Send(Done, ReadOnlyMemory<byte>.Empty, stop);
    }
}
