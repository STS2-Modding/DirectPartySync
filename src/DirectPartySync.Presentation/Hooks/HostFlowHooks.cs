using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace DirectPartySync.Presentation;

internal static class HostFlowHooks
{
    // The game creates the Steam lobby behind the mode buttons; the share screen covers them until it is done.
    [HarmonyPatch]
    private static class HostSettledPatch
    {
        private static System.Reflection.MethodBase? Target() =>
            AccessTools.Method(typeof(NMultiplayerHostSubmenu), "StartHostAsync");
        private static bool Prepare() => Target() != null;
        private static System.Reflection.MethodBase TargetMethod() => Target()!;
        private static void Postfix(ref Task __result) => __result = Then(__result);

        private static async Task Then(Task hosting)
        {
            try { await hosting; }
            finally { MainMenuHooks.currentSync?.HostingSettled(); }
        }
    }

    // Set when a lobby comes from "new run", which has already asked what to share.
    private static bool sharingAsked;
    private static bool fromSave;

    // A lobby opened from a multiplayer save never passes StartHost, so it asks here, before the lobby exists.
    // True to create the lobby, false if the user backed out. Null when there is nothing to ask.
    internal static Task<bool>? AskBeforeHosting()
    {
        bool asked = sharingAsked;
        sharingAsked = false;
        if (asked || PartyContext.Lobby.Prepared || !PartyContext.Lobby.Ready ||
            MainMenuHooks.currentSync is not { } panel || !GodotObject.IsInstanceValid(panel.View))
            return null;
        var choice = panel.OpenLoadedGate();
        fromSave = choice != null;
        return choice == null ? null : AfterChoice(choice);
    }

    // A saved run is hosted with the settings it started with (or the host knows it has none recorded).
    private static async Task<bool> AfterChoice(Task<bool> choice) => await choice && await SettingsFlow.ResumeSave();

    internal static void LobbyOpened()
    {
        // New runs keep the screen up until the game's next screen is ready (HostSettledPatch); a save has no such hook.
        if (fromSave && MainMenuHooks.currentSync is { } panel && GodotObject.IsInstanceValid(panel.View)) panel.HostingSettled();
        fromSave = false;
    }

    // Choose what to share before the lobby and character select exist.
    [HarmonyPatch(typeof(NMultiplayerHostSubmenu), nameof(NMultiplayerHostSubmenu.StartHost))]
    private static class HostGatePatch
    {
        private static bool passing;

        // The arguments differ between game builds, so they are passed back as they came.
        private static bool Prefix(NMultiplayerHostSubmenu __instance, object[] __args, System.Reflection.MethodBase __originalMethod)
        {
            if (passing || !PartyContext.Lobby.Ready || MainMenuHooks.currentSync is not { } panel || !GodotObject.IsInstanceValid(panel.View))
            {
                sharingAsked = true;
                return true;
            }
            var args = (object[])__args.Clone();
            panel.OpenHostGate(() =>
            {
                if (!GodotObject.IsInstanceValid(__instance)) return;
                passing = true;
                try { __originalMethod.Invoke(__instance, args); }
                finally { passing = false; }
            });
            return false;
        }
    }
}
