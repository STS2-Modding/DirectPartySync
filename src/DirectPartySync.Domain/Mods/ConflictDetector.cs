namespace DirectPartySync.Domain;

internal static class ConflictDetector
{
    internal static IEnumerable<Msg> Find(IReadOnlyDictionary<string, Inspection> inspected) => inspected
        .SelectMany(item => item.Value.Packs.SelectMany(pack => (pack.Resources ?? []).Select(path => (item.Key, Path: path))))
        .GroupBy(item => item.Path, StringComparer.Ordinal)
        .Where(group => group.Select(item => item.Key).Distinct().Count() > 1)
        .Select(group => new Msg("diag.conflict.override", group.Key, string.Join(", ", group.Select(item => item.Key).Distinct())));
}
