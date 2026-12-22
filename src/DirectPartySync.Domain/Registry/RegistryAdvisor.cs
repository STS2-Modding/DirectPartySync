namespace DirectPartySync.Domain;

/// <summary>What a recommendation asks of the player:
/// Missing = install it; Update = a newer, compatible release exists; Incompatible = the installed version is not one the
/// entry accepts; Retire = the target MOD fixed the problem itself, so the patch can be disabled or removed.</summary>
internal enum AdviceStatus { Missing, Update, Incompatible, Retire }

/// <summary>One thing to tell the player. RecommendedVersion is the version to move to, when there is one (null for a
/// retired patch, or when no release is known to work here). Severity and Reason are the ones of this kind of advice,
/// not always those of the recommendation as a whole.</summary>
internal sealed record AdviceItem(RegistryAdvice Advice, AdviceStatus Status, string? InstalledVersion, string? RecommendedVersion,
    AdviceSeverity Severity, LocalizedText Reason, string? ReleasePage);

internal static class RegistryAdvisor
{
    /// <summary>The advice that applies to these installed MODs (id → version) and this game version, most severe first.
    /// <para>Every target has to be installed at a version the entry names, on a game version it names. A recommended item
    /// that is not installed is "install it"; one installed at a version the entry does not accept is "incompatible"; one at
    /// an accepted version is "update" only when a newer release exists and that release works with the game, with the
    /// installed target MODs and with this plugin API. Nothing newer is ever offered that is not known to work here, and
    /// one that fits no known release is left out rather than guessed. A MOD that is fixed upstream turns its installed patch
    /// into "retire". Advice for a target version the entry does not name is left out, since an updated MOD may have fixed
    /// the problem.</para>
    /// <para>With <paramref name="host"/> (the MOD versions of the host this player is joining) compatibility with the host
    /// outranks the newest release: the version to match is the host's, and nothing is offered that the host does not have.</para></summary>
    internal static AdviceItem[] Evaluate(ModRegistry registry, IReadOnlyDictionary<string, string?> installed, string? game,
        string? pluginApi = null, IReadOnlyDictionary<string, string?>? host = null)
    {
        var found = new List<AdviceItem>();
        foreach (var advice in registry.Advice)
        {
            bool has = installed.TryGetValue(advice.Add.Id, out string? have);
            if (Fixed(advice, installed))
            {
                if (has) found.Add(new AdviceItem(advice, AdviceStatus.Retire, have, null, AdviceSeverity.Recommended, advice.Reason, advice.Add.Latest?.Page()));
                continue;
            }
            if (advice.Game != null && !advice.Game.Matches(game)) continue;
            if (!advice.Targets.All(target => installed.TryGetValue(target.Id, out string? version) &&
                    (target.Versions == null || target.Versions.Matches(version)))) continue;
            var latest = advice.Add.Latest;
            bool accepted = has && (advice.Add.Versions == null || advice.Add.Versions.Matches(have));
            var item = host == null ? Own(advice, latest, has, have, accepted, installed, game, pluginApi) : Joining(advice, latest, has, have, accepted, host);
            if (item != null) found.Add(item);
        }
        return found.OrderBy(item => item.Severity).ThenBy(item => item.Advice.Add.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool Fixed(RegistryAdvice advice, IReadOnlyDictionary<string, string?> installed) =>
        advice.FixedIn != null && advice.FixedIn.Any(fix => installed.TryGetValue(fix.Id, out string? version) &&
            fix.Versions != null && fix.Versions.Matches(version));

    private static AdviceItem? Own(RegistryAdvice advice, AdviceLatest? latest, bool has, string? have, bool accepted,
        IReadOnlyDictionary<string, string?> installed, string? game, string? pluginApi)
    {
        bool usable = latest != null && Works(latest, installed, game, pluginApi);
        string? offer = usable ? latest!.Version : null;
        string? page = latest?.Page();
        if (!has)
            return latest != null && !usable ? null
                : new AdviceItem(advice, AdviceStatus.Missing, null, offer, advice.Severity, advice.Reason, page);
        if (!accepted) return new AdviceItem(advice, AdviceStatus.Incompatible, have, offer, advice.Severity, advice.Reason, page);
        if (usable && VersionRange.Compare(have, latest!.Version) < 0)
            return new AdviceItem(advice, AdviceStatus.Update, have, offer, latest.Severity ?? advice.Severity, latest.Reason ?? advice.Reason, page);
        return null;
    }

    private static AdviceItem? Joining(RegistryAdvice advice, AdviceLatest? latest, bool has, string? have, bool accepted,
        IReadOnlyDictionary<string, string?> host)
    {
        bool hostHas = host.TryGetValue(advice.Add.Id, out string? theirs);
        string? page = latest?.Page();
        if (!has) return hostHas ? new AdviceItem(advice, AdviceStatus.Missing, null, theirs, advice.Severity, advice.Reason, page) : null;
        if (!accepted) return new AdviceItem(advice, AdviceStatus.Incompatible, have, hostHas ? theirs : null, advice.Severity, advice.Reason, page);
        if (!hostHas || VersionRange.Compare(have, theirs) is not { } order || order == 0) return null;
        return new AdviceItem(advice, order < 0 ? AdviceStatus.Update : AdviceStatus.Incompatible, have, theirs, advice.Severity, advice.Reason, page);
    }

    /// <summary>Whether the newest release is known to work with this game, these MODs and this plugin API.</summary>
    private static bool Works(AdviceLatest latest, IReadOnlyDictionary<string, string?> installed, string? game, string? pluginApi) =>
        (latest.Game == null || latest.Game.Matches(game)) &&
        latest.Targets.All(target => installed.TryGetValue(target.Id, out string? version) && (target.Versions == null || target.Versions.Matches(version))) &&
        (latest.PluginApi == null || latest.PluginApi.Matches(pluginApi));
}
