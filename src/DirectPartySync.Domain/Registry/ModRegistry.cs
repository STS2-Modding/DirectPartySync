using System.Text.RegularExpressions;

namespace DirectPartySync.Domain;

internal enum SyncPolicy { Shared, Optional, Local }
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

/// <summary>What the registry knows about one MOD. A category of null means no opinion: that MOD is judged by its files.</summary>
internal sealed record RegistryMod(string Id, string Name, ShareCategory? Category, SyncPolicy? Policy, VersionRange? Versions,
    RegistrySources Sources, LocalizedText? Reason);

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
    private readonly Dictionary<string, RegistryMod> byId = new(StringComparer.OrdinalIgnoreCase);

    internal ModRegistry(int schema, string updated, string baseLanguage, IEnumerable<RegistryMod> mods, IEnumerable<RegistryAdvice> advice)
    {
        Schema = schema;
        Updated = updated;
        BaseLanguage = baseLanguage;
        Mods = mods.ToArray();
        foreach (var mod in Mods) byId.TryAdd(mod.Id, mod);
        Advice = advice.ToArray();
    }

    /// <summary>The entry for this MOD, or none when the entry limits itself to versions that this one is not.
    /// A version that cannot be read matches no limit.</summary>
    internal RegistryMod? Find(string id, string? version = null) =>
        byId.TryGetValue(id, out var mod) && (mod.Versions == null || mod.Versions.Matches(version)) ? mod : null;
}
