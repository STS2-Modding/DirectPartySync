namespace DirectPartySync.Application;

/// <summary>One notice as the title screen and the host's share screen show it. All wording and addresses are settled here.
/// RecommendedVersion is the version to move to, when one is known to work here; Link is the release page when there is
/// one, else the page the MOD is fetched from.</summary>
internal sealed record AdviceCard(string Id, string Name, AdviceKind Kind, AdviceSeverity Severity, AdviceStatus Status,
    string? InstalledVersion, string? RecommendedVersion, string Reason, string[] Targets, string? Link, string Situation,
    string Told = "");

/// <summary>Holds the registry the game is using and keeps it fresh. Data comes from the copy inside the MOD, then from the
/// cache if that is newer, then from the network in the background. A failure at any step leaves the last good data
/// in place: the registry only informs, so nothing waits for it and nothing depends on it being reachable.</summary>
internal sealed class RegistryService(IRegistryStore store, IRegistryProvider? provider, Action<string> log)
{
    private ModRegistry current = ModRegistry.Empty;
    private int fetching;
    private Dictionary<string, string>? ignored;

    internal ModRegistry Current => Volatile.Read(ref current);

    /// <summary>The bundled copy, replaced by the cached one if that is not older.</summary>
    internal void Load()
    {
        var best = TryParse("bundled", store.Bundled) ?? ModRegistry.Empty;
        if (TryParse("cache", store.Cache) is { } cached && string.CompareOrdinal(cached.Updated, best.Updated) >= 0) best = cached;
        Volatile.Write(ref current, best);
    }

    /// <summary>Fetches the registry. Returns whether newer data is now in use. Never throws; a second call while one is
    /// running does nothing.</summary>
    internal async Task<bool> Refresh(CancellationToken stop)
    {
        if (provider == null || Interlocked.Exchange(ref fetching, 1) == 1) return false;
        try
        {
            string text = await provider.Fetch(stop);
            var fetched = RegistryParser.Parse(text);
            if (string.CompareOrdinal(fetched.Updated, Current.Updated) < 0)
            {
                log("registry: the fetched data is older than the data in use; ignored");
                return false;
            }
            try { store.SaveCache(text); }
            catch (Exception error) { log("registry: the cache could not be written: " + error.Message); }
            Volatile.Write(ref current, fetched);
            return true;
        }
        catch (Exception error)
        {
            log("registry: keeping the data in use: " + error.Message);
            return false;
        }
        finally { Interlocked.Exchange(ref fetching, 0); }
    }

    /// <summary>What to tell the player about these installed MODs, in the player's language, less what the player hid.
    /// <paramref name="pluginApi"/> is this MOD's plugin API version. <paramref name="host"/> is set only while joining a
    /// host: then the host's versions decide, not the newest release.</summary>
    internal AdviceCard[] Advice(IEnumerable<InstalledMod> installed, string? gameBuild, string? locale, string? pluginApi = null,
        IReadOnlyDictionary<string, string?>? host = null) =>
        Items(installed, gameBuild, pluginApi, host, locale, told: false);

    /// <summary>What the title screen tells: <see cref="Advice"/> less what it told before in the same situation.</summary>
    internal AdviceCard[] News(IEnumerable<InstalledMod> installed, string? gameBuild, string? locale, string? pluginApi = null) =>
        Items(installed, gameBuild, pluginApi, null, locale, told: true);

    private AdviceCard[] Items(IEnumerable<InstalledMod> installed, string? gameBuild, string? pluginApi,
        IReadOnlyDictionary<string, string?>? host, string? locale, bool told)
    {
        var mods = installed.GroupBy(mod => mod.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key,
            group => group.First(), StringComparer.OrdinalIgnoreCase);
        var versions = mods.ToDictionary(row => row.Key, row => row.Value.Version, StringComparer.OrdinalIgnoreCase);
        var registry = Current;
        string? game = gameBuild?.Split('/')[0];
        string Name(string id) => registry.Mods.FirstOrDefault(mod => mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ??
            mods.GetValueOrDefault(id)?.Name ?? id;
        return RegistryAdvisor.Evaluate(registry, versions, game, pluginApi, host)
            .Where(item => !AdviceIgnore.IsIgnored(item, Ignored(), versions) && !(told && AdviceIgnore.IsTold(item, Ignored(), versions)))
            .Select(item => new AdviceCard(item.Advice.Id, item.Advice.Add.Name, item.Advice.Add.Kind, item.Severity, item.Status,
                item.InstalledVersion, item.RecommendedVersion, item.Reason.Pick(locale),
                item.Advice.Targets.Select(target => Name(target.Id)).ToArray(),
                item.ReleasePage ?? item.Advice.Add.Sources.Link(), AdviceIgnore.Situation(item, versions),
                Told: AdviceIgnore.Told(item))).ToArray();
    }

    /// <summary>Notes that the title screen told the player this, so that it is not told again in the same situation.
    /// The share screen still lists it.</summary>
    internal void MarkTold(IEnumerable<AdviceCard> cards)
    {
        var all = new Dictionary<string, string>(Ignored());
        foreach (var card in cards) all[card.Told] = card.Situation;
        ignored = all;
        try { store.SaveIgnored(all); }
        catch (Exception error) { log("registry: the notice could not be remembered: " + error.Message); }
    }

    /// <summary>Hides this advice until the situation it was given for changes.</summary>
    internal void Ignore(AdviceCard card)
    {
        var all = new Dictionary<string, string>(Ignored()) { [card.Id] = card.Situation };
        ignored = all;
        try { store.SaveIgnored(all); }
        catch (Exception error) { log("registry: the choice could not be saved: " + error.Message); }
    }

    private Dictionary<string, string> Ignored()
    {
        if (ignored != null) return ignored;
        try { ignored = store.Ignored(); }
        catch (Exception error)
        {
            log("registry: the hidden advice could not be read: " + error.Message);
            ignored = [];
        }
        return ignored;
    }

    private ModRegistry? TryParse(string what, Func<string?> read)
    {
        try { return read() is { } text ? RegistryParser.Parse(text) : null; }
        catch (Exception error)
        {
            log($"registry: the {what} copy is not usable: {error.Message}");
            return null;
        }
    }
}
