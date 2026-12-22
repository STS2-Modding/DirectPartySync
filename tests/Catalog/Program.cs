using System.Text.Json;
using System.Text.Json.Nodes;

try
{
    string local = Path.GetFullPath(args[0]);
    string workshop = Path.GetFullPath(args[1]);
    string output = Path.GetFullPath(args[2]);
    string? appData = args.ElementAtOrDefault(3);
    List<(string Id, string Source, bool Enabled)> saved = [];
    List<string> configs = [];
    if (appData != null)
    {
        var settings = ModCatalog.Files(appData).Where(path => Path.GetFileName(path) == "settings.save")
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (settings != null && JsonNode.Parse(File.ReadAllText(settings))?["mod_settings"]?["mod_list"] is JsonArray rows)
            foreach (var item in rows.OfType<JsonObject>())
                saved.Add((item["id"]?.GetValue<string>() ?? "", item["source"]?.ToString() ?? "", item["is_enabled"]?.GetValue<bool>() ?? true));
        configs.AddRange(Directory.Exists(Path.Combine(appData, "mod_configs"))
            ? Directory.EnumerateFiles(Path.Combine(appData, "mod_configs")).Select(Path.GetFileName).OfType<string>() : []);
    }
    var roots = Directory.EnumerateDirectories(local).Select(root => (Root: root, Source: "ModsDirectory"))
        .Concat(Directory.EnumerateDirectories(workshop).Select(root => (root, "SteamWorkshop"))).Append((local, "ModsDirectory"));
    var report = new List<object>();
    int count = 0;
    foreach (var (root, source) in roots)
    {
        var files = (root == local ? Directory.EnumerateFiles(local) : ModCatalog.Files(root)).ToArray();
        var manifests = new List<object>();
        foreach (string file in files.Where(x => ModCatalog.HasExtension(x, ".json")))
        {
            try
            {
                if (new FileInfo(file).Length > 1024 * 1024)
                    continue;
                if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject json || json["id"] is not JsonValue idValue ||
                    !idValue.TryGetValue(out string? id) || string.IsNullOrWhiteSpace(id))
                    continue;
                var match = saved.Where(x => x.Id == id && (x.Source.Equals(source, StringComparison.OrdinalIgnoreCase) ||
                    x.Source.Replace("_", "").Equals(source, StringComparison.OrdinalIgnoreCase))).ToArray();
                manifests.Add(new { Path = Path.GetRelativePath(root, file), Id = id,
                    Name = json["name"]?.ToString(), Version = json["version"]?.ToString(),
                    ConfiguredEnabled = match.Length == 0 ? (bool?)null : match[0].Enabled,
                    Dependencies = json["dependencies"], AffectsGameplay = json["affects_gameplay"]?.GetValue<bool>() ?? true,
                    ConfigFiles = configs.Where(x => Path.GetFileNameWithoutExtension(x).Equals(id, StringComparison.OrdinalIgnoreCase)) });
            }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
        }
        var inspection = ModCatalog.Inspect(root, files);
        report.Add(new { Package = Path.GetFileName(root), Source = source, Mods = manifests, Inspection = inspection });
        count += manifests.Count;
    }
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions
    {
        WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    }));
    Console.WriteLine($"Catalog: {report.Count} packages, {count} manifest candidates.");
    var p = DependencyResolver.Sort([new("A", ["B"], []), new("B", [], []), new("C", ["Z"], [])], ["A", "C", "B"]);
    if (Array.IndexOf(p.Order, "B") > Array.IndexOf(p.Order, "A") || !p.Warnings.Any(w => w.ToString().Contains("Z")))
        throw new InvalidOperationException("Dependency regression");
    if (!DependencyResolver.Sort([new("A", ["B"], []), new("B", ["A"], [])], ["B", "A"]).HasCycle)
        throw new InvalidOperationException("Cycle regression");
    SortNode[] mods = [new("SkinPlugin", ["Manager"], []), new("Manager", [], [])];
    if (!DependencyResolver.BlockedDisables(mods, ["SkinPlugin"], ["Manager"]).SequenceEqual(["SkinPlugin → Manager"]))
        throw new InvalidOperationException("An enabled dependent did not block disabling its manager");
    if (DependencyResolver.BlockedDisables(mods, ["SkinPlugin", "Manager"], ["Manager"]).Length != 0)
        throw new InvalidOperationException("Enabled alternate source was not recognised");
    if (DependencyResolver.BlockedDisables(mods, [], ["SkinPlugin", "Manager"]).Length != 0)
        throw new InvalidOperationException("Disabled dependent incorrectly blocked its manager");
    var proposed = DependencyResolver.ReorderEnabled(new[] { (Id: "A", Enabled: true), (Id: "Disabled", Enabled: false), (Id: "B", Enabled: true) },
        row => row.Enabled, row => row.Id, ["B", "A"]);
    if (!proposed.Select(row => row.Id).SequenceEqual(["B", "Disabled", "A"]))
        throw new InvalidOperationException("Order proposal moved disabled entries");
    Inspection Pack(params string[] paths) => new([], [new PackInfo("fixture.pck", paths)], [], [], [], []);
    var modelFeature = new Feature("model", FeatureKind.Model, "defect", "fixture", "path-evidence");
    var pure = Pack("model.tscn") with { Features = [modelFeature] };
    if (SkinClassification.Describe(pure) is not { Character: "defect", Bundled.Length: 0 })
        throw new InvalidOperationException("Pure character fixture was not detected");
    var icon = new Feature("icon", FeatureKind.Interface, "defect", "fixture", "path-evidence");
    if (SkinClassification.Describe(pure with { Features = [modelFeature, icon] }) is not { Bundled.Length: 0 })
        throw new InvalidOperationException("A character's own icon made its skin look mixed");
    foreach (var kind in new[] { FeatureKind.CardIllustration, FeatureKind.Sound, FeatureKind.Interface, FeatureKind.CombatVoice })
        if (SkinClassification.Describe(pure with { Features = [modelFeature, new Feature("mixed", kind, null, "fixture", "path-evidence")] })
            is not { Bundled.Length: 1 })
            throw new InvalidOperationException($"Bundled part was not reported: {kind}");
    if (SkinClassification.Describe(pure with { Features = [modelFeature, modelFeature with { Id = "other", Character = "silent" }] }) != null)
        throw new InvalidOperationException("A two-character package was offered as one character's skin");
    Console.WriteLine("PASS: character skin detection and bundled parts.");
    SortNode[] unsorted = [new("Feature", [], []), new("Framework", [], []), new("User", ["Framework"], []), new("Lonely", ["Gone"], [])];
    var priority = DependencyResolver.LibrariesFirst(unsorted, ["Feature", "Framework", "User", "Lonely"], id => false);
    if (priority.Preferred[0] != "Framework" || priority.Reasons.Length != 1)
        throw new InvalidOperationException("A depended-upon framework was not preferred first");
    var problems = DependencyResolver.Problems([new("User", ["Framework"], []), new("Lonely", ["Gone"], []),
        new("A", ["B"], []), new("B", ["A"], [])], ["User", "Framework", "Lonely", "A", "B"]);
    if (!problems.Any(x => x.Key == "order.depDisabled" && x.Args.Contains("Framework")) ||
        !problems.Any(x => x.Key == "order.depMissing" && x.Args.Contains("Gone")) || !problems.Any(x => x.Key == "order.cycle"))
        throw new InvalidOperationException("Dependency problems were not listed");
    Console.WriteLine("PASS: library priority, disabled, missing and cyclic dependencies.");
    ShareCandidate[] offered =
    [
        new("Rules", ShareCategory.Gameplay, ["Core"], true), new("Core", ShareCategory.Library, [], true),
        new("Skin", ShareCategory.CharacterSkin, ["Lib"], false), new("Lib", ShareCategory.Library, [], false),
        new("Meter", ShareCategory.Interface, [], false), new("Unknown", ShareCategory.Unclassified, [], false)
    ];
    var shares = ShareSelection.Resolve(offered, new Dictionary<string, bool> { ["Rules"] = false });
    if (shares["Rules"] != ShareState.Required || shares["Skin"] != ShareState.Chosen || shares["Lib"] != ShareState.Dependency ||
        shares["Meter"] != ShareState.Off || shares["Unknown"] != ShareState.Off)
        throw new InvalidOperationException("Share defaults or required locks are wrong");
    shares = ShareSelection.Resolve(offered, new Dictionary<string, bool> { ["Skin"] = false, ["Meter"] = true });
    if (shares["Lib"] != ShareState.Off || shares["Meter"] != ShareState.Chosen)
        throw new InvalidOperationException("Dependencies were not recalculated after a change");
    var drop = new Dictionary<string, bool> { ["Rules"] = false, ["Core"] = false };
    var unlocked = ShareSelection.Resolve(offered, drop, unlockRequired: true);
    if (unlocked["Rules"] != ShareState.Off || unlocked["Core"] != ShareState.Off ||
        ShareSelection.Resolve([offered[0] with { Fixed = true }, offered[1]], drop, unlockRequired: true)["Rules"] != ShareState.Required ||
        ShareSelection.Resolve(offered, new Dictionary<string, bool> { ["Core"] = false }, unlockRequired: true)["Core"] != ShareState.Dependency)
        throw new InvalidOperationException("Unlocking required MODs is wrong");
    if (ShareSelection.Classify("x", false, pure with { Features = [modelFeature] }, false) != ShareCategory.CharacterSkin ||
        ShareSelection.Classify("x", false, pure with { Features = [modelFeature] }, true) != ShareCategory.CharacterSkin ||
        ShareSelection.Classify("x", false, Pack(), true) != ShareCategory.Library ||
        ShareSelection.Classify("x", true, Pack(), false) != ShareCategory.Gameplay ||
        ShareSelection.Classify("x", true, Pack(), false, ShareCategory.Personal) != ShareCategory.Personal ||
        // Without a plugin that knows them, MODs are judged by their files alone.
        ShareSelection.Classify("SomeOtherMod", false, Pack(), false) != ShareCategory.Unclassified)
        throw new InvalidOperationException("Share categories are wrong");
    Console.WriteLine("PASS: share categories, defaults, required locks and dependency recalculation.");
    var overlaps = new Dictionary<string, Inspection>
    {
        ["A"] = Pack("characters/test.png", "characters/test.png", "cards/a.png"),
        ["B"] = Pack("characters/test.png", "cards/a.png"),
        ["C"] = Pack("characters/test.png")
    };
    var effects = PckOrderEffects.Describe(overlaps, ["A", "B", "C"], ["B", "A", "C"]);
    if (effects.Length != 1 || effects[0].Key != "diag.pck.order" || !effects[0].Args.Contains("A") || !effects[0].Args.Contains("B") || !effects[0].Args.Contains(2))
        throw new InvalidOperationException("Changed PCK overlap was not correctly reported");
    if (PckOrderEffects.Describe(overlaps, ["A", "B"], ["A", "B"]).Length != 0 ||
        PckOrderEffects.Describe(overlaps, ["A", "B", "C"], ["C", "B"]).Length != 1)
        throw new InvalidOperationException("PCK effect report included unchanged or disabled pairs");
    Console.WriteLine("PASS: dependency priority, missing dependency, and dependency cycle.");
    Console.WriteLine("PASS: PCK overlap order changes, duplicate paths, and inactive mods.");
}
catch (Exception error) { Console.Error.WriteLine(error.Message); Environment.ExitCode = 1; }
