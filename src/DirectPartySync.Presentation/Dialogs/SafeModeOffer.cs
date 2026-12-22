using Godot;

namespace DirectPartySync.Presentation;

/// <summary>After a start that never reached the menu, offers to start with DPS alone.</summary>
internal static class SafeModeOffer
{
    internal static void ReachedMenu(Control menu)
    {
        try { PartyContext.Startup.Reached(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            GD.PushWarning($"[DPS Recovery] {error.Message}");
        }

        if (PartyContext.Startup.PreviousFailure)
            menu.GetTree().CreateTimer(2.5).Timeout += () => Offer(menu);
    }

    private static async void Offer(Control menu)
    {
        if (!GodotObject.IsInstanceValid(menu) || !menu.IsInsideTree()) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            bool accept = await GameDialog.Confirm(T("safemode.title"), T("safemode.body"), T("safemode.confirm"), cancel.Token);
            if (!accept) return;
            if (PartyContext.Files.CanRestore)
            {
                await GameDialog.Confirm(T("safemode.party.title"), T("safemode.party.body"), T("common.ok"), cancel.Token, allowConfirmation: false);
                return;
            }
            PartyContext.Mods.SaveChoices(StartupRecoveryUseCase.SafeMode(PartyContext.Mods.Catalog()));
            menu.GetTree().Quit();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { GD.PushWarning($"[DPS Recovery] {error}"); }
    }
}
