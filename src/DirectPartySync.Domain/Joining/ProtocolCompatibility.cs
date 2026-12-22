namespace DirectPartySync.Domain;

internal enum ProtocolMatch { Same, LocalOlder, LocalNewer }

/// <summary>Whether two players speak the same sync protocol. The product version is for people to read; only this
/// number decides whether a join can go on, so a fix that does not touch the wire never locks anyone out.</summary>
internal static class ProtocolCompatibility
{
    internal static ProtocolMatch Check(int local, int remote) =>
        local == remote ? ProtocolMatch.Same : local < remote ? ProtocolMatch.LocalOlder : ProtocolMatch.LocalNewer;

    /// <summary>The side that has to update, as a message for the player.</summary>
    internal static Msg WhoUpdates(ProtocolMatch match) => match switch
    {
        ProtocolMatch.LocalOlder => new Msg("update.who.local"),
        ProtocolMatch.LocalNewer => new Msg("update.who.host"),
        _ => new Msg("update.who.local")
    };
}
