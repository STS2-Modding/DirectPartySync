using Godot;

namespace DirectPartySync.Infrastructure;

// MOD assemblies and PCKs cannot be unloaded, so a changed MOD set needs a new process.
// Start it automatically with the same arguments.
internal static class Restart
{
    internal static void Now(SceneTree tree)
    {
        if (OS.GetEnvironment("DPS_NO_RESTART") != "1")
        {
            // A lobby given at launch by an invite must not be joined again by every later restart.
            var args = OS.GetCmdlineArgs().ToList();
            for (int i = args.IndexOf("+connect_lobby"); i >= 0; i = args.IndexOf("+connect_lobby"))
                args.RemoveRange(i, Math.Min(2, args.Count - i));
            OS.SetRestartOnExit(true, args.ToArray());
        }
        tree.Quit();
    }
}
