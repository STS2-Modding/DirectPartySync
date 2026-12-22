using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.ModdingScreen;

namespace DirectPartySync.Presentation;

// The way into this mod's own screens: buttons on the game's MOD screen, shown when
// Direct Party Sync is the selected MOD, in place of buttons floating over the main menu.
[HarmonyPatch(typeof(NModInfoContainer), nameof(NModInfoContainer.Fill))]
internal static class ModScreenEntry
{
    internal const string Name = "DpsEntry";
    internal static Action? OpenSync;

    private static void Postfix(NModInfoContainer __instance, Mod mod)
    {
        var entry = __instance.GetNodeOrNull<VBoxContainer>(Name);
        if (entry == null)
        {
            entry = new VBoxContainer { Name = Name, Theme = GameTheme.Get() };
            entry.AddThemeConstantOverride("separation", 10);
            __instance.AddChild(entry);
            entry.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide); // the gap under the MOD name
            entry.OffsetLeft = 40;
            entry.OffsetRight = -40;
            entry.OffsetTop = 180;
            entry.OffsetBottom = 440;
            // Diagnostics and trusted hosts are here unless a plugin has them on another screen.
            var buttons = new List<(string Text, Action Open)> { (T("modscreen.sync"), () => OpenSync?.Invoke()) };
            if (!PartyContext.ToolsElsewhere())
                buttons.AddRange([(T("modscreen.diagnose"), Tools.Diagnose), (T("trust.title"), Tools.Hosts)]);
            foreach (var (text, open) in buttons)
            {
                var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 74) };
                button.AddThemeFontSizeOverride("font_size", 26);
                button.Pressed += open;
                entry.AddChild(button);
            }
        }
        entry.Visible = mod.manifest?.id == PlanRules.Name;
    }
}
