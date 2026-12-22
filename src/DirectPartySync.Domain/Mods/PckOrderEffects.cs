namespace DirectPartySync.Domain;

// PCK paths establish possible overlap, but do not prove which runtime asset wins:
// cache state and other mods' mount hooks can change the final result.
internal static class PckOrderEffects
{
    internal static Msg[] Describe(IReadOnlyDictionary<string, Inspection> inspected,
        IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var oldRank = before.Distinct(StringComparer.Ordinal).Select((id, rank) => (id, rank))
            .ToDictionary(x => x.id, x => x.rank, StringComparer.Ordinal);
        var newRank = after.Distinct(StringComparer.Ordinal).Select((id, rank) => (id, rank))
            .ToDictionary(x => x.id, x => x.rank, StringComparer.Ordinal);
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (id, scan) in inspected)
        {
            if (!oldRank.ContainsKey(id) || !newRank.ContainsKey(id)) continue;
            foreach (string path in scan.Packs.SelectMany(pack => pack.Resources ?? []).Distinct(StringComparer.Ordinal))
            {
                if (!owners.TryGetValue(path, out var mods)) owners[path] = mods = new(StringComparer.Ordinal);
                mods.Add(id);
            }
        }
        var changes = new Dictionary<(string First, string Second), (int Count, string Example)>();
        foreach (var (path, mods) in owners)
        {
            if (mods.Count < 2) continue;
            string[] ids = mods.Order(StringComparer.Ordinal).ToArray();
            for (int a = 0; a < ids.Length; a++)
            for (int b = a + 1; b < ids.Length; b++)
            {
                string first = ids[a], second = ids[b];
                if ((oldRank[first] < oldRank[second]) == (newRank[first] < newRank[second])) continue;
                var key = (first, second);
                var existing = changes.GetValueOrDefault(key);
                changes[key] = (existing.Count + 1, existing.Example ?? path);
            }
        }
        return changes.OrderByDescending(entry => entry.Value.Count).ThenBy(entry => entry.Key.First, StringComparer.Ordinal)
            .Select(entry => new Msg("diag.pck.order", entry.Key.First, entry.Key.Second, entry.Value.Count, entry.Value.Example))
            .ToArray();
    }
}
