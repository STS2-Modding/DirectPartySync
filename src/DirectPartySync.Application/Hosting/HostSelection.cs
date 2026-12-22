namespace DirectPartySync.Application;

/// <summary>What the host's choices on the share screen amount to.</summary>
internal static class HostSelection
{
    internal static HashSet<string> Shared(IReadOnlyDictionary<string, ShareState> states) =>
        states.Where(row => row.Value != ShareState.Off).Select(row => row.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Required MODs the host keeps for itself.</summary>
    internal static HashSet<string> KeptToHost(IEnumerable<ShareCandidate> candidates, IReadOnlyDictionary<string, ShareState> states) =>
        candidates.Where(mod => mod.Required && states[mod.Id] == ShareState.Off)
            .Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
