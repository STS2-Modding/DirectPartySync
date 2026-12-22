using DirectPartySync.Infrastructure;
using DirectPartySync.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync;

[ModInitializer(nameof(Initialize))]
public static class Main
{
    public static void Initialize()
    {
        try
        {
            if (!GameEnvironment.Supported())
            {
                GD.PushWarning("[DirectPartySync] この版の対応ビルドは v0.115.0/5b7e59a8 です。");
                return;
            }
            Composition.Wire();
            var harmony = new Harmony("DirectPartySync");
            foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Main).Assembly))
                // Only annotated classes: the processor would otherwise take a method that happens to be
                // called Prepare or Cleanup for a patch helper and throw.
                if (type.IsDefined(typeof(HarmonyPatch), false))
                    harmony.CreateClassProcessor(type).Patch();
            try { PartyContext.Startup.Begin(); }
            catch (Exception error) { GD.PushWarning($"[DPS Recovery] {error}"); }
        }
        catch (Exception error) { GD.PushError($"[DirectPartySync] {error}"); }
    }
}
