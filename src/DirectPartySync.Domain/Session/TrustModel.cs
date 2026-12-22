namespace DirectPartySync.Domain;

internal sealed record TrustedHost(ulong SteamId, string LastName, DateTimeOffset Added, DateTimeOffset? LastSync);
// Pending: the game is restarting in order to join, and should do so by itself once.
internal sealed record ResumeParty(ulong Lobby, ulong Host, DateTimeOffset ValidUntil, ulong Self = 0, string Plan = "",
    bool Pending = false, int Attempts = 0);
