using DirectPartySync.Infrastructure;

// The MOD registry: how it classifies, what it recommends, how data is accepted and kept, and what it can never change.
sealed class RegistryMemory(string? bundled, string? cache = null) : IRegistryStore
{
    public string? Cached = cache;
    public Dictionary<string, string> Hidden = [];
    public int Saves;
    public string? Bundled() => bundled;
    public string? Cache() => Cached;
    public void SaveCache(string json) { Cached = json; Saves++; }
    public Dictionary<string, string> Ignored() => new(Hidden);
    public void SaveIgnored(Dictionary<string, string> ignored) => Hidden = new(ignored);
}

sealed class FakeFetch(Func<string> answer) : IRegistryProvider
{
    public Task<string> Fetch(CancellationToken stop) => Task.FromResult(answer());
}

sealed class FailingFetch : IRegistryProvider
{
    public Task<string> Fetch(CancellationToken stop) => throw new HttpRequestException("offline");
}

static class RegistryTests
{
    static string Json(string mods = "", string recs = "", string schema = "1", string updated = "2026-12-22", string extra = "") =>
        $$"""{ "schema": {{schema}}, "updated": "{{updated}}", "baseLanguage": "ja", "mods": [{{mods}}], "recommendations": [{{recs}}]{{extra}} }""";

    static string ModJson(string id, string? category = null, string? policy = null, string? versions = null, string? manifestStatus = "confirmed") =>
        $$"""{ "id": "{{id}}", "name": "{{id}}"{{(category == null ? "" : $", \"category\": \"{category}\"")}}{{(policy == null ? "" : $", \"syncPolicy\": \"{policy}\"")}}{{(versions == null ? "" : $", \"versions\": \"{versions}\"")}} }""";

    static string Rec(string id, string targets, string add, string? addVersions = ">=1.0.0", string severity = "critical", string? game = null,
        string kind = "patch", string sources = """{ "github": { "repository": "o/n" } }""") =>
        $$"""{ "id": "{{id}}", "targets": [{{targets}}], {{(game == null ? "" : $"\"game\": \"{game}\", ")}}"recommend": { "id": "{{add}}", "name": "{{add}}", "kind": "{{kind}}"{{(addVersions == null ? "" : $", \"versions\": \"{addVersions}\"")}}, "sources": {{sources}} }, "severity": "{{severity}}", "reason": { "ja": "理由", "en": "reason" } }""";

    static string Target(string id, string? versions = null) =>
        $$"""{ "id": "{{id}}"{{(versions == null ? "" : $", \"versions\": \"{versions}\"")}} }""";

    static Dictionary<string, string?> Have(params (string Id, string? Version)[] mods) =>
        mods.ToDictionary(mod => mod.Id, mod => mod.Version, StringComparer.OrdinalIgnoreCase);

    static InstalledMod Installed(string id, string? version) => new(id, id, version, null, true, false);

    static bool Rejects(string json)
    {
        try { RegistryParser.Parse(json); return false; }
        catch (InvalidDataException) { return true; }
    }

    static string Entry(string id, string? manifests, string? workshop, string? classification = null, string? category = "content",
        string? policy = null, string? versions = null, string? manifestStatus = "confirmed") =>
        $$"""{ "id": "{{id}}", "name": "{{id}}"{{(category == null ? "" : $", \"category\": \"{category}\"")}}{{(classification == null ? "" : $", \"classification\": \"{classification}\"")}}{{(policy == null ? "" : $", \"syncPolicy\": \"{policy}\"")}}{{(versions == null ? "" : $", \"versions\": \"{versions}\"")}}{{(manifests == null ? "" : $", \"manifestIds\": {manifests}")}}{{(manifests == null || manifestStatus == null ? "" : $", \"manifestStatus\": \"{manifestStatus}\"")}}{{(workshop == null ? "" : $", \"sources\": {{ \"steamWorkshop\": {{ \"publishedFileId\": \"{workshop}\" }} }}")}} }""";

