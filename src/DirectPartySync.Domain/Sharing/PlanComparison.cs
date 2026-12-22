using System.Text.Json;
using System.Text.Json.Nodes;

namespace DirectPartySync.Domain;

/// <summary>Whether what is already applied is what the host offers now; optional parts that were declined
/// do not count.</summary>
internal static class PlanComparison
{
    /// <summary>What differs, or null.</summary>
    internal static Msg? Difference(Plan active, Plan offered)
    {
        var optional = PlanRules.OptionalFolders(offered);
        var selected = active.Mods.Select(mod => mod.Id).ToHashSet(StringComparer.Ordinal);
        if (!active.Mods.Select(mod => (mod.Id, mod.Version, mod.Enabled, mod.LoadedOrder))
            .SequenceEqual(offered.Mods.Where(mod => selected.Contains(mod.Id) || !optional.Contains(mod.Folder ?? ""))
                .Select(mod => (mod.Id, mod.Version, mod.Enabled, mod.LoadedOrder)))) return new Msg("plan.diff.mods");
        var paths = active.Files!.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        if (!active.Files!.SequenceEqual(offered.Files!.Where(file => paths.Contains(file.Path) ||
            !optional.Contains(file.Path.Split('/', 2)[0])))) return new Msg("plan.diff.files");
        // The values of other MODs' settings are not files: they are put in effect at the join, so a changed value
        // is no reason to install again.
        if (!JsonNode.DeepEquals(System.Text.Json.JsonSerializer.SerializeToNode(WithoutSettings(active)),
                System.Text.Json.JsonSerializer.SerializeToNode(WithoutSettings(offered))) ||
            !JsonNode.DeepEquals(System.Text.Json.JsonSerializer.SerializeToNode(active.Gameplay),
                System.Text.Json.JsonSerializer.SerializeToNode(offered.Gameplay))) return new Msg("plan.diff.settings");
        return null;

        static Dictionary<string, PlanExtension>? WithoutSettings(Plan plan) =>
            plan.Extensions?.Where(pair => pair.Key != PlanRules.SettingsExtension).ToDictionary(pair => pair.Key, pair => pair.Value);
    }
}
