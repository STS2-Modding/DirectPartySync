namespace DirectPartySync.Domain;

/// <summary>What the player chose to hide. An ignore is remembered together with the situation it was given for (the
/// versions of the target MODs and of the recommended one, the kind of advice and the version it points to), so it ends when
/// any of them changes. The same notice is therefore never shown again, and a different one is.</summary>
internal static class AdviceIgnore
{
    internal static string Situation(AdviceItem item, IReadOnlyDictionary<string, string?> installed) =>
        string.Join("|", item.Advice.Targets.Select(target => target.Id + "=" + installed.GetValueOrDefault(target.Id))) + "|" +
        item.Advice.Add.Id + "=" + item.InstalledVersion + "|" + item.Status + "|" + item.RecommendedVersion +
        string.Concat((item.Advice.FixedIn ?? []).Select(fix => "|" + fix.Id + "=" + installed.GetValueOrDefault(fix.Id)));

    /// <summary>The key a note that the title screen already told the player is kept under. It is separate from hiding, so
    /// that the host's share screen still lists what was only told once.</summary>
    internal static string Told(AdviceItem item) => "told:" + item.Advice.Id;

    internal static bool IsIgnored(AdviceItem item, IReadOnlyDictionary<string, string> ignored,
        IReadOnlyDictionary<string, string?> installed) =>
        ignored.TryGetValue(item.Advice.Id, out string? situation) && situation == Situation(item, installed);

    internal static bool IsTold(AdviceItem item, IReadOnlyDictionary<string, string> ignored,
        IReadOnlyDictionary<string, string?> installed) =>
        ignored.TryGetValue(Told(item), out string? situation) && situation == Situation(item, installed);
}