    // Entries that name a MOD by its Workshop item or by manifest ids of their own, and how sure they are.
    static void Workshop(Action<bool, string> check, Inspection scan)
    {
        var reg = (params string[] mods) => RegistryParser.Parse(Json(string.Join(",", mods)));
        var old = reg(ModJson("Old", "content", "shared"));
        check(old.Find("Old") != null && old.Find("Old")!.Sure == Classification.Confirmed && old.Find("Old")!.Manifests.SequenceEqual(["Old"]), "an entry without the new fields is confirmed and named by its id");

        var named = reg(Entry("ws-1", """["RealId", "Second"]""", "111", "inferred"));
        check(named.Find("RealId") != null && named.Find("second") != null, "found by any manifest id, in any letter case");
        check(named.Find("ws-1") == null, "the registry's own id is not a manifest id");
        check(named.Find("Second", null, "111")?.Id == "ws-1", "found by the Workshop item it came from, when its manifest id is one the entry names");
        check(named.Find("Other", null, "111") == null && named.Match("Other", null, "111").NeedsReview, "a manifest id the item's entry does not name needs review");
        check(named.Find("Other", null, "112") == null && named.Find("Other") == null, "another item or no item finds nothing");

        var unknown = reg(Entry("ws-2", "null", "222", "unverified", category: null));
        check(unknown.Find("ws-2") == null && unknown.Find("x", null, "222")?.Id == "ws-2", "an entry with unknown manifest ids is found by its Workshop item only");
        check(Rejects(Json(Entry("ws-3", "null", null, "inferred"))), "an entry nobody could find is refused");
        check(Rejects(Json(Entry("ws-4", """["A b"]""", "1", "inferred"))), "a manifest id with odd characters is refused");
        check(Rejects(Json(Entry("ws-5", "[]", "1", "sure"))), "an unknown classification is refused");
        check(Rejects(Json(Entry("ws-5b", "[]", "1", "inferred", manifestStatus: "maybe"))), "an unknown manifest status is refused");
        check(Rejects(Json(Entry("ws-6", """["a","b","c","d","e","f","g","h","i"]""", "1", "inferred"))), "too many manifest ids are refused");

        // Several entries for one MOD: a confirmed one wins over a guess, whichever comes first.
        var two = reg(Entry("ws-7", """["Same"]""", "7", "inferred", "gameplay"), ModJson("Same", "audio", "optional"));
        check(two.Find("Same")?.Id == "Same" && two.Find("Same")!.Category == ShareCategory.Audio, "a confirmed entry wins over an inferred one");
        var tie = reg(Entry("ws-8", """["Dup"]""", "8", "inferred", "content"), Entry("ws-9", """["Dup"]""", "9", "inferred", "audio"));
        check(tie.Match("Dup").NeedsReview && tie.Find("Dup") == null, "equally sure entries that disagree need review: the first listed does not win");
        var flipped = reg(Entry("ws-9", """["Dup"]""", "9", "inferred", "audio"), Entry("ws-8", """["Dup"]""", "8", "inferred", "content"));
        check(flipped.Match("Dup").NeedsReview, "and the order of the file makes no difference");
        var agree = reg(Entry("ws-8", """["Dup"]""", "8", "inferred", "content"), Entry("ws-9", """["Dup"]""", "9", "inferred", "content"));
        check(agree.Find("Dup")?.Id == "ws-8" && !agree.Match("Dup").NeedsReview, "equally sure entries that agree are no problem");
        var better = reg(Entry("ws-8", """["Dup"]""", "8", "inferred", "content"), Entry("ws-9", """["Dup"]""", "9", "confirmed", "audio"));
        check(better.Find("Dup")?.Id == "ws-9" && !better.Match("Dup").NeedsReview, "a more certain entry decides over a guess");

        // The manifest id and the category are separate questions.
        var idGuess = reg(Entry("ws-20", """["Maybe"]""", "20", "confirmed", "audio", "optional", manifestStatus: "inferred"));
        var viaId = idGuess.Match("Maybe", "1.0");
        check(viaId.Entry != null && viaId.Sure == Classification.Inferred && !viaId.Confirmed, "a confirmed category found by an inferred manifest id is only a guess");
        check(ShareSelection.RegistryPreset("Maybe", "1.0", false, null, idGuess, null, false) == null, "and it sets no default");
        check(idGuess.Match("Maybe", "1.0", "20").Sure == Classification.Confirmed, "found by the Workshop item itself it is as sure as the category");
        check(reg(Entry("ws-21", """["Free"]""", "21", "confirmed", "audio", manifestStatus: null)).Match("Free").Sure == Classification.Unverified, "manifest ids with no stated status are not trusted");
        check(reg(Entry("ws-22", """["Real"]""", "22", "inferred", "audio")).Match("Real").Sure == Classification.Inferred, "an inferred category is inferred even when the manifest id is certain");

        // A Workshop item and a manifest id that contradict each other are not settled by the order of the file.
        var clash = reg(Entry("ws-30", """["Other"]""", "30", "confirmed", "audio"), Entry("ws-31", """["Mine"]""", "31", "confirmed", "content"));
        check(clash.Match("Mine", null, "30").NeedsReview && clash.Find("Mine", null, "30") == null, "the item's entry names other MODs, so installing it as MOD Mine needs review");
        check(!clash.Match("Other", null, "30").NeedsReview && clash.Find("Other", null, "30")?.Id == "ws-30", "the same item as the MOD it names is fine");
        var dupItem = reg(Entry("ws-32", """["A1"]""", "32", "inferred"), Entry("ws-33", """["A2"]""", "32", "inferred"));
        check(dupItem.Match("A1", null, "32").NeedsReview, "two entries for one Workshop item need review");

        // One Workshop item with several MODs.
        var many = reg(Entry("ws-40", """["First", "Second"]""", "40", "confirmed", "content"));
        check(many.Find("First", null, "40", true)?.Id == "ws-40" && many.Find("Second", null, "40", true)?.Id == "ws-40", "each MOD of an item is told apart by its own manifest id");
        check(many.Match("Third", null, "40", true).NeedsReview, "a MOD of that item that the entry does not list is not given its category");
        var blind = reg(Entry("ws-41", "null", "41", "confirmed", "content"));
        check(blind.Find("Any", null, "41", false)?.Id == "ws-41", "an entry that does not know its MOD ids applies to a item that holds one MOD");
        check(blind.Find("Any", null, "41", true) == null && !blind.Match("Any", null, "41", true).NeedsReview, "but says nothing about one MOD of an item that holds several");
        var limited = reg(Entry("ws-10", """["Lim"]""", "10", "inferred", versions: "<2"));
        check(limited.Find("Lim", "1.0") != null && limited.Find("Lim", "3.0") == null, "a version limit is still respected");

        // A guess never carries a policy, even when the file gives one.
        var guess = reg(Entry("ws-11", """["G"]""", "11", "inferred", "content", "shared"));
        check(guess.Find("G")!.Policy == null && guess.Find("G")!.Sure == Classification.Inferred, "an inferred entry's sync policy is dropped");
        check(reg(Entry("ws-12", """["H"]""", "12", "confirmed", "content", "shared")).Find("H")!.Policy == SyncPolicy.Shared, "a confirmed entry keeps its policy");

        // What a guess may and may not do.
        var found = reg(Entry("ws-13", """["Skinny"]""", "13", "inferred", "character-skin"));
        var (category, guessed) = ShareSelection.Describe("Skinny", false, scan, false, null, found, "1.0", null);
        check(category == ShareCategory.CharacterSkin && guessed, "a MOD nothing else can place takes the inferred category");
        check(ShareSelection.RegistryPreset("Skinny", "1.0", false, null, found, null, guessed) == false, "and is off by default, not on");
        var played = ShareSelection.Describe("Skinny", true, scan, false, null, found, "1.0", null);
        check(played.Category == ShareCategory.Gameplay && !played.Guessed, "the manifest's gameplay flag beats a guess");
        var given = ShareSelection.Describe("Skinny", false, scan, false, ShareCategory.Voice, found, "1.0", null);
        check(given.Category == ShareCategory.Voice && !given.Guessed, "a plugin beats a guess");
        var needed = ShareSelection.Describe("Skinny", false, scan, true, null, found, "1.0", null);
        check(needed.Category == ShareCategory.Library && !needed.Guessed, "what the files and dependencies show beats a guess");
        var confirmed = reg(Entry("ws-14", """["Sure"]""", "14", "confirmed", "audio", "optional"));
        check(ShareSelection.Describe("Sure", false, scan, false, null, confirmed, "1.0", null) == (ShareCategory.Audio, false), "a confirmed entry decides");
        check(ShareSelection.RegistryPreset("Sure", "1.0", false, null, confirmed, null, false) == false, "a confirmed policy still sets the default");
        var lib = reg(Entry("ws-15", """["Lib"]""", "15", "inferred", "library"));
        check(!ShareSelection.IsLibrary("Lib", "1.0", lib, "15"), "a guessed library does not move a MOD in the load order");
        check(ShareSelection.IsLibrary("Lib", "1.0", reg(Entry("ws-16", """["Lib"]""", "16", "confirmed", "library")), null), "a confirmed library does");
        var blindSkin = reg(Entry("ws-17", "null", "17", "inferred", "character-skin"));
        check(ShareSelection.Classify("Anything", false, scan, false, null, blindSkin, "1.0", "17") == ShareCategory.CharacterSkin, "found by Workshop item when the entry does not know its manifest ids");
        var none = ShareSelection.Describe("Nobody", false, scan, false, null, found, "1.0", null);
        check(none == (ShareCategory.Unclassified, false), "an unknown MOD stays unclassified");

        // Where a Workshop item id is read from.
        check(WorkshopFolder.IdOf(@"D:\SteamLibrary\steamapps\workshop\content\2868840\3737335127\BaseLib") == "3737335127", "Workshop id from a Windows path");
        check(WorkshopFolder.IdOf("/home/u/.steam/steamapps/workshop/content/2868840/42") == "42", "Workshop id from a path that ends at the item");
        check(WorkshopFolder.IdOf(@"D:\Game\mods\Foo") == null && WorkshopFolder.IdOf(null) == null, "a local MOD has no Workshop id");
        check(WorkshopFolder.IdOf(@"C:\x\workshop\content\2868840\abc") == null, "a folder name that is not a number is not an id");

        // The real data: every imported entry is read, none is confirmed, and none has a policy.
        var real = RegistryParser.Parse(new RegistryFiles(Path.GetTempPath()).Bundled()!);
        var imported = real.Mods.Where(mod => mod.Id.StartsWith("ws-", StringComparison.Ordinal)).ToArray();
        check(imported.Length > 900 && imported.All(mod => mod.Sure != Classification.Confirmed && mod.Policy == null), "the embedded registry lists the Workshop items as unconfirmed, without a policy");
        check(real.Match("ModConfig").Confirmed && real.Match("BaseLib").Confirmed, "hand-checked entries are still what is found for their MODs");
    }

