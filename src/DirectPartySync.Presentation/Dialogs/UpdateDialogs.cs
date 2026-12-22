using Godot;

namespace DirectPartySync.Presentation;

/// <summary>Updates are only told and pointed to: the player downloads the new version from the release page. Nothing
/// is installed from here.</summary>
internal static class UpdateDialogs
{
    private static bool shown;

    /// <summary>Main menu: once per start of the game, if a newer stable release exists. A failure is silent.</summary>
    internal static async Task Offer(CancellationToken stop)
    {
        if (shown) return;
        try
        {
            var latest = await PartyContext.Updates.Newer(stop);
            if (latest == null) return;
            shown = true;
            string notes = string.IsNullOrWhiteSpace(latest.Notes) ? "" : "\n\n" + latest.Notes.Trim();
            if (await GameDialog.Confirm(T("update.available.title"),
                    T("update.available.body", PartyContext.Version, latest.Version) + notes, T("update.openPage"), stop, cancel: T("update.later")))
                OS.ShellOpen(latest.Page);
        }
        catch (Exception error) { GD.Print($"[DirectPartySync] update check: {error.Message}"); }
    }

    /// <summary>A join stopped because the host and this player speak different protocols.</summary>
    internal static async Task Incompatible(LobbyOffer offer, ProtocolMatch match, CancellationToken stop)
    {
        string theirs = string.IsNullOrEmpty(offer.Version) ? T("update.oldVersion") : offer.Version;
        string who = Of(ProtocolCompatibility.WhoUpdates(match));
        string body = T("update.versions", theirs, PartyContext.Version) + "\n\n" +
            T(match == ProtocolMatch.LocalOlder ? "update.localOld" : "update.hostOld");
        try
        {
            if (await GameDialog.Confirm(T("update.mismatch.title", who), body, T("update.openPage"), stop, cancel: T("common.close")))
                OS.ShellOpen(PartyContext.ReleasePage);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] {error.Message}"); }
    }
}
