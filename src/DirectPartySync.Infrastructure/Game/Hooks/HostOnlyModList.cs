using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync.Infrastructure;

// Gameplay MODs the host keeps but chose not to share. The game compares MOD lists on both ends
// when someone joins, so they are left out of what the host announces; guests need no change.
// The game's own checksum during a run is untouched and will still catch a real difference.
[HarmonyPatch(typeof(ModManager), nameof(ModManager.GetGameplayRelevantModNameList))]
internal static class HostOnly
{
    // "id-version", as the game writes them.
    internal static readonly HashSet<string> Hidden = new(StringComparer.Ordinal);

    // Loading a multiplayer save takes this list before the host has chosen what to share, and keeps it.
    private static readonly List<WeakReference<List<string>>> Handed = [];

    private static void Postfix(List<string>? __result)
    {
        if (__result == null) return;
        if (SteamParty.Prepared) __result.RemoveAll(Hidden.Contains);
        else
        {
            Handed.RemoveAll(entry => !entry.TryGetTarget(out _));
            Handed.Add(new WeakReference<List<string>>(__result));
        }
    }

    // After the choice: take the hidden MODs out of the lists already handed out.
    internal static void ApplyToHanded()
    {
        int lists = 0, removed = 0;
        foreach (var entry in Handed)
            if (entry.TryGetTarget(out var list))
            {
                lists++;
                removed += list.RemoveAll(Hidden.Contains);
            }
        Handed.Clear();
        Godot.GD.Print($"[DPS HostOnly] hidden={string.Join(",", Hidden)} earlierLists={lists} removed={removed}");
    }
}
