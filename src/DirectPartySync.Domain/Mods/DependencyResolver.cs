namespace DirectPartySync.Domain;

internal sealed record SortNode(string Id, string[] Dependencies, string[] AssemblyProviders);
internal sealed record OrderResult(string[] Order, Msg[] Reasons, Msg[] Warnings, bool HasCycle);

internal static class DependencyResolver
{
    // Disabled entries keep their configured slots; proposing an order must not
    // silently move them or change their future priority when re-enabled.
    internal static T[] ReorderEnabled<T>(IEnumerable<T> items, Func<T, bool> enabled, Func<T, string> id,
        IReadOnlyList<string> order)
    {
        var result = items.ToArray();
        var rank = order.Distinct(StringComparer.Ordinal).Select((key, index) => (key, index))
            .ToDictionary(x => x.key, x => x.index, StringComparer.Ordinal);
        var sorted = result.Where(enabled).OrderBy(item => rank.GetValueOrDefault(id(item), int.MaxValue)).ToArray();
        int next = 0;
        for (int i = 0; i < result.Length; i++)
            if (enabled(result[i])) result[i] = sorted[next++];
        return result;
    }

    // Libraries and frameworks are preferred first. Declared dependencies still decide the
    // final order; this only settles ties between otherwise unrelated MODs.
    internal static (string[] Preferred, Msg[] Reasons) LibrariesFirst(IReadOnlyList<SortNode> nodes,
        IEnumerable<string> preferred, Func<string, bool> knownLibrary)
    {
        var needed = nodes.SelectMany(node => node.Dependencies.Concat(node.AssemblyProviders)).ToHashSet(StringComparer.Ordinal);
        var order = preferred.Where(nodes.Select(node => node.Id).Contains).Distinct(StringComparer.Ordinal).ToArray();
        bool Library(string id) => needed.Contains(id) || knownLibrary(id);
        var result = order.Where(Library).Concat(order.Where(id => !Library(id))).ToArray();
        var reasons = result.Select((id, index) => (id, index)).Where(row => Library(row.id) && Array.IndexOf(order, row.id) > row.index)
            .Select(row => new Msg("order.libraryFirst", row.id)).ToArray();
        return (result, reasons);
    }

    // Problems that would stop a MOD from loading with the current choices.
    internal static Msg[] Problems(IReadOnlyList<SortNode> enabled, IReadOnlyCollection<string> installed)
    {
        var active = enabled.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var result = enabled.SelectMany(node => node.Dependencies.Where(id => !active.Contains(id)).Select(id =>
            installed.Contains(id) ? new Msg("order.depDisabled", node.Id, id) : new Msg("order.depMissing", node.Id, id))).ToList();
        var sorted = Sort(enabled.Select(node => node with { AssemblyProviders = [] }), []);
        if (sorted.HasCycle) result.AddRange(sorted.Warnings.Where(line => line.Key == "order.cycle"));
        return result.Distinct().ToArray();
    }

    internal static string[] BlockedDisables(IEnumerable<SortNode> enabledMods, IEnumerable<string> enabledIds,
        IEnumerable<string> disabledIds)
    {
        var active = enabledIds.ToHashSet(StringComparer.Ordinal);
        var disabled = disabledIds.Where(id => !active.Contains(id)).ToHashSet(StringComparer.Ordinal);
        return enabledMods.Where(mod => active.Contains(mod.Id))
            .SelectMany(mod => mod.Dependencies.Where(disabled.Contains).Select(dependency => $"{mod.Id} → {dependency}"))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static OrderResult Sort(IEnumerable<SortNode> input, IEnumerable<string> preferred)
    {
        var nodes = input.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var order = preferred.Concat(nodes.Keys).Where(nodes.ContainsKey).Distinct().ToArray();
        var rank = order.Select((id, index) => (id, index)).ToDictionary(entry => entry.id, entry => entry.index);
        var edges = order.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal));
        var incoming = order.ToDictionary(id => id, _ => 0);
        var reasons = new List<Msg>();
        var warnings = new List<Msg>();
        foreach (var node in nodes.Values)
        {
            foreach (string dependency in node.Dependencies.Distinct())
            {
                if (!nodes.ContainsKey(dependency))
                    warnings.Add(new Msg("order.depUnavailable", node.Id, dependency));
                else
                    Add(dependency, node.Id, new Msg("order.evidence.manifest"));
            }
        }
        foreach (var node in nodes.Values)
        foreach (string provider in node.AssemblyProviders.Distinct())
        {
            if (!nodes.ContainsKey(provider) || provider == node.Id || edges[provider].Contains(node.Id))
                continue;
            if (Reaches(node.Id, provider))
            {
                warnings.Add(new Msg("order.dllConflict", node.Id, provider));
                continue;
            }
            Add(provider, node.Id, new Msg("order.evidence.dll"));
        }
        var ready = new PriorityQueue<string, int>();
        foreach (string id in order)
            if (incoming[id] == 0)
                ready.Enqueue(id, rank[id]);
        var sorted = new List<string>();
        while (ready.TryDequeue(out string? id, out _))
        {
            sorted.Add(id);
            foreach (string dependent in edges[id])
                if (--incoming[dependent] == 0)
                    ready.Enqueue(dependent, rank[dependent]);
        }
        bool cycle = sorted.Count != nodes.Count;
        if (cycle)
            warnings.Add(new Msg("order.cycle", string.Join(", ", order.Where(id => incoming[id] > 0))));
        return new OrderResult(cycle ? order : sorted.ToArray(), reasons.ToArray(), warnings.ToArray(), cycle);

        void Add(string before, string after, Msg evidence)
        {
            if (!edges[before].Add(after))
                return;
            incoming[after]++;
            if (rank[before] > rank[after])
                reasons.Add(new Msg("order.reason", before, after, evidence));
        }

        bool Reaches(string start, string target)
        {
            var remaining = new Stack<string>();
            var seen = new HashSet<string>();
            remaining.Push(start);
            while (remaining.TryPop(out string? next))
            {
                if (next == target)
                    return true;
                if (seen.Add(next))
                    foreach (string child in edges[next])
                        remaining.Push(child);
            }
            return false;
        }
    }
}
