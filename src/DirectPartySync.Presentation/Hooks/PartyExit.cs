using Godot;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace DirectPartySync.Presentation;

// Synchronising changes the participant's own MOD setup. Once they are back on the main
// menu, offer to put it back instead of leaving it for them to remember.
internal static class PartyExit
{
    private static NMainMenu? joinedFrom;
    private static bool joined, enteredLobby, started, asking;

    internal static void Joined(NMainMenu? menu)
    {
        joinedFrom = menu;
        joined = true;
        enteredLobby = false;
    }

    // Called whenever a main menu appears or its submenus change.
    internal static void Check(NMainMenu menu)
    {
        bool submenu = menu.SubmenuStack?.SubmenusOpen == true;
        if (joined && submenu) enteredLobby = true;
        if (submenu || asking || !PartyContext.Files.CanRestore) return;
        bool first = !started;
        started = true;
        // Left the lobby, or came back to a new main menu after a run.
        bool left = joined && (enteredLobby || menu != joinedFrom);
        // A fresh start that is still waiting to rejoin is the restart made in order to join, so do not ask then.
        // A ticket that was already used or given up must not silence the question.
        bool leftover = first && PartyContext.Trust.Resume is not { Pending: true };
        if (!left && !leftover) return;
        joined = false;
        asking = true;
        menu.GetTree().CreateTimer(2).Timeout += () => Ask(menu);
    }

    private static async void Ask(NMainMenu menu)
    {
        try
        {
            if (!GodotObject.IsInstanceValid(menu) || !menu.IsInsideTree() || menu.SubmenuStack?.SubmenusOpen == true) return;
            string changed = PartyContext.Files.QuickVerify();
            if (!await GameDialog.Confirm(T("exit.title"),
                    T("exit.body.left") + "\n" +
                    (changed.Length == 0 ? "" : T("exit.body.changed") + "\n" +
                        string.Join("\n", changed.Split('\n').Take(4)) + "\n") +
                    T("exit.body.kept") + "\n\n" + T("exit.body.cancel"), T("exit.confirm"), CancellationToken.None)) return;
            if (!await GameDialog.Restore(CancellationToken.None)) return;
            PartyContext.Game.Restart();
        }
        catch (Exception error)
        {
            GD.PushWarning($"[DirectPartySync] {error}");
            if (GodotObject.IsInstanceValid(menu) && menu.IsInsideTree())
                await GameDialog.Confirm(T("exit.failed"), DescribeBase(error), "", CancellationToken.None,
                    allowConfirmation: false);
        }
        finally { asking = false; }
    }
}
