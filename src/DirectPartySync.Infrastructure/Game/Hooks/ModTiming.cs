using System.Diagnostics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync.Infrastructure;

[HarmonyPatch(typeof(ModManager), "TryLoadMod")]
internal static class ModTiming
{
    internal static Dictionary<string, double> Milliseconds { get; } = new(StringComparer.Ordinal);

    private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();
    private static void Postfix(Mod __0, long __state)
    {
        if (__0.manifest?.id is string id)
            Milliseconds[id] = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
    }
}
