using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>The plugins' part of a sync. <paramref name="modOf"/> names the MOD a plugin is in;
/// <paramref name="userData"/> is the folder their settings files are in.</summary>
internal sealed class PluginSync(ExtensionRegistry registry, Func<IPartyPlugin, (string Id, string Version)?> modOf,
    Func<string> userData, Action<string, Exception?> report)
{
    private sealed record Host(IReadOnlyList<SharedMod> SharedMods) : IHostContext;

    internal ModCategory? Category(ModFacts mod)
    {
        foreach (var (plugin, classifier) in registry.Capabilities<IModClassifier>())
        {
            try { if (classifier.Classify(mod) is { } known) return known; }
            catch (Exception error) { report($"{plugin.Id}: MOD を分類できません。", error); }
        }
        return null;
    }

    /// <summary>A failure stops the sharing: the set would reach the guests incomplete.</summary>
    internal string[] PackageFiles(string folder, IReadOnlyList<string> files) => registry.Capabilities<IPackageContributor>()
        .SelectMany(item => item.Value.Files(folder, files).ToArray()).ToArray();

    /// <summary>What the plugins here declare, and what the host's plugins declared for guests who lack them.</summary>
    internal string[] Preserved(Plan plan)
    {
        var mods = plan.Mods.Select(mod => mod.Id).ToArray();
        var here = registry.Capabilities<PreservedFiles>()
            .SelectMany(item => item.Value.Paths.Select(path => PlanRules.PreservedName(path, null)));
        var sent = (plan.Extensions?.Values ?? Enumerable.Empty<PlanExtension>())
            .SelectMany(extension => extension.Preserve ?? []).Select(path => PlanRules.PreservedName(path, mods));
        return here.Concat(sent).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal bool IsPlugin(string modId) => registry.Plugins.Any(plugin => modOf(plugin)?.Id == modId);

    /// <summary>The MOD that carries a plugin, by the plugin's ID; null when it is not loaded.</summary>
    internal string? ModIdOf(string pluginId) => registry.Plugin(pluginId) is { } plugin ? modOf(plugin)?.Id : null;

    /// <summary>MOD IDs to share besides the chosen ones: what plugins need, and the plugins of active features.</summary>
    internal string[] Needed(IReadOnlyList<SharedMod> shared)
    {
        var all = new List<SharedMod>(shared);
        foreach (var (plugin, contributor) in registry.Capabilities<IDependencyContributor>())
        {
            try
            {
                foreach (string id in contributor.Needs(shared))
                    if (!all.Any(mod => mod.Id == id)) all.Add(new SharedMod(id, ""));
            }
            catch (Exception error) { report($"{plugin.Id}: 依存を調べられません。", error); }
        }
        var plugins = FeatureEvaluator.Evaluate(registry, new Host(all), report)
            .Select(feature => registry.Plugin(feature.Plugin) is { } owner ? modOf(owner)?.Id : null).OfType<string>();
        return all.Skip(shared.Count).Select(mod => mod.Id).Concat(plugins).Distinct().ToArray();
    }

    /// <summary>A failing plugin stops the sharing: the host would otherwise announce a state it cannot describe.</summary>
    internal (PlanFeature[] Features, Dictionary<string, PlanExtension> Extensions) Capture(IReadOnlyList<SharedMod> shared)
    {
        var host = new Host(shared);
        var features = new List<PlanFeature>();
        var extensions = new Dictionary<string, PlanExtension>();
        foreach (var item in FeatureEvaluator.Evaluate(registry, host, report))
        {
            if (registry.Plugin(item.Plugin) is not { } plugin || modOf(plugin) is not { } mod) continue;
            features.Add(new PlanFeature(item.Plugin, mod.Id, item.Feature, item.Version.Major, item.Version.Minor,
                item.Required, item.Reason));
        }
        foreach (var (plugin, contributor) in registry.Capabilities<ISnapshotContributor>())
            if (features.Any(feature => feature.Plugin == plugin.Id) && contributor.Capture(host) is { } data)
                extensions.Add(plugin.Id, new PlanExtension(data.Schema, data.Data, data.Preserve?.ToArray()));
        return (features.ToArray(), extensions);
    }

    /// <summary>Before the restart only a plugin of exactly the version the host sends acts; the rest wait for the
    /// restart that loads it. A plugin in <paramref name="done"/> has had its turn.</summary>
    internal (Step[] Steps, string[] Plugins, bool Restart) Apply(Plan plan, ApplyPhase phase, IReadOnlySet<string> done)
    {
        var steps = new List<Step>();
        var applied = new List<string>();
        bool restart = false;
        foreach (var (id, extension) in plan.Extensions ?? [])
        {
            if (done.Contains(id) || Contributor(id) is not { } found || modOf(found.Plugin) is not { } mod) continue;
            if (phase == ApplyPhase.BeforeRestart && !plan.Mods.Any(entry => entry.Id == mod.Id && entry.Version == mod.Version))
                continue;
            using var scope = new ApplyScope(new PluginFiles(userData(), Declared(id), steps));
            restart |= found.Contributor.Apply(Data(extension), phase, scope) == ApplyOutcome.RestartRequired;
            applied.Add(id);
        }
        return (steps.ToArray(), applied.ToArray(), restart);
    }

    internal IEnumerable<string> Verify(Plan plan)
    {
        foreach (var (id, extension) in plan.Extensions ?? [])
        {
            if (id == PlanRules.SettingsExtension) continue;
            if (Contributor(id) is not { } found)
            {
                yield return T("plugin.verify.noHandler", id);
                continue;
            }
            foreach (string problem in found.Contributor.Verify(Data(extension)))
                yield return problem;
        }
    }

    internal IEnumerable<string> Describe() => Ask((_, contributor) => contributor.Describe());

    internal IEnumerable<string> Review(Plan plan) => Ask((id, contributor) =>
        plan.Extensions?.TryGetValue(id, out var extension) == true ? contributor.Review(Data(extension)) : []);

    private List<string> Ask(Func<string, IDiagnosticsContributor, IEnumerable<string>> question)
    {
        var lines = new List<string>();
        foreach (var (plugin, contributor) in registry.Capabilities<IDiagnosticsContributor>())
        {
            try { lines.AddRange(question(plugin.Id, contributor)); }
            catch (Exception error) { report($"{plugin.Id}: 診断できません。", error); }
        }
        return lines;
    }

    private (IPartyPlugin Plugin, ISnapshotContributor Contributor)? Contributor(string id)
    {
        foreach (var (plugin, contributor) in registry.Capabilities<ISnapshotContributor>())
            if (plugin.Id == id && registry.Plugin(id) is { } instance) return (instance, contributor);
        return null;
    }

    private static ExtensionData Data(PlanExtension extension) => new(extension.Schema, (JsonObject)extension.Data.DeepClone()) { Preserve = extension.Preserve };

    private string[] Declared(string id) => registry.Capabilities<SettingsFiles>()
        .Where(item => item.Plugin.Id == id).SelectMany(item => item.Value.Paths).ToArray();
}
