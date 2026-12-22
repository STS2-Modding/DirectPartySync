using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;

namespace DirectPartySync.Infrastructure;

internal static partial class GameFiles
{
    /// <summary>What <see cref="Verify"/> returns when nothing differs.</summary>
    internal static string VerifiedText => T("verify.match");

    internal static bool MatchesActivePlan(Plan offered)
    {
        string path = PlanPath(Path.Combine(Mods, PlanRules.InstalledFolder));
        if (!File.Exists(path)) return false;
        try
        {
            using var file = File.OpenRead(path);
            var active = PlanRules.ReadPlan(file, Build());
            if (PlanComparison.Difference(active, offered) is { } difference) return Differs(difference.ToString());
            string result = Verify();
            return result == VerifiedText || Differs(result);
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException)
        { return Differs(error.Message); }

        // Why a restart is asked for, for the log.
        static bool Differs(string what)
        {
            GD.Print($"[DirectPartySync] restart needed: {what}");
            return false;
        }
    }

    /// <param name="deep">False checks only which MODs are loaded, in which order and version: no hashing, so it is cheap
    /// enough for the main menu.</param>
    internal static string Verify(bool deep = true)
    {
        string root = Path.Combine(Mods, PlanRules.InstalledFolder);
        string expected = PlanPath(root);
        if (!File.Exists(expected))
            return "";
        using var file = File.OpenRead(expected);
        var plan = PlanRules.ReadPlan(file, Build());
        var wanted = plan.Mods.Where(m => m.LoadedOrder >= 0).OrderBy(m => m.LoadedOrder).ToArray();
        var loaded = ModManager.GetLoadedMods().Where(m => m.manifest != null).ToArray();
        var wantedIds = wanted.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var actual = loaded.Where(m => wantedIds.Contains(m.manifest!.id!)).ToArray();
        var errors = new List<string>();
        foreach (var mod in wanted)
        {
            var match = actual.FirstOrDefault(m => m.manifest!.id == mod.Id);
            if (match == null)
                errors.Add(T("verify.notLoaded", mod.Id));
            else if ((match.manifest!.version ?? "") != mod.Version || !PlanRules.Inside(root, match.path))
                errors.Add(T("verify.otherVersion", mod.Id));
            else if (deep && mod.Assemblies != null)
            {
                var found = AssemblyInventory(match);
                if (!PlanRules.SameAssemblies(mod, found, plan.Files!, root))
                    errors.Add(T("verify.assemblyHash", mod.Id));
                else if (found.Any(assembly => assembly.Sha256 == null && !PlanRules.Rebuilt(mod, assembly, plan.Files!, root)))
                    errors.Add(T("verify.assemblyNoFile", mod.Id));
            }
        }
        foreach (var entry in plan.Mods.Where(m => m.LoadedOrder < 0 && m.Assemblies != null))
            if (loaded.Any(mod => mod.manifest!.id == entry.Id))
                errors.Add(T("verify.notOnHost", entry.Id));
        if (!wanted.Select(m => m.Id).SequenceEqual(actual.Select(m => m.manifest!.id!)))
            errors.Add(T("verify.order", string.Join(" → ", actual.Select(m => m.manifest!.id)), string.Join(" → ", wanted.Select(m => m.Id))));
        foreach (var extra in loaded.Where(m => m.manifest!.affectsGameplay && !wantedIds.Contains(m.manifest.id!)))
            errors.Add(T("verify.extraGameplay", extra.manifest!.id));
        foreach (var payload in deep ? plan.Files! : [])
        {
            string path = Path.Combine(root, payload.Path);
            SafeFiles.CheckPath(root, path);
            if (!File.Exists(path) || new FileInfo(path).Length != payload.Size || SafeFiles.Hash(path) != payload.Sha256)
                errors.Add(T("verify.fileChanged", payload.Path));
        }
        if (deep) errors.AddRange(Extension.Verify(plan));
        return errors.Count == 0 ? VerifiedText : string.Join("\n", errors);
    }
}
