using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>What the host announces in the plan. Features for one player only are never announced.</summary>
internal static class FeatureEvaluator
{
    internal sealed record Announced(string Plugin, string Feature, FeatureVersion Version, bool Required, string Reason);

    internal static Announced[] Evaluate(ExtensionRegistry registry, IHostContext host, Action<string, Exception?> report)
    {
        var result = new List<Announced>();
        foreach (var (plugin, feature) in registry.Capabilities<IFeature>())
        {
            try
            {
                var descriptor = feature.Descriptor;
                if (descriptor.Scope is FeatureScope.Local or FeatureScope.HostOnly) continue;
                var state = feature.Evaluate(host);
                if (!state.Active) continue;
                result.Add(new Announced(plugin.Id, descriptor.Id, descriptor.Version,
                    descriptor.Scope == FeatureScope.RequiredWhenActive || state.Required, state.Reason));
            }
            catch (Exception error) { report($"{plugin.Id}: 参加区分を判定できません。", error); }
        }
        return result.ToArray();
    }
}
