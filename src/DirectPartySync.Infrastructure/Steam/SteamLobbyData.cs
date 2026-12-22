using Steamworks;

namespace DirectPartySync.Infrastructure;

internal sealed class SteamLobbyData : ILobbyData
{
    public ulong Current => SteamParty.CurrentLobby();
    public ulong Self => SteamUser.GetSteamID().m_SteamID;
    public ulong Owner => SteamMatchmaking.GetLobbyOwner(Lobby).m_SteamID;

    public ulong[] Members => Enumerable.Range(0, SteamMatchmaking.GetNumLobbyMembers(Lobby))
        .Select(i => SteamMatchmaking.GetLobbyMemberByIndex(Lobby, i).m_SteamID).ToArray();

    public string Name(ulong member) => SteamFriends.GetFriendPersonaName(new CSteamID(member));
    public string Get(ulong member, string key) => SteamMatchmaking.GetLobbyMemberData(Lobby, new CSteamID(member), key);
    public void Set(string key, string value) => SteamMatchmaking.SetLobbyMemberData(Lobby, key, value);

    private static CSteamID Lobby => new(SteamParty.CurrentLobby());
}
