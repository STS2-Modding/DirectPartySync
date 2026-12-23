using System.Text.RegularExpressions;

namespace DirectPartySync.Domain;

internal enum SyncPolicy { Shared, Optional, Local }

/// <summary>How sure the registry is about an entry's category. Only a confirmed entry can decide anything: an inferred
/// one is a guess from tags and words, and an unverified one has nothing behind it.</summary>
internal enum Classification { Confirmed, Inferred, Unverified }
internal enum AdviceSeverity { Critical, Recommended, Optional }
internal enum AdviceKind { Mod, Patch, Plugin }

/// <summary>Text in several languages. A reader gets the player's language, then the registry's own base language, then
/// English, then whatever exists, so that no language has to be known in advance.</summary>
internal sealed class LocalizedText(IReadOnlyDictionary<string, string> values, string baseLanguage)
{
    internal IReadOnlyDictionary<string, string> Values { get; } = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);

    internal string Pick(string? locale)
    {
        foreach (string? tag in new[] { locale, Language(locale), baseLanguage, "en" })
            if (!string.IsNullOrEmpty(tag) && Values.TryGetValue(tag.Replace('_', '-'), out string? text)) return text;
        return Values.Values.FirstOrDefault() ?? "";
    }

    private static string? Language(string? locale) => locale?.Replace('_', '-').Split('-')[0];
}

