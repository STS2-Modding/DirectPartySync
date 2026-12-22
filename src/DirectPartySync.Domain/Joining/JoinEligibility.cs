namespace DirectPartySync.Domain;

internal enum JoinKind { New, Changed, Have, Disabled }

/// <summary>What the host's plan means for the one who joins. Nothing here changes anything.</summary>
internal static class JoinEligibility
{
    /// <summary>Gameplay MODs, plugins of required features, and everything they depend on, also through optional ones.</summary>
    internal static HashSet<string> Required(Plan plan)
    {
        var required = new HashSet<string>(plan.Mods.Where(mod => mod.AffectsGameplay).Select(mod => mod.Id), StringComparer.OrdinalIgnoreCase);
        required.UnionWith((plan.Features ?? []).Where(feature => feature.Required).Select(feature => feature.Mod));
        var unresolved = new Queue<string>(required);
        var byId = plan.Mods.ToDictionary(mod => mod.Id, StringComparer.OrdinalIgnoreCase);
        while (unresolved.TryDequeue(out string? id))
            if (byId.TryGetValue(id, out var mod))
                foreach (var dep in mod.Dependencies ?? [])
                    if (required.Add(dep.Id)) unresolved.Enqueue(dep.Id);
        return required;
    }

    /// <param name="matches">Files of the plan that are already here.</param>
    internal static JoinKind Kind(Plan plan, Entry mod, IReadOnlySet<string> matches, IReadOnlySet<string> installed)
    {
        var files = plan.Files!.Where(file => file.Path.StartsWith(mod.Folder + "/", StringComparison.Ordinal)).ToArray();
        return files.Length > 0 && files.All(file => matches.Contains(file.Path)) ? JoinKind.Have
            : installed.Contains(mod.Id) ? JoinKind.Changed : JoinKind.New;
    }
}
