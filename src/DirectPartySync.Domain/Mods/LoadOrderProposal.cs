namespace DirectPartySync.Domain;

internal static class LoadOrderManager
{
    internal static OrderResult Propose(ManagedMod[] catalog, ModChoice[] chosen, IReadOnlyDictionary<string, Inspection> inspected,
        Func<string, bool>? library = null)
    {
        var enabled = chosen.Where(item => item.Enabled).Select(item => (item.Id, item.Source)).ToHashSet();
        var candidates = catalog.Where(item => enabled.Contains((item.Id, item.Source)))
            .GroupBy(item => item.Id).Select(group => group.OrderByDescending(item => item.LoadedOrder >= 0).First()).ToArray();
        var declared = candidates.SelectMany(item => inspected.GetValueOrDefault(item.Id)?.Binaries
            .Where(binary => binary.Assembly != null).Select(binary => (Name: binary.Assembly!, item.Id)) ?? [])
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Id).Distinct().Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
        var nodes = candidates.Select(item => new SortNode(item.Id, item.Dependencies,
            (inspected.GetValueOrDefault(item.Id)?.Binaries.SelectMany(binary => binary.References) ?? [])
                .Where(declared.ContainsKey).Select(reference => declared[reference]).Distinct().ToArray()));
        var (preferred, reasons) = DependencyResolver.LibrariesFirst(nodes.ToArray(), chosen.Select(item => item.Id), library ?? (_ => false));
        var result = DependencyResolver.Sort(nodes, preferred);
        return result with { Reasons = reasons.Concat(result.Reasons).ToArray() };
    }
}