/// <summary>Where a MOD can be fetched from. Only a link that passes <see cref="Link"/> is ever opened.</summary>
internal sealed record RegistrySources(string? WorkshopId, string? WorkshopUrl, string? NexusUrl, string? Repository)
{
    internal static readonly RegistrySources None = new(null, null, null, null);
    private static readonly Regex Digits = new(@"^\d{1,20}$", RegexOptions.CultureInvariant);
    private static readonly Regex RepositoryName = new(@"^[A-Za-z0-9._-]{1,100}/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);

    /// <summary>The first usable https page: Steam Workshop, then Nexus, then the repository on GitHub.</summary>
    internal string? Link()
    {
        if (Checked(WorkshopUrl, "steamcommunity.com") is { } workshop) return workshop;
        if (WorkshopId != null && Digits.IsMatch(WorkshopId)) return "https://steamcommunity.com/sharedfiles/filedetails/?id=" + WorkshopId;
        if (Checked(NexusUrl, "www.nexusmods.com") is { } nexus) return nexus;
        return Repository != null && RepositoryName.IsMatch(Repository) && !Repository.Contains("..") ? "https://github.com/" + Repository : null;
    }

    private static string? Checked(string? url, string host) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == host &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;
}

/// <summary>What the registry knows about one MOD. A category of null means no opinion: that MOD is judged by its files.
/// Id is the registry's own name for the entry. ManifestIds are the ids the MOD has in its manifest (an older entry's Id is
/// also its manifest id; a newer entry may not know them and then lists none), and the Workshop item in the sources
/// finds the MOD too. How sure the category is (Sure) and how sure the manifest ids are (ManifestSure) are kept apart.
/// A policy is only kept for a confirmed entry.</summary>
internal sealed record RegistryMod(string Id, string Name, ShareCategory? Category, SyncPolicy? Policy, VersionRange? Versions,
    RegistrySources Sources, LocalizedText? Reason, Classification Sure = Classification.Confirmed, string[]? ManifestIds = null,
    Classification ManifestSure = Classification.Confirmed)
{
    internal string[] Manifests => ManifestIds ?? [Id];
}

/// <summary>The registry's answer for one installed MOD. Sure is the less certain of the two things the answer rests on:
/// how sure the category is, and (when the MOD was found by its manifest id) how sure that id is. NeedsReview means the
/// registry contradicts itself about this MOD, so it gives no answer: the order of the file never decides.</summary>
internal sealed record RegistryMatch(RegistryMod? Entry, Classification Sure, bool NeedsReview)
{
    internal static readonly RegistryMatch None = new(null, Classification.Unverified, false);
    internal bool Confirmed => Entry != null && Sure == Classification.Confirmed;
    internal ShareCategory? Category => Entry?.Category;
}

internal sealed record AdviceTarget(string Id, VersionRange? Versions);

/// <summary>The newest published release of a recommended patch or plugin, and what it works with. Whatever is left out
/// is not restricted: the advice's own game and target ranges then stand.</summary>
internal sealed record AdviceLatest(string Version, string? ReleasePage, VersionRange? Game, AdviceTarget[] Targets,
    VersionRange? PluginApi, AdviceSeverity? Severity, LocalizedText? Reason)
{
    private static readonly Regex Repository = new(@"^/[A-Za-z0-9._-]{1,100}/[A-Za-z0-9._-]{1,100}/releases(/[^\s]*)?$", RegexOptions.CultureInvariant);

    /// <summary>The release page when it is an https page of a repository's releases on github.com; anything else is not opened.</summary>
    internal string? Page() =>
        Uri.TryCreate(ReleasePage, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com" &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        Repository.IsMatch(uri.AbsolutePath) && !uri.AbsolutePath.Contains("..") ? uri.AbsoluteUri : null;
}

internal sealed record AdviceAdd(string Id, string Name, AdviceKind Kind, VersionRange? Versions, RegistrySources Sources,
    AdviceLatest? Latest = null);

/// <summary>FixedIn: once any of these MODs is installed at the version given, the problem is fixed upstream and the
/// patch is no longer needed.</summary>
internal sealed record RegistryAdvice(string Id, AdviceTarget[] Targets, VersionRange? Game, AdviceAdd Add, AdviceSeverity Severity,
    LocalizedText Reason, AdviceTarget[]? FixedIn = null);

/// <summary>What is known about MODs from outside: how some are classified, and which patches or plugins go with which MODs.
/// It only informs. Nothing in it can clear a MOD's gameplay flag, drop a required dependency or refuse a player.</summary>
internal sealed class ModRegistry
{
    internal static readonly ModRegistry Empty = new(1, "", "en", [], []);

    internal int Schema { get; }
    /// <summary>The date the data was made (yyyy-MM-dd). Newer data replaces older.</summary>
    internal string Updated { get; }
    internal string BaseLanguage { get; }
    internal IReadOnlyList<RegistryMod> Mods { get; }
    internal IReadOnlyList<RegistryAdvice> Advice { get; }
    private readonly Dictionary<string, List<RegistryMod>> byManifest = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<RegistryMod>> byWorkshop = new(StringComparer.Ordinal);

    internal ModRegistry(int schema, string updated, string baseLanguage, IEnumerable<RegistryMod> mods, IEnumerable<RegistryAdvice> advice)
    {
        Schema = schema;
        Updated = updated;
        BaseLanguage = baseLanguage;
        Mods = mods.ToArray();
        foreach (var mod in Mods)
        {
            foreach (string manifest in mod.Manifests) Add(byManifest, manifest, mod);
            if (mod.Sources.WorkshopId is { } workshop) Add(byWorkshop, workshop, mod);
        }
        Advice = advice.ToArray();
    }

    private static void Add(Dictionary<string, List<RegistryMod>> index, string key, RegistryMod mod)
    {
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        list.Add(mod);
    }

    /// <summary>The entry for this MOD, or none (also none when the registry needs review for it). See <see cref="Match"/>.</summary>
    internal RegistryMod? Find(string id, string? version = null, string? workshopId = null, bool itemHoldsSeveral = false) =>
        Match(id, version, workshopId, itemHoldsSeveral).Entry;

    /// <summary>The registry's answer for this MOD, found by its manifest id and by the Steam Workshop item it came from.
    /// An entry that limits itself to versions this one is not is passed over (a version that cannot be read matches no
    /// limit). Rules, none of which depends on the order of the file:
    /// <list type="bullet">
    /// <item>The item's entry names the MOD's manifest id, or does not name any: otherwise the data contradicts itself and
    /// the answer is "needs review". An entry that does not know its manifest ids says nothing about one MOD of an item that
    /// holds several, so it is passed over then.</item>
    /// <item>The most certain entries decide. If they disagree about the category or the policy, the answer is "needs
    /// review" and not a pick of the first.</item></list></summary>
    /// <param name="itemHoldsSeveral">Several installed MODs came from this Workshop item.</param>
    internal RegistryMatch Match(string id, string? version = null, string? workshopId = null, bool itemHoldsSeveral = false)
    {
        bool Limited(RegistryMod mod) => mod.Versions == null || mod.Versions.Matches(version);
        var found = new List<(RegistryMod Mod, Classification Sure)>();
        RegistryMod? item = null;
        if (workshopId != null && byWorkshop.TryGetValue(workshopId, out var items))
        {
            var current = items.Where(Limited).ToArray();
            if (current.Length > 1) return new RegistryMatch(null, Classification.Unverified, true);
            item = current.FirstOrDefault();
        }
        if (item != null)
        {
            bool named = item.Manifests.Length > 0;
            if (named && !item.Manifests.Contains(id, StringComparer.OrdinalIgnoreCase)) return new RegistryMatch(null, Classification.Unverified, true);
            if (named || !itemHoldsSeveral) found.Add((item, item.Sure));
        }
        if (byManifest.TryGetValue(id, out var named2))
            foreach (var mod in named2.Where(Limited).Where(mod => mod != item))
                found.Add((mod, (Classification)Math.Max((int)mod.Sure, (int)mod.ManifestSure)));
        if (found.Count == 0) return RegistryMatch.None;
        var top = found.Min(entry => entry.Sure);
        var best = found.Where(entry => entry.Sure == top).Select(entry => entry.Mod).ToArray();
        if (best.Select(mod => (mod.Category, mod.Policy)).Distinct().Count() > 1) return new RegistryMatch(null, Classification.Unverified, true);
        return new RegistryMatch(best[0], top, false);
    }
}