    internal static void Run(Action<bool, string> check)
    {
        var scan = new Inspection([], [], [], [], [], []);
        Workshop(check, scan);
        var real = RegistryParser.Parse(new RegistryFiles(Path.GetTempPath()).Bundled()!);
        check(real.Mods.Count > 0 && real.Advice.Count > 0, "the registry embedded in the DLL is readable");

        // Known MODs are classified as before the registry existed.
        foreach (string id in new[] { "BetterModMenu", "LoadOrderManager", "STS2-LoadOrderManager", "ModConfig", "betterModMenu" })
            check(ShareSelection.Classify(id, false, scan, false, null, real, "1.0") == ShareCategory.Personal, $"{id}: personal tool");
        check(ShareSelection.Classify("BaseLib", false, scan, false, null, real, "1.0") == ShareCategory.Library, "BaseLib: library");
        check(ShareSelection.IsLibrary("BaseLib", "1.0", real) && !ShareSelection.IsLibrary("ModConfig", "1", real) &&
            !ShareSelection.IsLibrary("Nope", "1", real), "only BaseLib is a library in the registry");
        foreach (string id in new[] { "BetterModMenu", "LoadOrderManager", "STS2-LoadOrderManager", "ModConfig", "BaseLib" })
            check(ShareSelection.RegistryPreset(id, "1", false, null, real) == false, $"{id}: off by default, as before");
        check(ShareSelection.Resolve([new("BaseLib", ShareCategory.Library, [], false, Preset: false)], new Dictionary<string, bool>())["BaseLib"] == ShareState.Off,
            "a preset of off keeps a MOD off");

        // MODs the registry does not list keep the analysis of their files.
        check(ShareSelection.Classify("Unlisted", false, scan, false, null, real, "1") == ShareCategory.Unclassified, "unlisted MOD: unclassified");
        check(ShareSelection.Classify("Unlisted", false, scan, true, null, real, "1") == ShareCategory.Library, "unlisted dependency: library by analysis");
        var skin = scan with { Features = [new("f", FeatureKind.CombatVoice, null, "", "high")] };
        check(ShareSelection.Classify("Unlisted", false, skin, false, null, real, "1") == ShareCategory.Voice, "unlisted voice MOD: by its files");
        check(ShareSelection.RegistryPreset("Unlisted", "1", false, null, real) == null, "unlisted MOD has no preset");

        // Order: plugin, gameplay flag, registry, files.
        var utility = RegistryParser.Parse(Json(ModJson("Game", "utility", "local") + "," + ModJson("Skin", "utility", "shared")));
        check(ShareSelection.Classify("Game", true, scan, false, null, utility, "1") == ShareCategory.Gameplay, "the gameplay flag beats the registry");
        check(ShareSelection.RegistryPreset("Game", "1", true, null, utility) == null, "no preset for a gameplay MOD");
        check(ShareSelection.Classify("Game", false, scan, false, ShareCategory.Voice, utility, "1") == ShareCategory.Voice, "a plugin beats the registry");
        check(ShareSelection.RegistryPreset("Skin", "1", false, ShareCategory.Voice, utility) == null, "no preset when a plugin classifies");
        check(ShareSelection.Classify("Skin", false, skin, false, null, utility, "1") == ShareCategory.Personal, "the registry beats the files");
        var contentScan = scan with { Packs = [new("a.pck", ["localization/eng/cards.json"])] };
        check(ShareSelection.Classify("Game", true, contentScan, false, null, utility, "1") == ShareCategory.Content, "content is still found for gameplay MODs");
        // A registry cannot lift a lock: Required comes from the game, not from here.
        var states = ShareSelection.Resolve([new("Game", ShareCategory.Gameplay, ["Lib"], true, Preset: false), new("Lib", ShareCategory.Library, [], false)],
            new Dictionary<string, bool> { ["Game"] = false });
        check(states["Game"] == ShareState.Required && states["Lib"] == ShareState.Dependency, "a required MOD and its dependency stay required");
        var shared = ShareSelection.Resolve([new("Patch", ShareCategory.Compatibility, [], false, Preset: true)], new Dictionary<string, bool>());
        check(shared["Patch"] == ShareState.Chosen, "syncPolicy shared turns a MOD on by default");
        check(ShareSelection.Resolve([new("Patch", ShareCategory.Compatibility, [], false, Preset: true)], new Dictionary<string, bool> { ["Patch"] = false })["Patch"] == ShareState.Off,
            "the player's choice beats syncPolicy");

        // Versions of a registry entry
        var limited = RegistryParser.Parse(Json(ModJson("Old", "utility", versions: "<=1.2")));
        check(ShareSelection.Classify("Old", false, scan, false, null, limited, "1.2") == ShareCategory.Personal, "an entry applies inside its range");
        check(ShareSelection.Classify("Old", false, scan, false, null, limited, "1.3") == ShareCategory.Unclassified, "an entry does not apply outside its range");
        check(ShareSelection.Classify("Old", false, scan, false, null, limited, "x") == ShareCategory.Unclassified, "an unreadable version matches no range");

        // Version ranges
        bool Range(string text, string? version) => VersionRange.TryParse(text, out var range) && range.Matches(version);
        check(Range("<=1.8.3", "1.8.3") && !Range("<=1.8.3", "1.8.4"), "range <=");
        check(Range(">=1.0.0", "1.0") && !Range(">=1.0.0", "0.9.9"), "range >=");
        check(Range(">=1.0 <2.0", "1.5") && !Range(">=1.0 <2.0", "2.0"), "range combined");
        check(!Range(">=1.0", "unknown") && !Range(">=1.0", null), "an unreadable version matches nothing");
        check(!VersionRange.TryParse("abc", out _), "a range that is not one is refused");

        // Recommendations
        var advice = RegistryParser.Parse(Json(recs: Rec("r1", Target("A", "<=1.0") + "," + Target("B"), "Fix", game: ">=0.115.0")));
        AdviceItem[] Eval(params (string, string?)[] mods) => RegistryAdvisor.Evaluate(advice, Have(mods), "0.115.0");
        check(Eval(("A", "1.0"), ("B", "2")).Single().Status == AdviceStatus.Missing, "all targets installed: the missing patch is advised");
        check(Eval(("A", "1.0")).Length == 0, "one of the targets is missing: no advice");
        check(Eval(("A", "1.1"), ("B", "2")).Length == 0, "a target version outside the range: no advice");
        check(Eval(("A", "bad"), ("B", "2")).Length == 0, "an unreadable target version: no advice");
        var old = Eval(("A", "1.0"), ("B", "2"), ("Fix", "0.9")).Single();
        check(old.Status == AdviceStatus.Incompatible && old.InstalledVersion == "0.9", "a patch at a version the entry does not accept is a compatibility warning");
        check(Eval(("A", "1.0"), ("B", "2"), ("Fix", "1.0.0")).Length == 0, "a patch at an accepted version hides the advice");
        check(RegistryAdvisor.Evaluate(advice, Have(("A", "1.0"), ("B", "2")), "0.114.0").Length == 0, "an older game: no advice");
        check(RegistryAdvisor.Evaluate(advice, Have(("A", "1.0"), ("B", "2")), null).Length == 0, "an unknown game version: no advice");
        var order = RegistryParser.Parse(Json(recs: Rec("o", Target("A"), "Z", severity: "optional") + "," + Rec("c", Target("A"), "Y", severity: "critical")));
        check(RegistryAdvisor.Evaluate(order, Have(("A", "1")), null).Select(item => item.Advice.Id).SequenceEqual(["c", "o"]), "critical advice comes first");
        var shown = RegistryParser.Parse(new RegistryFiles(Path.GetTempPath()).Bundled()!);
        check(RegistryAdvisor.Evaluate(shown, Have(("RelicRewardChoice", "1.8.3")), "0.115.0").Any(item => item.Advice.Add.Id == "RelicChoiceSyncFix"),
            "the real registry advises the relic patch for an old RelicRewardChoice");
        check(RegistryAdvisor.Evaluate(shown, Have(("RelicRewardChoice", "1.8.3"), ("STS2ModManager", "1.0"), ("RelicChoiceSyncFix", "1.0.0")), "0.115.0").Length == 0,
            "the real registry is quiet once the patch is installed");
        check(RegistryAdvisor.Evaluate(shown, Have(("RelicRewardChoice", "1.8.3"), ("RelicChoiceSyncFix", "1.0.0")), "0.115.0").Single().Advice.Add.Id == "RelicChoiceStandalonePatch",
            "without STS2MM the standalone patch is advised");

        // Ignoring is tied to the situation
        var store = new RegistryMemory(Json(recs: Rec("r1", Target("A"), "Fix")));
        var service = new RegistryService(store, null, _ => { });
        service.Load();
        var cards = service.Advice([Installed("A", "1.0")], "v0.115.0/abc", "ja");
        check(cards.Length == 1 && cards[0].Reason == "理由" && cards[0].Link == "https://github.com/o/n", "a card has its text and its link");
        service.Ignore(cards[0]);
        check(service.Advice([Installed("A", "1.0")], null, "ja").Length == 0, "an ignored advice stays hidden");
        check(service.Advice([Installed("A", "1.1")], null, "ja").Length == 1, "it returns when the target MOD changes");
        check(service.Advice([Installed("A", "1.0"), Installed("Fix", "0.5")], null, "ja").Length == 1, "it returns when the recommended item changes");
        var again = new RegistryService(store, null, _ => { });
        again.Load();
        check(again.Advice([Installed("A", "1.0")], null, "ja").Length == 0, "an ignore is remembered between starts");
        check(service.Advice([Installed("A", "1.0")], null, "en").Length == 0, "ignoring does not depend on the language");

        // Patch and plugin updates
        // A recommendation with a newest release. The release's own limits are the ones that decide whether it is offered.
        static string Latest(string version = "1.2.0", string? page = "https://github.com/STS2-Modding/Fix/releases", string? game = null,
            string? targets = null, string? api = null, string? severity = null, string? reason = null) =>
            $$"""{ "version": "{{version}}"{{(page == null ? "" : $", \"releasePage\": \"{page}\"")}}{{(game == null ? "" : $", \"game\": \"{game}\"")}}{{(targets == null ? "" : $", \"targets\": [{targets}]")}}{{(api == null ? "" : $", \"pluginApi\": \"{api}\"")}}{{(severity == null ? "" : $", \"severity\": \"{severity}\"")}}{{(reason == null ? "" : $", \"reason\": {{ \"ja\": \"{reason}\", \"en\": \"{reason}\" }}")}} }""";
        static string Entry(string latest, string? fixedIn = null, string kind = "patch", string addVersions = ">=1.0.0", string severity = "critical",
            string? game = ">=0.115.0", string targets = """{ "id": "A", "versions": "<=1.0" }""") =>
            $$"""{ "id": "r1", "targets": [{{targets}}], {{(game == null ? "" : $"\"game\": \"{game}\", ")}}"recommend": { "id": "Fix", "name": "Fix", "kind": "{{kind}}", "versions": "{{addVersions}}", "sources": { "github": { "repository": "o/n" } }, "latest": {{latest}} }, "severity": "{{severity}}", "reason": { "ja": "理由", "en": "reason" }{{(fixedIn == null ? "" : $", \"fixedIn\": {fixedIn}")}} }""";
        ModRegistry Reg(string entry) => RegistryParser.Parse(Json(recs: entry));
        AdviceItem[] Run(ModRegistry registry, string? game, string? api, params (string, string?)[] mods) =>
            RegistryAdvisor.Evaluate(registry, Have(mods), game, api);

        var plain = Reg(Entry(Latest("1.2.0")));
        // Not installed: install it, pointing at the newest release.
        var install = Run(plain, "0.115.0", null, ("A", "1.0")).Single();
        check(install.Status == AdviceStatus.Missing && install.RecommendedVersion == "1.2.0" &&
            install.ReleasePage == "https://github.com/STS2-Modding/Fix/releases", "a missing patch: install the newest release");
        // A newer compatible release: an update notice (not a warning).
        var update = Run(plain, "0.115.0", null, ("A", "1.0"), ("Fix", "1.0.0")).Single();
        check(update.Status == AdviceStatus.Update && update.InstalledVersion == "1.0.0" && update.RecommendedVersion == "1.2.0", "a newer release: update notice");
        // The newest release in use, or newer: nothing is shown.
        check(Run(plain, "0.115.0", null, ("A", "1.0"), ("Fix", "1.2.0")).Length == 0, "the newest release in use: nothing is shown");
        check(Run(plain, "0.115.0", null, ("A", "1.0"), ("Fix", "1.3.0")).Length == 0, "a version newer than the registry knows: nothing is shown");
        check(Run(plain, "0.115.0", null, ("A", "1.0"), ("Fix", "1.0.0")).Single().Severity == AdviceSeverity.Critical, "an update has the severity of the entry by default");
        // A version the entry does not accept: a compatibility warning that names the release to move to.
        var warn = Run(plain, "0.115.0", null, ("A", "1.0"), ("Fix", "0.9.0")).Single();
        check(warn.Status == AdviceStatus.Incompatible && warn.RecommendedVersion == "1.2.0", "an incompatible installed version: warning with the release to move to");
        check(Run(plain, "0.115.0", null, ("A", "1.0"), ("Fix", "unreadable")).Single().Status == AdviceStatus.Incompatible, "an unreadable installed version is a warning too");
        // An update's own severity and reason.
        var own = Reg(Entry(Latest("1.2.0", severity: "optional", reason: "NEW")));
        var ownItem = Run(own, "0.115.0", null, ("A", "1.0"), ("Fix", "1.0.0")).Single();
        check(ownItem.Severity == AdviceSeverity.Optional && ownItem.Reason.Pick("en") == "NEW", "an update can have its own severity and reason");
        check(Run(own, "0.115.0", null, ("A", "1.0")).Single().Reason.Pick("en") == "reason", "an install keeps the reason of the entry");

        // The newest release is never offered where it is not known to work.
        var gameLimited = Reg(Entry(Latest("2.0.0", game: ">=0.116.0")));
        check(Run(gameLimited, "0.115.0", null, ("A", "1.0")).Length == 0, "a release for a newer game is not recommended for install");
        check(Run(gameLimited, "0.115.0", null, ("A", "1.0"), ("Fix", "1.0.0")).Length == 0, "a release for a newer game is not offered as an update");
        check(Run(gameLimited, "0.116.0", null, ("A", "1.0"), ("Fix", "1.0.0")).Single().Status == AdviceStatus.Update, "…and is offered on that game");
        var warnNoOffer = Run(gameLimited, "0.115.0", null, ("A", "1.0"), ("Fix", "0.5.0")).Single();
        check(warnNoOffer.Status == AdviceStatus.Incompatible && warnNoOffer.RecommendedVersion == null, "a warning without an offer when no release fits");
        var forTarget = Reg(Entry(Latest("2.0.0", targets: """{ "id": "A", "versions": "<=0.9" }"""), targets: """{ "id": "A" }"""));
        check(Run(forTarget, "0.115.0", null, ("A", "1.0"), ("Fix", "1.0.0")).Length == 0, "a release for other versions of the target MOD is not offered");
        check(Run(forTarget, "0.115.0", null, ("A", "0.8"), ("Fix", "1.0.0")).Single().Status == AdviceStatus.Update, "…and is offered for the versions it names");
        var plugin = Reg(Entry(Latest("1.1.0", api: ">=0.2 <0.3"), kind: "plugin", game: null, targets: """{ "id": "A" }"""));
        check(Run(plugin, "0.115.0", "0.2", ("A", "1"), ("Fix", "1.0.0")).Single().Status == AdviceStatus.Update, "a plugin release is offered on its plugin API");
        check(Run(plugin, "0.115.0", "0.3", ("A", "1"), ("Fix", "1.0.0")).Length == 0, "a plugin release is not offered on another plugin API");
        check(Run(plugin, "0.115.0", "0.3", ("A", "1")).Length == 0, "…nor recommended for install");
        check(Run(plugin, "0.115.0", null, ("A", "1"), ("Fix", "1.0.0")).Length == 0, "an unknown plugin API offers nothing");
        check(Rejects(Json(recs: Entry(Latest("1.2.0", api: ">=0.2 <0.3")))), "a plugin API range on a patch is refused");

        // Fixed upstream: the patch is no longer needed.
        var fixedUp = Reg(Entry(Latest("1.2.0"), fixedIn: """[ { "id": "A", "versions": ">=1.5" } ]"""));
        var retire = Run(fixedUp, "0.115.0", null, ("A", "1.5"), ("Fix", "1.2.0")).Single();
        check(retire.Status == AdviceStatus.Retire && retire.RecommendedVersion == null && retire.Severity == AdviceSeverity.Recommended, "fixed upstream and installed: retire advice");
        check(Run(fixedUp, "0.115.0", null, ("A", "1.5")).Length == 0, "fixed upstream and not installed: nothing is shown");
        check(Run(fixedUp, "0.115.0", null, ("A", "1.0"), ("Fix", "1.2.0")).Length == 0, "not yet fixed: the current patch is quiet");
        check(Run(fixedUp, "0.115.0", null, ("A", "1.5"), ("Fix", "0.1")).Single().Status == AdviceStatus.Retire, "an old patch of a fixed MOD is retired, not updated");
        check(Run(fixedUp, "0.100.0", null, ("A", "1.5"), ("Fix", "1.2.0")).Single().Status == AdviceStatus.Retire, "retiring does not depend on the game version");
        // A MOD that makes the patch unnecessary: only recommended while that MOD is absent.
        var unlessM = Reg(Entry(Latest("1.2.0"), fixedIn: """[ { "id": "M", "versions": ">=0.0.1" } ]"""));
        check(Run(unlessM, "0.115.0", null, ("A", "1.0")).Single().Status == AdviceStatus.Missing, "the patch is recommended while the replacing MOD is absent");
        check(Run(unlessM, "0.115.0", null, ("A", "1.0"), ("M", "2.0")).Length == 0, "the patch is not recommended once the replacing MOD is installed");
        check(Rejects(Json(recs: Entry(Latest("1.2.0"), fixedIn: """[ { "id": "A" } ]"""))), "fixedIn needs a version range");
        check(Rejects(Json(recs: Entry(Latest("1.2.0"), fixedIn: "[]"))), "an empty fixedIn is refused");

        // Joining a host: the host's version is the one that counts, never the newest release.
        IReadOnlyDictionary<string, string?> Host(params (string, string?)[] mods) => Have(mods);
        AdviceItem[] Join(IReadOnlyDictionary<string, string?> host, params (string, string?)[] mods) =>
            RegistryAdvisor.Evaluate(plain, Have(mods), "0.115.0", null, host);
        check(Join(Host(("Fix", "1.0.0")), ("A", "1.0"), ("Fix", "1.0.0")).Length == 0, "the guest has the host's version: nothing, although a newer release exists");
        var behind = Join(Host(("Fix", "1.1.0")), ("A", "1.0"), ("Fix", "1.0.0")).Single();
        check(behind.Status == AdviceStatus.Update && behind.RecommendedVersion == "1.1.0", "the guest is told to match the host, not the newest release");
        var ahead = Join(Host(("Fix", "1.0.0")), ("A", "1.0"), ("Fix", "1.2.0")).Single();
        check(ahead.Status == AdviceStatus.Incompatible && ahead.RecommendedVersion == "1.0.0", "a guest newer than the host is warned");
        var lacking = Join(Host(("Fix", "1.1.0")), ("A", "1.0")).Single();
        check(lacking.Status == AdviceStatus.Missing && lacking.RecommendedVersion == "1.1.0", "a guest without what the host has is told to get the host's version");
        check(Join(Host(), ("A", "1.0")).Length == 0 && Join(Host(), ("A", "1.0"), ("Fix", "1.0.0")).Length == 0,
            "a host without the patch: no install or update is pushed on the guest");
        check(Join(Host(), ("A", "1.0"), ("Fix", "0.5.0")).Single().Status == AdviceStatus.Incompatible, "an incompatible patch is still a warning");

        // Release pages: only an https releases page on github.com is ever opened.
        foreach (string page in new[] { "http://github.com/o/n/releases", "https://example.com/o/n/releases", "https://github.com/o/n", "https://github.com/o/n/releases?x=1",
                     "https://u@github.com/o/n/releases", "https://github.com:8443/o/n/releases", "https://github.com/o/n/releases/../../x", "javascript:alert(1)" })
            check(Run(Reg(Entry(Latest("1.2.0", page: page))), "0.115.0", null, ("A", "1.0")).Single().ReleasePage == null, $"release page refused: {page}");
        check(Run(Reg(Entry(Latest("1.2.0", page: "https://github.com/o/n/releases/tag/v1.2.0"))), "0.115.0", null, ("A", "1.0")).Single().ReleasePage ==
            "https://github.com/o/n/releases/tag/v1.2.0", "a release tag page is accepted");
        var noPage = Reg(Entry(Latest("1.2.0", page: "https://example.com/x")));
        var fallback = new RegistryService(new RegistryMemory(Json(recs: Entry(Latest("1.2.0", page: "https://example.com/x")))), null, _ => { });
        fallback.Load();
        check(fallback.Advice([Installed("A", "1.0")], "0.115.0", "en")[0].Link == "https://github.com/o/n", "without a usable release page the MOD's own page is the link");
        check(noPage.Advice.Count == 1, "a bad release page does not reject the registry (it is only never opened)");

        // Old data, new readers and the other way round
        var oldData = RegistryParser.Parse(Json(recs: Rec("r1", Target("A"), "Fix")));
        check(oldData.Advice[0].Add.Latest == null && oldData.Advice[0].FixedIn == null, "data without latest or fixedIn reads as before");
        check(RegistryAdvisor.Evaluate(oldData, Have(("A", "1.0")), null).Single().Status == AdviceStatus.Missing, "…and still recommends the install");
        check(Rejects(Json(recs: Entry(Latest("not-a-version")))) && Rejects(Json(recs: Entry(Latest(">=1.0")))), "the latest version must be one plain version");
        check(RegistryParser.Parse(Json(recs: Entry(Latest("1.2.0")), extra: """, "somethingNew": { "x": 1 }""")).Advice.Count == 1, "unknown root fields are ignored");
        check(RegistryParser.Parse(Json(recs: Entry(Latest("1.2.0").Replace("\"version\"", "\"futureField\": 1, \"version\"")))).Advice.Count == 1, "unknown fields in latest are ignored");

        // What the player has hidden or was told
        var newsStore = new RegistryMemory(Json(recs: Entry(Latest("1.2.0"))));
        var news = new RegistryService(newsStore, null, _ => { });
        news.Load();
        InstalledMod[] mods = [Installed("A", "1.0"), Installed("Fix", "1.0.0")];
        var told = news.News(mods, "0.115.0", "en", "0.2");
        check(told.Length == 1 && told[0].Status == AdviceStatus.Update && told[0].RecommendedVersion == "1.2.0", "the title screen tells the update");
        news.MarkTold(told);
        check(news.News(mods, "0.115.0", "en", "0.2").Length == 0, "a notice that was told is not told restarted");
        check(news.Advice(mods, "0.115.0", "en", "0.2").Length == 1, "…but the share screen still lists it");
        var restarted = new RegistryService(newsStore, null, _ => { });
        restarted.Load();
        check(restarted.News(mods, "0.115.0", "en", "0.2").Length == 0, "…also after a restart");
        InstalledMod[] mods2 = [Installed("A", "1.0"), Installed("Fix", "0.9.0")];
        check(restarted.News(mods2, "0.115.0", "en", "0.2").Single().Status == AdviceStatus.Incompatible, "another kind of notice is told");
        restarted.MarkTold(restarted.News(mods2, "0.115.0", "en", "0.2"));
        check(restarted.News(mods2, "0.115.0", "en", "0.2").Length == 0, "…once");
        var nextReg = Reg(Entry(Latest("1.3.0")));
        var next = new RegistryService(newsStore, new FakeFetch(() => Json(recs: Entry(Latest("1.3.0")), updated: "2026-12-23")), _ => { });
        next.Load();
        check(next.Refresh(CancellationToken.None).GetAwaiter().GetResult(), "newer data is taken");
        check(next.News(mods, "0.115.0", "en", "0.2").Single().RecommendedVersion == "1.3.0", "a newer release is told restarted");
        var hide = next.Advice(mods, "0.115.0", "en", "0.2")[0];
        next.Ignore(hide);
        check(next.Advice(mods, "0.115.0", "en", "0.2").Length == 0 && next.News(mods, "0.115.0", "en", "0.2").Length == 0, "an ignored notice is gone everywhere");
        check(nextReg.Advice.Count == 1, "data is read");
        // The offline case: nothing can be fetched and nothing breaks.
        var offline = new RegistryService(new RegistryMemory(Json(recs: Entry(Latest("1.2.0")))), new FailingFetch(), _ => { });
        offline.Load();
        check(!offline.Refresh(CancellationToken.None).GetAwaiter().GetResult() && offline.News(mods, "0.115.0", "en", "0.2").Length == 1,
            "offline: the data in use still answers and nothing throws");

        // Localized text
        var text = new LocalizedText(new Dictionary<string, string> { ["ja"] = "J", ["en"] = "E", ["fr"] = "F", ["pt-BR"] = "B" }, "ja");
        check(text.Pick("fr") == "F" && text.Pick("fr_CA") == "F" && text.Pick("pt-BR") == "B" && text.Pick("de") == "J" && text.Pick(null) == "J",
            "text: the locale, its language, the base language");
        check(new LocalizedText(new Dictionary<string, string> { ["en"] = "E", ["fr"] = "F" }, "ja").Pick("de") == "E", "text: English when the base language is missing");
        check(new LocalizedText(new Dictionary<string, string> { ["fr"] = "F" }, "ja").Pick("de") == "F", "text: the first one at the end");

        // Bad data is rejected whole
        string good = Json(ModJson("A", "utility"));
        check(!Rejects(good), "a good file is accepted");
        check(Rejects("{ not json"), "invalid JSON is rejected");
        check(Rejects(""), "an empty file is rejected");
        check(Rejects(Json(schema: "2")), "an unsupported schema is rejected");
        check(Rejects(Json(schema: "\"1\"")), "a schema that is not a number is rejected");
        check(Rejects(Json(ModJson("A", "gadget"))), "an unknown category is rejected");
        check(Rejects(Json(ModJson("A", "utility", "sometimes"))), "an unknown sync policy is rejected");
        check(Rejects(Json(recs: Rec("r", Target("A"), "B", severity: "urgent"))), "an unknown severity is rejected");
        check(Rejects(Json(recs: Rec("r", Target("A"), "B", kind: "virus"))), "an unknown kind is rejected");
        check(Rejects(Json(ModJson("A", "utility", versions: "soon"))), "a bad version range is rejected");
        check(Rejects(Json(updated: "yesterday")), "a bad date is rejected");
        check(Rejects(Json(ModJson("a b", "utility"))), "a bad ID is rejected");
        check(Rejects(good.Replace("\"mods\"", "\"things\"")), "a missing list is rejected");
        check(Rejects(Json(mods: string.Join(",", Enumerable.Range(0, 30000).Select(i => ModJson("M" + i, "utility"))))), "an oversize file is rejected");
        check(!Rejects(Json(extra: ", \"future\": 1")), "unknown fields are ignored");

        // Sources
        string? Link(string json) => RegistryParser.Parse(Json(recs: Rec("r", Target("A"), "B", sources: json))).Advice[0].Add.Sources.Link();
        check(Link("""{ "steamWorkshop": { "publishedFileId": "12", "url": "https://steamcommunity.com/sharedfiles/filedetails/?id=12" }, "github": { "repository": "o/n" } }""")
            == "https://steamcommunity.com/sharedfiles/filedetails/?id=12", "the Workshop page comes first");
        check(Link("""{ "steamWorkshop": { "publishedFileId": "12" } }""") == "https://steamcommunity.com/sharedfiles/filedetails/?id=12", "a Workshop link from its ID");
        check(Link("""{ "steamWorkshop": { "publishedFileId": "12", "url": "http://steamcommunity.com/x" }, "nexus": { "modId": "3", "url": "https://www.nexusmods.com/m/3" } }""")
            == "https://steamcommunity.com/sharedfiles/filedetails/?id=12", "an http address is not used");
        check(Link("""{ "nexus": { "modId": "3", "url": "https://www.nexusmods.com/m/3" }, "github": { "repository": "o/n" } }""") == "https://www.nexusmods.com/m/3", "Nexus before GitHub");
        check(Link("""{ "nexus": { "modId": "3", "url": "https://evil.example/m/3" } }""") == null, "an address on another host is not used");
        check(Link("""{ "github": { "repository": "o/n" } }""") == "https://github.com/o/n", "a GitHub page from the repository");
        check(Link("""{ "github": { "repository": "o/../n" } }""") == null && Link("""{ "github": { "repository": "x y/z" } }""") == null &&
            Link("""{ "github": { "repository": "a/b/c" } }""") == null, "a bad repository gives no link");
        check(Link("{}") == null, "no source: no link");

        // Where data comes from, and what a failure leaves alone
        string bundledOld = Json(ModJson("A", "utility"), updated: "2026-01-01");
        string newer = Json(ModJson("A", "library"), updated: "2026-06-01");
        string older = Json(ModJson("A", "voice"), updated: "2025-01-01");
        ShareCategory? Now(RegistryService s) => s.Current.Find("A")?.Category;
        var s1 = new RegistryService(new RegistryMemory(bundledOld, newer), null, _ => { }); s1.Load();
        check(Now(s1) == ShareCategory.Library, "a newer cache replaces the bundled copy");
        var s2 = new RegistryService(new RegistryMemory(bundledOld, older), null, _ => { }); s2.Load();
        check(Now(s2) == ShareCategory.Personal, "an older cache does not");
        var s3 = new RegistryService(new RegistryMemory(bundledOld, "{ broken"), null, _ => { }); s3.Load();
        check(Now(s3) == ShareCategory.Personal, "a corrupt cache is skipped");
        var s4 = new RegistryService(new RegistryMemory("{ broken", newer), null, _ => { }); s4.Load();
        check(Now(s4) == ShareCategory.Library, "a corrupt bundled copy leaves the cache");
        var s5 = new RegistryService(new RegistryMemory(null), null, _ => { }); s5.Load();
        check(s5.Current == ModRegistry.Empty && s5.Advice([], null, "ja").Length == 0, "no data at all is an empty registry");

        var log = new List<string>();
        async Task<bool> Fetch(RegistryMemory data, Func<string> answer, Action<RegistryService>? after = null)
        {
            var service = new RegistryService(data, new FakeFetch(answer), log.Add);
            service.Load();
            bool changed = await service.Refresh(CancellationToken.None);
            after?.Invoke(service);
            return changed;
        }
        var kept = new RegistryMemory(bundledOld);
        bool replaced = Fetch(kept, () => newer, s => check(Now(s) == ShareCategory.Library, "fetched data is used")).Result;
        check(replaced && kept.Cached == newer && kept.Saves == 1, "fetched data is cached");
        foreach (var (name, answer) in new (string, Func<string>)[]
        {
            ("offline", () => throw new HttpRequestException("offline")), ("invalid JSON", () => "{ nope"),
            ("an unsupported schema", () => Json(schema: "9")), ("an unknown enum", () => Json(ModJson("A", "gadget"), updated: "2027-01-01")),
            ("an oversize file", () => new string(' ', RegistryParser.MaxBytes + 1)), ("an older file", () => older)
        })
        {
            var data = new RegistryMemory(bundledOld, newer);
            log.Clear();
            bool changed = Fetch(data, answer, s => check(Now(s) == ShareCategory.Library, $"{name}: the last good data stays in use")).Result;
            check(!changed && data.Cached == newer && data.Saves == 0 && log.Count == 1, $"{name}: nothing is cached and one line is logged");
        }

        // Fetching is limited to a few hosts
        check(RegistrySource.Parse(null) == RegistrySource.Default && RegistrySource.Parse("{ nope").Url == RegistrySource.DefaultUrl, "no usable source file: the default address");
        check(RegistrySource.Parse("""{ "enabled": false }""") is { Enabled: false }, "fetching can be turned off");
        check(RegistrySource.Parse("""{ "url": "https://example.github.io/reg/registry.json" }""").Url == "https://example.github.io/reg/registry.json", "a github.io address is accepted");
        check(RegistrySource.Parse("""{ "url": "https://raw.githubusercontent.com/o/n/main/registry.json" }""").Url.StartsWith("https://raw.githubusercontent.com/"), "a raw address is accepted");
        foreach (string url in new[] { "http://example.github.io/r.json", "https://example.com/r.json", "https://github.io.evil.com/r.json",
                     "https://user@example.github.io/r.json", "https://example.github.io:8443/r.json", "file:///c:/r.json", "example.github.io" })
            check(RegistrySource.Parse($$"""{ "url": "{{url}}" }""").Url == RegistrySource.DefaultUrl, $"address refused: {url}");

        // The cache file is replaced whole
        string folder = Path.Combine(Path.GetTempPath(), "dps-registry-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new RegistryFiles(folder);
            check(files.Cache() == null && files.Ignored().Count == 0, "no files yet: nothing read");
            files.SaveCache(newer);
            files.SaveCache(bundledOld);
            check(files.Cache() == bundledOld && Directory.GetFiles(folder).Length == 1, "the cache is written whole, leaving no temporary file");
            files.SaveIgnored(new() { ["r1"] = "A=1|Fix=" });
            check(files.Ignored()["r1"] == "A=1|Fix=", "hidden advice is stored");
            File.WriteAllText(Path.Combine(folder, "registry-ignore.json"), "{ broken");
            check(files.Ignored().Count == 0, "a broken ignore file reads as empty");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
