using Godot;

namespace DirectPartySync.Presentation;

// Saved ways of choosing what to share.
internal sealed partial class SyncPanel
{
    private void ManageProfile(bool save)
    {
        if (busy || PartyContext.Lobby.Prepared)
            return;
        try
        {
            string name = profile.Text.Trim();
            if (name.Length is 0 or > 80)
                throw new InvalidDataException(T("profile.error.name"));
            var profiles = Profiles();
            if (save)
            {
                profiles[name] = new LocalProfile(new Dictionary<string, bool>(choices), unlockRequired);
                PartyContext.Shares.SaveProfiles(profiles);
                status.Text = T("profile.saved");
            }
            else
            {
                if (!profiles.TryGetValue(name, out var saved))
                    throw new InvalidDataException(T("profile.error.notFound"));
                UseChoices(saved);
                status.Text = T("profile.loaded");
            }
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void UseChoices(LocalProfile saved)
    {
        choices.Clear();
        foreach (var (id, value) in saved.Choices ?? [])
            choices[id] = value;
        // Without this the unchecked required MODs of the profile would come back checked.
        unlockRequired = saved.Unlock;
        unlockBox.SetPressedNoSignal(saved.Unlock);
        RefreshInventory();
    }

    private static Dictionary<string, LocalProfile> Profiles() => PartyContext.Shares.Profiles();
    private static string DefaultProfile() => PartyContext.Shares.DefaultProfile();
    // "" for none.
    private static void SetDefaultProfile(string name) => PartyContext.Shares.SetDefaultProfile(name);

    private void DeleteProfile(string name)
    {
        if (DefaultProfile() == name) SetDefaultProfile("");
        var profiles = Profiles();
        if (profiles.Remove(name))
            PartyContext.Shares.SaveProfiles(profiles);
    }
}
