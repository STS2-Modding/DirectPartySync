namespace DirectPartySync.Domain;

internal enum ShareCategory { Gameplay, Content, Library, Compatibility, CharacterSkin, CardSkin, Voice, Audio, Interface, Personal, Unclassified }

// "Fixed" marks a required MOD that adds game data: guests cannot join without it at all.
// "Preset" is the default of a MOD that the registry has an opinion on; null leaves it to the category.
internal sealed record ShareCandidate(string Id, ShareCategory Category, string[] Dependencies, bool Required, bool Fixed = false,
    bool? Preset = null);

// Why a row is on: Required (gameplay set, cannot be cleared), Dependency (needed by a
// checked MOD), Chosen (the user's or the category default) or Off.
internal enum ShareState { Required, Dependency, Chosen, Off }

internal static class ShareSelection
{
    // The name is a message key: the screen translates it.
    internal static readonly (ShareCategory Category, string Name)[] Names =
    [
        (ShareCategory.Gameplay, "share.category.gameplay"), (ShareCategory.Content, "share.category.content"),
        (ShareCategory.Library, "share.category.library"), (ShareCategory.Compatibility, "share.category.compatibility"),
        (ShareCategory.CharacterSkin, "share.category.characterSkin"), (ShareCategory.CardSkin, "share.category.cardSkin"),
        (ShareCategory.Voice, "share.category.voice"), (ShareCategory.Audio, "share.category.audio"),
        (ShareCategory.Interface, "share.category.interface"),
        (ShareCategory.Personal, "share.category.personal"), (ShareCategory.Unclassified, "share.category.unclassified")
    ];

    /// <summary>Whether the registry lists this MOD as a library, which load order proposals put first. Only a confirmed
    /// entry counts: a guess must not move a MOD in the load order.</summary>
    internal static bool IsLibrary(string id, string? version, ModRegistry? registry, string? workshopId = null, bool itemHoldsSeveral = false) =>
        registry?.Match(id, version, workshopId, itemHoldsSeveral) is { Confirmed: true, Category: ShareCategory.Library };

    /// <summary>The registry's say on whether a MOD is on by default. A MOD that changes the game, or that a plugin classifies,
    /// is not up to the registry.</summary>
    /// <param name="guessed">The category came from an inferred entry: nothing is then on by default.</param>
    internal static bool? RegistryPreset(string id, string? version, bool gameplay, ShareCategory? given, ModRegistry? registry,
        string? workshopId = null, bool guessed = false, bool itemHoldsSeveral = false) =>
        gameplay || given != null ? null : guessed ? false : registry?.Match(id, version, workshopId, itemHoldsSeveral) is { Confirmed: true, Entry: { } entry } ? entry.Policy switch
        {
            SyncPolicy.Shared => true, SyncPolicy.Optional or SyncPolicy.Local => false, _ => null
        } : null;

    /// <summary>The order is: a plugin that knows the MOD, the manifest's gameplay flag, the registry, then what the files show.
    /// The registry never overrides the first two, so it cannot make a gameplay MOD optional.</summary>
    /// <param name="given">What a plugin that knows this MOD says it is.</param>
    internal static ShareCategory Classify(string id, bool gameplay, Inspection scan, bool isDependency, ShareCategory? given = null,
        ModRegistry? registry = null, string? version = null, string? workshopId = null, bool itemHoldsSeveral = false) =>
        Describe(id, gameplay, scan, isDependency, given, registry, version, workshopId, itemHoldsSeveral).Category;

    /// <summary>Classify, and whether the answer is only a guess of an inferred registry entry. That entry is asked last:
    /// it fills in a MOD that nothing else could place, and never overrides what a plugin, the manifest, a confirmed entry
    /// or the files say.</summary>
    internal static (ShareCategory Category, bool Guessed) Describe(string id, bool gameplay, Inspection scan, bool isDependency,
        ShareCategory? given = null, ModRegistry? registry = null, string? version = null, string? workshopId = null,
        bool itemHoldsSeveral = false)
    {
        if (given is { } known) return (known, false);
        var kinds = scan.Features.Select(feature => feature.Kind).ToHashSet();
        bool content = scan.Packs.Any(pack => pack.Resources?.Any(path => path.Contains("localization/") &&
            (path.EndsWith("/cards.json") || path.EndsWith("/relics.json") || path.EndsWith("/characters.json"))) == true);
        if (gameplay) return (content ? ShareCategory.Content : ShareCategory.Gameplay, false);
        var entry = registry?.Match(id, version, workshopId, itemHoldsSeveral) ?? RegistryMatch.None;
        if (entry is { Confirmed: true, Category: { } listed }) return (listed, false);
        if (SkinClassification.Describe(scan) != null) return (ShareCategory.CharacterSkin, false);
        if (kinds.Overlaps([FeatureKind.CardIllustration, FeatureKind.CardFrame])) return (ShareCategory.CardSkin, false);
        if (kinds.Overlaps([FeatureKind.CombatVoice, FeatureKind.EventVoice, FeatureKind.SelectVoice])) return (ShareCategory.Voice, false);
        if (kinds.Overlaps([FeatureKind.Spine, FeatureKind.Model, FeatureKind.Animation, FeatureKind.SelectScreen,
                FeatureKind.Portrait]) && scan.Packs.Length > 0) return (ShareCategory.CharacterSkin, false);
        // A skin that a fix-up MOD depends on is still a skin, so this comes after the looks.
        if (isDependency) return (ShareCategory.Library, false);
        if (kinds.Overlaps([FeatureKind.Music, FeatureKind.Sound]) && scan.Packs.Length > 0) return (ShareCategory.Audio, false);
        if (kinds.Contains(FeatureKind.Interface)) return (ShareCategory.Interface, false);
        if (entry is { Entry: not null, Confirmed: false, Category: { } guess }) return (guess, true);
        return (ShareCategory.Unclassified, false);
    }

    internal static bool DefaultOn(ShareCategory category) => category is ShareCategory.Gameplay or ShareCategory.Content or
        ShareCategory.CharacterSkin or ShareCategory.CardSkin or ShareCategory.Voice or ShareCategory.Audio;

    // "choices" holds only what the user decided, so newly installed MODs follow the defaults.
    internal static Dictionary<string, ShareState> Resolve(IReadOnlyCollection<ShareCandidate> mods,
        IReadOnlyDictionary<string, bool> choices, bool unlockRequired = false)
    {
        var byId = mods.GroupBy(mod => mod.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var state = byId.Values.ToDictionary(mod => mod.Id, mod => mod.Required &&
                !(unlockRequired && !mod.Fixed && choices.TryGetValue(mod.Id, out bool keep) && !keep) ? ShareState.Required
            : choices.TryGetValue(mod.Id, out bool chosen) ? chosen ? ShareState.Chosen : ShareState.Off
            : (mod.Preset ?? DefaultOn(mod.Category)) ? ShareState.Chosen : ShareState.Off, StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(state.Where(row => row.Value != ShareState.Off).Select(row => row.Key));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out string? id))
        {
            if (!visited.Add(id)) continue;
            foreach (string dependency in byId[id].Dependencies.Where(byId.ContainsKey))
            {
                if (state[dependency] != ShareState.Required) state[dependency] = ShareState.Dependency;
                queue.Enqueue(dependency);
            }
        }
        return state;
    }
}
