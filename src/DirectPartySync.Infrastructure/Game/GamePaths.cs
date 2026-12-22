using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;

namespace DirectPartySync.Infrastructure;

internal static partial class GameFiles
{
    internal static readonly string Game = Path.GetDirectoryName(OS.GetExecutablePath())!;
    internal static readonly string Mods = Path.Combine(Game, "mods");
    internal static readonly string Work = Path.Combine(Game, "DirectPartySyncData");
    // Backups made before there was a journal kept SkinChanger's file under this name. Current syncs keep it
    // through the SkinChanger plugin's declaration; putting an old copy back needs no plugin.
    private static readonly string SkinChangerFile = Path.Combine(OS.GetUserDataDir(), "Gurio.SkinChanger", "skin_changer.json");
    private const string PartyPlan = "direct-party-plan.dps";
    private const string LegacyPartyPlan = "direct-party-plan.json";
    private const string ActiveBackup = "active-backup.txt";
    private const string AppliedPlugins = "direct-party-plugins.dat";
    private static readonly HashSet<string> SubscriptionSyncIds = new(StringComparer.OrdinalIgnoreCase)
        { "AutoModSubscriber", "HostModSync" };

    internal static string Build()
    {
        var release = JsonNode.Parse(File.ReadAllText(Path.Combine(Game, "release_info.json")))!;
        string? version = release["version"]?.GetValue<string>();
        string? commit = release["commit"]?.GetValue<string>();
        return !string.IsNullOrWhiteSpace(version) && !string.IsNullOrWhiteSpace(commit) ? $"{version}/{commit}" :
            throw new InvalidDataException(T("game.error.build"));
    }

    internal static string? SteamBranch() => !SteamParty.Ready ? null :
        Steamworks.SteamApps.GetCurrentBetaName(out string branch, 128) ? branch : "default";

    // Parts that plugins provide; set by the MOD at startup.
    internal static ISyncExtension Extension = null!;

    internal static string PlanPath(string root)
    {
        string path = Path.Combine(root, PartyPlan);
        return File.Exists(path) ? path : Path.Combine(root, LegacyPartyPlan);
    }
}
