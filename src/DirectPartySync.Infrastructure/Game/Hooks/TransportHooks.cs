using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using MegaCrit.Sts2.Core.Platform.Steam;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using Steamworks;
using SteamClient = MegaCrit.Sts2.Core.Multiplayer.Transport.Steam.SteamClient;

namespace DirectPartySync.Infrastructure;

// The game's host takes every incoming Steam connection for a player, whichever port it came to.
[HarmonyPatch(typeof(SteamHost), "OnNetStatusChanged")]
internal static class NativeStatus
{
    private static bool Prefix(SteamNetConnectionStatusChangedCallback_t data) =>
        !SteamParty.Owns(data.m_hConn, data.m_info.m_hListenSocket);
}
