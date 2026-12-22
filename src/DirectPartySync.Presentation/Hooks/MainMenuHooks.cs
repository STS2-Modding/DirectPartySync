using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace DirectPartySync.Presentation;

internal static class MainMenuHooks
{
    internal static SyncPanel? currentSync;

    [HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
    private static class MenuPatch
    {
        private static void Postfix(NMainMenu __instance)
        {
            // A sync that a crash cut short is undone before anything else touches the MOD folders.
            var recovered = (Undone: 0, Kept: Array.Empty<string>());
            try { recovered = PartyContext.Files.RecoverInterrupted(); }
            catch (Exception error) { GD.PushError($"[DirectPartySync] recovery: {error}"); }

            var rewritten = ModListRewrite.None;
            try { rewritten = PartyContext.Files.KeepWorkshopDuplicatesDisabled(); }
            catch (Exception error) { GD.PushWarning($"[DirectPartySync] {error}"); }


            var layer = new CanvasLayer { Layer = 20 };
            __instance.AddChild(layer);
            var panel = new SyncPanel();
            currentSync = panel;
            PartyContext.Lobby.SetJoinGate(panel.Preflight);
            layer.AddChild(panel.View);
            layer.AddChild(panel.Screen);
            layer.AddChild(panel.Join);
            layer.AddChild(panel.Resume);
            layer.AddChild(panel.Notice);
            GameDialog.Cover(layer);
            panel.Initialize();
            _ = UpdateDialogs.Offer(CancellationToken.None);
            _ = AnnounceRegistry(panel);
            panel.ResumeRequested = async lobby =>
            {
                try
                {
                    if (AccessTools.Method(typeof(NMainMenu), "OpenMultiplayerSubmenu").Invoke(__instance, null)
                        is not NMultiplayerSubmenu screen) return false;
                    var friends = screen.OnJoinFriendsPressed();
                    await friends.JoinGameAsync(SteamClientConnectionInitializer.FromLobby(lobby));
                    // The game reports its own errors and stays on the friend list; a join moves on.
                    return __instance.SubmenuStack.Peek() is { } shown && shown != friends;
                }
                catch (Exception error) { GD.PushWarning($"[DPS Steam] {error}"); return false; }
            };
            OverlapWarning.ShowIfNeeded(__instance);
            SafeModeOffer.ReachedMenu(__instance);
            ModScreenEntry.OpenSync = panel.OpenFromMenu;
            panels = [panel.View];
            bool again = false;
            try { again = PartyContext.Files.CompleteExtensions(); }
            catch (Exception error) { GD.PushError($"[DirectPartySync] plugins after restart: {error}"); }
            try { PartyContext.Files.SettingsAtStart(); }
            catch (Exception error) { GD.PushError($"[DirectPartySync] settings of other MODs: {error}"); }
            // Rejoining waits: the MODs of this session do not see the settings just written.
            if (again) AskToRestart(__instance);
            else panel.ResumeAfterRestart();
            if (recovered.Undone > 0) TellRecovered(__instance, recovered.Kept);
            else if (rewritten.Any) TellRewritten(__instance, rewritten);
            MenuChanged(__instance);
            GD.Print($"[DirectPartySync] Main menu UI ready; installed={PartyContext.Mods.Installed().Length}");
        }
    }

    private static bool registryAnnounced;

    // Once per start of the game, with the freshest registry data that could be had: new advice about patches and plugins.
    // A failed fetch only means the data already in use is the one that is checked.
    private static async Task AnnounceRegistry(SyncPanel panel)
    {
        try { await PartyContext.Registry.Refresh(CancellationToken.None); }
        catch (Exception error) { GD.Print($"[DirectPartySync] registry: {error.Message}"); }
        if (registryAnnounced) return;
        registryAnnounced = true;
        Callable.From(() => { if (GodotObject.IsInstanceValid(panel.Notice)) panel.TellNews(); }).CallDeferred();
    }

    private static async void AskToRestart(NMainMenu menu)
    {
        GD.Print("[DirectPartySync] a plugin needs one more restart");
        try
        {
            if (await GameDialog.Confirm(T("restart.again.title"), T("restart.again.body"), T("common.restart"), CancellationToken.None))
                PartyContext.Game.Restart();
        }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] {error}"); }
    }

    // The MOD list was put back to the synced setup (a profile switch or another tool changed it).
    private static async void TellRewritten(NMainMenu menu, ModListRewrite change)
    {
        GD.Print($"[DirectPartySync] MOD list put back to the synced setup; changed={change.Toggled.Length} reordered={change.Reordered}");
        try
        {
            var ids = change.Toggled;
            string list = string.Join(", ", ids.Take(5)) + (ids.Length > 5 ? " " + T("common.andMore", ids.Length - 5) : "");
            string what = ids.Length > 0 ? T("modlist.rewritten.toggled", list) : "";
            if (change.Reordered) what += (what.Length > 0 ? "\n" : "") + T("modlist.rewritten.order");
            await GameDialog.Confirm(T("modlist.rewritten.title"), T("modlist.rewritten.body", what), T("common.ok"), CancellationToken.None);
        }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] {error}"); }
    }

    // The MODs of this session were loaded from the half-applied folders, hence the restart.
    private static async void TellRecovered(NMainMenu menu, string[] kept)
    {
        GD.Print($"[DirectPartySync] recovered an interrupted sync; kept={kept.Length}");
        try
        {
            string note = kept.Length == 0 ? "" : "\n" + T("recovered.kept", kept.Length);
            if (await GameDialog.Confirm(T("recovered.title"), T("recovered.body") + note, T("common.restart"), CancellationToken.None))
                PartyContext.Game.Restart();
        }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] {error}"); }
    }

    // The panels belong to the screen they were opened from.
    [HarmonyPatch(typeof(NMainMenu), "OnSubmenuStackChanged")]
    private static class SubmenuPatch
    {
        private static void Postfix(NMainMenu __instance) => MenuChanged(__instance);
    }

    private static Control[] panels = [];

    private static void MenuChanged(NMainMenu menu)
    {
        foreach (var panel in panels.Where(GodotObject.IsInstanceValid)) panel.Hide();
        PartyExit.Check(menu);
    }

    [HarmonyPatch(typeof(NMultiplayerSubmenu), nameof(NMultiplayerSubmenu._Ready))]
    private static class MultiplayerPatch
    {
        private static void Postfix(NMultiplayerSubmenu __instance)
        {
            if (!PartyContext.Lobby.Ready || PartyContext.Trust.Resume == null) return;
            var button = new Button
            {
                Text = T("resume.button"), Theme = GameTheme.Get(), CustomMinimumSize = new Vector2(420, 76)
            };
            button.AddThemeFontSizeOverride("font_size", 28);
            __instance.AddChild(button);
            button.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
            button.OffsetLeft = -210;
            button.OffsetRight = 210;
            button.OffsetTop = -120;
            button.OffsetBottom = -44;
            button.Pressed += () => { if (currentSync is { } panel) panel.ResumeLobby(); };
        }
    }
}
