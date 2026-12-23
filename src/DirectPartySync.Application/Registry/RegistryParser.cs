using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DirectPartySync.Application;

/// <summary>Reads registry.json. The file is taken whole or not at all: any broken part, an unknown value or a schema
/// version this MOD does not know rejects it, so a half-understood file never changes how MODs are treated.</summary>
internal static class RegistryParser
{
    internal const int SupportedSchema = 1;
    internal const int MaxBytes = 1024 * 1024;
    private const int MaxMods = 5000, MaxAdvice = 1000, MaxTargets = 8, MaxText = 300, MaxManifestIds = 8;
    private static readonly Regex Id = new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);
    private static readonly Regex Language = new(@"^[a-z]{2,3}(-[A-Za-z0-9]+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex Date = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant);

    // "unclassified" and a missing category both say nothing: the MOD is then judged by its files.
    private static readonly Dictionary<string, ShareCategory?> Categories = new()
    {
        ["gameplay"] = ShareCategory.Gameplay, ["content"] = ShareCategory.Content, ["library"] = ShareCategory.Library,
        ["compatibility"] = ShareCategory.Compatibility, ["character-skin"] = ShareCategory.CharacterSkin,
        ["card-skin"] = ShareCategory.CardSkin, ["voice"] = ShareCategory.Voice, ["audio"] = ShareCategory.Audio,
        ["interface"] = ShareCategory.Interface, ["utility"] = ShareCategory.Personal, ["unclassified"] = null
    };
    private static readonly Dictionary<string, Classification> Sureness = new()
        { ["confirmed"] = Classification.Confirmed, ["inferred"] = Classification.Inferred, ["unverified"] = Classification.Unverified };
    private static readonly Dictionary<string, SyncPolicy> Policies = new()
        { ["shared"] = SyncPolicy.Shared, ["optional"] = SyncPolicy.Optional, ["local"] = SyncPolicy.Local };
    private static readonly Dictionary<string, AdviceSeverity> Severities = new()
        { ["critical"] = AdviceSeverity.Critical, ["recommended"] = AdviceSeverity.Recommended, ["optional"] = AdviceSeverity.Optional };
    private static readonly Dictionary<string, AdviceKind> Kinds = new()
        { ["mod"] = AdviceKind.Mod, ["patch"] = AdviceKind.Patch, ["plugin"] = AdviceKind.Plugin };

    /// <exception cref="InvalidDataException">The text is not a registry this version can use.</exception>
    internal static ModRegistry Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new InvalidDataException("registry is too large");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = Object(document.RootElement, "registry");
            if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out int version) || version != SupportedSchema)
                throw new InvalidDataException("unsupported registry schema");
            string updated = Text(root, "updated", 10);
            if (!Date.IsMatch(updated) || !DateOnly.TryParseExact(updated, "yyyy-MM-dd", out _)) throw new InvalidDataException("bad date");
            string baseLanguage = Text(root, "baseLanguage", 20);
            if (!Language.IsMatch(baseLanguage)) throw new InvalidDataException("bad base language");
            var mods = Array(root, "mods", MaxMods).Select(item => Mod(item, baseLanguage)).ToArray();
            var advice = Array(root, "recommendations", MaxAdvice).Select(item => Advice(item, baseLanguage)).ToArray();
            return new ModRegistry(version, updated, baseLanguage, mods, advice);
        }
        catch (JsonException error) { throw new InvalidDataException("registry is not valid JSON: " + error.Message); }
        catch (InvalidOperationException error) { throw new InvalidDataException("registry has a wrong shape: " + error.Message); }
    }

    private static RegistryMod Mod(JsonElement item, string baseLanguage)
    {
        var mod = Object(item, "mod");
        string id = Identifier(mod, "id");
        ShareCategory? category = null;
        if (mod.TryGetProperty("category", out _)) category = Categories.TryGetValue(Text(mod, "category", 30), out var known) ? known
            : throw new InvalidDataException("unknown category");
        SyncPolicy? policy = null;
        if (mod.TryGetProperty("syncPolicy", out _)) policy = Policies.TryGetValue(Text(mod, "syncPolicy", 30), out var found) ? found
            : throw new InvalidDataException("unknown sync policy");
        // No word means confirmed: every entry from before this field was checked by hand.
        var sure = Classification.Confirmed;
        if (mod.TryGetProperty("classification", out _)) sure = Sureness.TryGetValue(Text(mod, "classification", 30), out var how) ? how
            : throw new InvalidDataException("unknown classification");
        // A guess never decides how a MOD is shared, whatever the file says.
        if (sure != Classification.Confirmed) policy = null;
        var sources = Sources(mod);
        string[]? manifestIds = null;
        // Whether the manifest ids are right is a separate question from whether the category is. An older entry's id was
        // read from the MOD itself; a newer entry that says nothing about it is not trusted.
        var manifestSure = Classification.Confirmed;
        if (mod.TryGetProperty("manifestIds", out var manifests))
        {
            manifestIds = manifests.ValueKind == JsonValueKind.Null ? [] : Array(mod, "manifestIds", MaxManifestIds)
                .Select(value => value.ValueKind == JsonValueKind.String && value.GetString() is { } text && Id.IsMatch(text) ? text
                    : throw new InvalidDataException("bad manifest id")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // An entry that is found by neither a manifest id nor a Workshop item can never apply to anything.
            if (manifestIds.Length == 0 && sources.WorkshopId == null) throw new InvalidDataException("an entry nobody can find");
            manifestSure = Classification.Unverified;
            if (mod.TryGetProperty("manifestStatus", out _)) manifestSure = Sureness.TryGetValue(Text(mod, "manifestStatus", 30), out var how2) ? how2
                : throw new InvalidDataException("unknown manifest status");
        }
        return new RegistryMod(id, Text(mod, "name", 100), category, policy, Range(mod, "versions"), sources,
            mod.TryGetProperty("reason", out _) ? Localized(mod, "reason", baseLanguage) : null, sure, manifestIds, manifestSure);
    }

    private static RegistryAdvice Advice(JsonElement item, string baseLanguage)
    {
        var advice = Object(item, "recommendation");
        var targets = Array(advice, "targets", MaxTargets).Select(target =>
        {
            var entry = Object(target, "target");
            return new AdviceTarget(Identifier(entry, "id"), Range(entry, "versions"));
        }).ToArray();
        if (targets.Length == 0) throw new InvalidDataException("a recommendation needs a target");
        var add = Property(advice, "recommend");
        var recommended = Object(add, "recommend");
        var kind = Kinds.TryGetValue(Text(recommended, "kind", 30), out var known) ? known : throw new InvalidDataException("unknown kind");
        var severity = Severities.TryGetValue(Text(advice, "severity", 30), out var level) ? level : throw new InvalidDataException("unknown severity");
        var latest = recommended.TryGetProperty("latest", out var release) ? Latest(release, kind, baseLanguage) : null;
        AdviceTarget[]? fixedIn = null;
        if (advice.TryGetProperty("fixedIn", out _))
        {
            fixedIn = Targets(advice, "fixedIn", required: true);
            if (fixedIn.Length == 0) throw new InvalidDataException("fixedIn needs an entry");
        }
        return new RegistryAdvice(Identifier(advice, "id"), targets, Range(advice, "game"),
            new AdviceAdd(Identifier(recommended, "id"), Text(recommended, "name", 100), kind, Range(recommended, "versions"), Sources(recommended), latest),
            severity, Localized(advice, "reason", baseLanguage), fixedIn);
    }

    /// <summary>The newest release. Its version has to be one plain version; the plugin API range is for plugins only.</summary>
    private static AdviceLatest Latest(JsonElement element, AdviceKind kind, string baseLanguage)
    {
        var latest = Object(element, "latest");
        string version = Text(latest, "version", 50);
        if (!VersionRange.IsVersion(version)) throw new InvalidDataException("bad latest version " + version);
        if (latest.TryGetProperty("pluginApi", out _) && kind != AdviceKind.Plugin) throw new InvalidDataException("pluginApi is for plugins only");
        AdviceSeverity? severity = null;
        if (latest.TryGetProperty("severity", out _)) severity = Severities.TryGetValue(Text(latest, "severity", 30), out var level) ? level
            : throw new InvalidDataException("unknown severity");
        return new AdviceLatest(version, Optional(latest, "releasePage"), Range(latest, "game"),
            latest.TryGetProperty("targets", out _) ? Targets(latest, "targets", required: false) : [], Range(latest, "pluginApi"), severity,
            latest.TryGetProperty("reason", out _) ? Localized(latest, "reason", baseLanguage) : null);
    }

    private static AdviceTarget[] Targets(JsonElement parent, string name, bool required) =>
        Array(parent, name, MaxTargets).Select(target =>
        {
            var entry = Object(target, "target");
            if (required && !entry.TryGetProperty("versions", out _)) throw new InvalidDataException(name + " needs a versions range");
            return new AdviceTarget(Identifier(entry, "id"), Range(entry, "versions"));
        }).ToArray();

    // Addresses are checked again where they are used; here only their shape is read.
    private static RegistrySources Sources(JsonElement parent)
    {
        if (!parent.TryGetProperty("sources", out var element)) return RegistrySources.None;
        var sources = Object(element, "sources");
        string? workshopId = null, workshopUrl = null, nexusUrl = null, repository = null;
        if (sources.TryGetProperty("steamWorkshop", out var workshop))
        {
            workshopId = Text(Object(workshop, "steamWorkshop"), "publishedFileId", 20);
            workshopUrl = Optional(workshop, "url");
        }
        if (sources.TryGetProperty("nexus", out var nexus)) nexusUrl = Optional(nexus, "url");
        if (sources.TryGetProperty("github", out var github)) repository = Text(Object(github, "github"), "repository", 201);
        return new RegistrySources(workshopId, workshopUrl, nexusUrl, repository);
    }

    private static LocalizedText Localized(JsonElement parent, string name, string baseLanguage)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Object(Property(parent, name), name).EnumerateObject())
        {
            if (!Language.IsMatch(entry.Name) || entry.Value.ValueKind != JsonValueKind.String ||
                entry.Value.GetString() is not { Length: > 0 and <= MaxText } text) throw new InvalidDataException("bad text in " + name);
            values[entry.Name] = text;
        }
        if (values.Count == 0) throw new InvalidDataException("no text in " + name);
        return new LocalizedText(values, baseLanguage);
    }

    private static VersionRange? Range(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out _)) return null;
        string text = Text(parent, name, 100);
        return VersionRange.TryParse(text, out var range) ? range : throw new InvalidDataException("bad version range " + text);
    }

    private static string Identifier(JsonElement parent, string name) =>
        Text(parent, name, 100) is { } text && Id.IsMatch(text) ? text : throw new InvalidDataException("bad " + name);

    private static string? Optional(JsonElement parent, string name) => parent.TryGetProperty(name, out _) ? Text(parent, name, 300) : null;

    private static string Text(JsonElement parent, string name, int max)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && text.Length <= max ? text
            : throw new InvalidDataException(name + " is not a usable text");
    }

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? value : throw new InvalidDataException(name + " is missing");

    private static JsonElement Object(JsonElement element, string what) =>
        element.ValueKind == JsonValueKind.Object ? element : throw new InvalidDataException(what + " is not an object");

    private static IEnumerable<JsonElement> Array(JsonElement parent, string name, int max)
    {
        var value = Property(parent, name);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > max) throw new InvalidDataException(name + " is not a usable list");
        return value.EnumerateArray().ToArray();
    }
}
