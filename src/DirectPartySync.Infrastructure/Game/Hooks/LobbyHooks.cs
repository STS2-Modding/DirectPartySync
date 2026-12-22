using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using MegaCrit.Sts2.Core.Platform.Steam;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using Steamworks;
using SteamClient = MegaCrit.Sts2.Core.Multiplayer.Transport.Steam.SteamClient;

namespace DirectPartySync.Infrastructure;

[HarmonyPatch(typeof(StartRunLobby), "BeginRunForAllPlayersIfAllReady")]
internal static class NativeReady
{
    private static bool Prefix(StartRunLobby __instance) => !SteamParty.Hosting ||
        SteamParty.AllowStart(__instance.NetService.GetRawLobbyIdentifier(), __instance.Players.Select(player => player.id));
}

[HarmonyPatch(typeof(SteamHost), nameof(SteamHost.StartHost))]
internal static class NativeHost
{
    private static bool passing;
    // Set at startup: the screen asks what to share before the lobby of a saved game exists.
    internal static Func<Task<bool>?>? AskBeforeHosting = null;
    internal static Action<SteamHost>? Opened = null;

    private static bool Prefix(SteamHost __instance, object[] __args, System.Reflection.MethodBase __originalMethod,
        ref Task<NetErrorInfo?> __result)
    {
        if (passing || AskBeforeHosting?.Invoke() is not { } choice) return true;
        __result = AfterChoice(choice, __instance, (object[])__args.Clone(), __originalMethod);
        return false;
    }

    private static async Task<NetErrorInfo?> AfterChoice(Task<bool> choice, SteamHost host, object[] args,
        System.Reflection.MethodBase original)
    {
        if (!await choice) return new NetErrorInfo(NetError.Quit, selfInitiated: true);
        Task<NetErrorInfo?> started;
        passing = true;
        try { started = (Task<NetErrorInfo?>)original.Invoke(host, args)!; }
        finally { passing = false; }
        return await started;
    }

    // Also runs when the prefix answered; the replayed call inside it has already been bound.
    private static void Postfix(SteamHost __instance, ref Task<NetErrorInfo?> __result)
    {
        if (!passing) __result = Bind(__instance, __result);
    }

    private static async Task<NetErrorInfo?> Bind(SteamHost host, Task<NetErrorInfo?> result)
    {
        var error = await result;
        if (error == null)
        {
            try { Opened?.Invoke(host); }
            catch (Exception failure) { GD.PushWarning($"[DPS Steam] {failure}"); }
        }
        return error;
    }
}

[HarmonyPatch(typeof(SteamClient), nameof(SteamClient.ConnectToLobby))]
internal static class NativeJoin
{
    private static bool callingNative;

    private static bool Prefix(SteamClient __instance, ulong lobbyId, CancellationToken cancelToken, ref Task<NetErrorInfo?> __result)
    {
        if (callingNative || !SteamParty.Ready || SteamParty.BeforeJoin == null) return true;
        __result = Join(__instance, new CSteamID(lobbyId), cancelToken);
        return false;
    }

    private static async Task<NetErrorInfo?> Join(SteamClient client, CSteamID lobby, CancellationToken stop)
    {
        bool joinedForSync = false;
        bool goingNative = false;
        try
        {
            var offer = await Offered(lobby, stop);
            var match = offer.IsDps ? ProtocolCompatibility.Check(SteamParty.Protocol, offer.Protocol) : ProtocolMatch.Same;
            if (match != ProtocolMatch.Same)
            {
                // Not joined, not handed to the game either: the game's own check would only say the MODs differ.
                GD.Print($"[DPS Steam] lobby {lobby.m_SteamID} speaks protocol {offer.Protocol} (this one {SteamParty.Protocol}, version '{offer.Version}')");
                if (SteamParty.IncompatibleNotice is { } notice) await notice(offer, match, stop);
                throw new OperationCanceledException("Direct Party Sync: the protocols differ.");
            }
            if (offer.IsDps)
            {
                SteamAPICall_t call = SteamMatchmaking.JoinLobby(lobby);
                using var result = new SteamCallResult<LobbyEnter_t>(call, stop);
                var response = await result.Task;
                if (response.m_ulSteamIDLobby != lobby.m_SteamID ||
                    response.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
                    return new NetErrorInfo(NetError.InvalidJoin, selfInitiated: false);
                joinedForSync = true;
                GD.Print("[DPS Steam] entered the lobby to synchronise");
                var owner = SteamMatchmaking.GetLobbyOwner(lobby);
                if (SteamTrust.Resume is { } ticket && ticket.Lobby == lobby.m_SteamID && ticket.Host != owner.m_SteamID)
                    return new NetErrorInfo(NetError.InvalidJoin, selfInitiated: false);
                if (SteamParty.OfferOf(lobby) is not { IsDps: true } entered ||
                    ProtocolCompatibility.Check(SteamParty.Protocol, entered.Protocol) != ProtocolMatch.Same)
                    return new NetErrorInfo(NetError.InvalidJoin, selfInitiated: false);
                // Not joining now (cancelled, or a restart is needed first) is not an error. The game ends a
                // cancelled join quietly only when it sees this exception; any error result gets a popup.
                if (!await SteamParty.BeforeJoin!(lobby, owner, stop))
                    throw new OperationCanceledException("Direct Party Sync stopped the join.");
            }
            goingNative = true;
            GD.Print($"[DPS Steam] handing over to the game's join (already in the lobby: {joinedForSync})");
            Task<NetErrorInfo?> native;
            callingNative = true;
            try { native = client.ConnectToLobby(lobby.m_SteamID, stop); }
            finally { callingNative = false; }
            var outcome = await native;
            if (outcome == null) SteamParty.JoinedLobby = lobby.m_SteamID;
            GD.Print($"[DPS Steam] game join finished: {(outcome is { } failed ? failed.GetErrorString() : "ok")}");
            return outcome;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            GD.PushWarning($"[DPS Steam] {error}");
            return new NetErrorInfo(NetError.InternalError, selfInitiated: false);
        }
        finally { if (joinedForSync && !goingNative && SteamParty.Ready) SteamMatchmaking.LeaveLobby(lobby); }
    }

    private static async Task<LobbyOffer> Offered(CSteamID lobby, CancellationToken stop)
    {
        if (SteamParty.OfferOf(lobby).IsDps) return SteamParty.OfferOf(lobby);
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var callback = Callback<LobbyDataUpdate_t>.Create(update =>
        {
            if (update.m_ulSteamIDLobby == lobby.m_SteamID) reply.TrySetResult();
        });
        if (SteamMatchmaking.RequestLobbyData(lobby))
        {
            try { await reply.Task.WaitAsync(TimeSpan.FromSeconds(2), stop); }
            catch (TimeoutException) { }
        }
        var offer = SteamParty.OfferOf(lobby);
        GD.Print($"[DPS Steam] lobby {lobby.m_SteamID}: dps={offer.IsDps} protocol={offer.Protocol} version='{offer.Version}' owner={SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID}");
        return offer;
    }
}
