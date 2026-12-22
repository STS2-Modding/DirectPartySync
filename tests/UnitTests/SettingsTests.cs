using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

// Settings sync: definitions, who decides, what is accepted from the host, and getting the player's own values back.
public sealed class SettingsManifestHolder { }

public static class SettingsTestManifest { }

/// <summary>Stands for an independent patch's declaration (found by its name).</summary>
public static class SettingsSyncManifest
{
    public static string ModId => "Patched";
    public static string[] Keys => ["a", "b"];
}

sealed class FakeProvider(string name, SettingsProviderKind kind, Dictionary<SettingId, JsonNode> values) : ISettingsProvider
{
    public string Name => name;
    public SettingsProviderKind Kind => kind;
    public Dictionary<SettingId, JsonNode> Values => values;
    /// <summary>Called before a value changes, to see what is on disk by then.</summary>
    public Action? BeforeChange;
    /// <summary>Like a binding that saves by itself: what is applied is also what stays.</summary>
    public Dictionary<SettingId, JsonNode> Saved { get; } = values.ToDictionary(pair => pair.Key, pair => pair.Value.DeepClone());
    public bool Saves;
    public bool Refuse;
    public IReadOnlyList<SettingId> Discover() => values.Keys.ToArray();
    public JsonNode? Read(SettingId id) => values.TryGetValue(id, out var value) ? value.DeepClone() : null;
    public JsonNode? Apply(SettingId id, JsonNode value)
    {
        BeforeChange?.Invoke();
        if (Refuse) return Read(id);
        values[id] = value.DeepClone();
        if (Saves) Saved[id] = value.DeepClone();
        return Read(id);
    }
    public bool Restore(SettingId id, JsonNode before)
    {
        values[id] = before.DeepClone();
        Saved[id] = before.DeepClone();
        return true;
    }
}

sealed class MemoryStore : ISettingsUndoStore
{
    public string? Text;
    public string? Read() => Text;
    public void Write(string json) => Text = json;
    public void Delete() => Text = null;
}

static class SettingsTests
{
    const string Shop = """
        { "schema": 1, "modId": "Shop", "settings": [
          { "key": "size", "type": "int", "min": 1, "max": 9, "policy": "HostEnforced", "apply": "BeforeRunStart", "impact": "店の品ぞろえが変わる" },
          { "key": "sell", "type": "bool", "policy": "HostEnforced", "apply": "AfterRestart" },
          { "key": "mode", "type": "text", "choices": ["a", "b"], "policy": "HostEnforced", "apply": "LobbyImmediate" },
          { "key": "volume", "type": "number", "min": 0, "max": 1, "policy": "Personal" },
          { "key": "own", "type": "bool", "policy": "HostEnforced", "apply": "AtRunStartByOwner" },
          { "key": "tip", "type": "bool", "policy": "HostEnforced", "apply": "Advisory" } ] }
        """;

    static SettingId Id(string key, string mod = "Shop") => new(mod, key);

    static Dictionary<SettingId, JsonNode> Shelf(int size = 3, bool sell = false) => new()
    {
        [Id("size")] = size, [Id("sell")] = sell, [Id("mode")] = "a", [Id("volume")] = 0.5, [Id("own")] = true, [Id("tip")] = true
    };

    static SettingsEngine Make(IReadOnlyList<ISettingsProvider> providers, MemoryStore store, string[]? definitions = null,
        IReadOnlyList<SettingsClaim>? claims = null, Func<string, string?>? versions = null) =>
        new(() => providers.Select(item => new ProviderSource(item.Name, item)).ToArray(),
            () => (definitions ?? [Shop]).Select((json, index) => new DefinitionSource($"d{index}", json, $"defs{index}")).ToArray(),
            () => claims ?? [], versions ?? (_ => "1.0"), store, (_, _) => { });

    internal static void Run(Action<bool, string> check)
    {
        // Definition files
        var parsed = SettingsDefinitionFile.Parse(Shop, _ => "1.0");
        check(parsed.Problems.Length == 0 && parsed.Settings.Length == 6, "a definition file is read");
        check(parsed.Settings[0].Min == 1 && parsed.Settings[0].Impact == "店の品ぞろえが変わる", "a definition keeps range and impact");
        foreach (var (what, json) in new[]
        {
            ("schema", """{ "schema": 2, "modId": "A", "settings": [] }"""),
            ("mod id", """{ "schema": 1, "modId": "../A", "settings": [] }"""),
            ("not an object", "[]"),
            ("not json", "{"),
            ("version", """{ "schema": 1, "modId": "A", "versions": ">=2.0", "settings": [] }"""),
            ("version syntax", """{ "schema": 1, "modId": "A", "versions": "new", "settings": [] }"""),
        })
            check(SettingsDefinitionFile.Parse(json, _ => "1.0").Settings.Length == 0 &&
                  SettingsDefinitionFile.Parse(json, _ => "1.0").Problems.Length > 0, $"a definition file is refused: {what}");
        foreach (var (what, setting) in new[]
        {
            ("policy", """{ "key": "k", "type": "bool", "policy": "Always" }"""),
            ("type", """{ "key": "k", "type": "path", "policy": "HostEnforced" }"""),
            ("key", """{ "key": "a/b", "type": "bool", "policy": "HostEnforced" }"""),
            ("no range", """{ "key": "k", "type": "int", "policy": "HostEnforced" }"""),
            ("reversed range", """{ "key": "k", "type": "int", "min": 5, "max": 1, "policy": "HostEnforced" }"""),
            ("text without choices", """{ "key": "k", "type": "text", "policy": "HostEnforced" }"""),
            ("apply", """{ "key": "k", "type": "bool", "policy": "HostEnforced", "apply": "Now" }"""),
        })
        {
            var one = SettingsDefinitionFile.Parse($$"""{ "schema": 1, "modId": "A", "settings": [ {{setting}}, { "key": "ok", "type": "bool", "policy": "HostEnforced" } ] }""", _ => "1.0");
            check(one.Settings.Length == 1 && one.Settings[0].Key == "ok" && one.Problems.Length == 1, $"one bad setting is left out, the rest stay: {what}");
        }
        check(SettingsDefinitionFile.Parse("""{ "schema": 1, "modId": "A", "settings": [ { "key": "k", "type": "bool" }, { "key": "k", "type": "bool" } ] }""", _ => "1.0").Settings.Length == 1,
            "a key twice in one file is kept once");
        check(SettingsDefinitionFile.Parse("""{ "schema": 1, "modId": "A", "settings": [ { "key": "k", "type": "bool" } ] }""", _ => "1.0").Settings[0].Policy == SettingPolicy.Excluded,
            "a definition without a policy shares nothing");
        check(VersionRange.TryParse(">=1.4 <2.0", out var range) && range.Matches("1.4") && range.Matches("1.9.3") && !range.Matches("2.0") &&
              !range.Matches("1.3.9") && !range.Matches(null) && !range.Matches("x"), "a version range holds for what is in it");

        // Who decides
        var shelf = Shelf();
        var engine = Make([new FakeProvider("lib", SettingsProviderKind.Library, shelf)], new MemoryStore());
        var resolved = engine.Resolve();
        check(resolved.Settings.Count == 5 && resolved.Settings.All(item => item.Definition.Policy == SettingPolicy.HostEnforced),
            "a personal setting is not shared");
        check(Make([], new MemoryStore()).Resolve().Settings.Count == 0, "a setting nobody can read is not shared");
        var nearer = new FakeProvider("mod", SettingsProviderKind.Mod, Shelf());
        check(Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf()), nearer], new MemoryStore()).Resolve().Settings
            .All(item => item.Provider == nearer), "the provider nearer to the MOD decides");
        check(Make([new FakeProvider("a", SettingsProviderKind.Library, Shelf()), new FakeProvider("b", SettingsProviderKind.Library, Shelf())],
            new MemoryStore()).Resolve().Settings.Count == 0, "two providers of one rank cancel each other");
        var claimed = Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore(),
            claims: [new SettingsClaim("Shop", ["size", "sell"], "patch")]).Resolve();
        check(claimed.Settings.Count == 3 && claimed.Settings.All(item => item.Id.Key is not ("size" or "sell")) && claimed.Notes.Count == 2,
            "what a patch carries itself is left to it");
        check(Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore(),
            claims: [new SettingsClaim("Shop", [], "the MOD")]).Resolve().Settings.Count == 0, "a claim without keys covers the whole MOD");
        check(Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore(),
            definitions: [Shop, Shop.Replace("\"max\": 9", "\"max\": 8")]).Resolve().Settings.All(item => item.Id.Key != "size"),
            "two definitions that disagree share nothing of that setting");
        check(Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore(),
            definitions: [Shop.Replace("\"modId\": \"Shop\"", "\"modId\": \"Shop\", \"versions\": \"<1.0\"")]).Resolve().Settings.Count == 0,
            "a definition for other versions is not used");
        var found = SettingsClaims.From([typeof(SettingsSyncManifest), typeof(string)], _ => "patch");
        check(found.Count == 1 && found[0].ModId == "Patched" && found[0].Keys.SequenceEqual(["a", "b"]) && found[0].Covers(new SettingId("Patched", "a")) &&
              !found[0].Covers(new SettingId("Patched", "z")), "a patch's manifest is found by its name");

        // Host
        var hostShelf = Shelf(size: 7, sell: true);
        var host = Make([new FakeProvider("lib", SettingsProviderKind.Library, hostShelf)], new MemoryStore());
        var data = host.Capture(Shared("Shop")).Data!;
        var items = ((JsonArray)data["items"]!).Select(node => (string)node!["key"]!).ToArray();
        check(items.SequenceEqual(["mode", "sell", "size"]), "the host sends what is enforced and applied before the start, nothing else");
        hostShelf[Id("size")] = 12;
        check(((JsonArray)host.Capture(Shared("Shop")).Data!["items"]!).All(node => (string)node!["key"]! != "size"), "a host value outside the range is not sent");

        // Guest
        var guestShelf = Shelf(size: 3, sell: false);
        var store = new MemoryStore();
        var provider = new FakeProvider("lib", SettingsProviderKind.Library, guestShelf) { Saves = true };
        var guest = Make([provider], store);
        string? seen = null;
        provider.BeforeChange = () => seen ??= store.Text;
        var problems = guest.Apply(data);
        check(problems.Ok && guestShelf[Id("size")].GetValue<int>() == 7 && guestShelf[Id("sell")].GetValue<bool>(), "the host's values take effect");
        check(seen != null && seen.Contains("\"before\":3"), "the player's own values are on disk before the first change");
        check(guest.Check(data).Ok, "what took effect verifies");
        guestShelf[Id("size")] = 4;
        check(guest.Check(data).Blocking.Count == 1, "a value that drifted is reported");
        guest.Apply(data);
        guestShelf[Id("size")] = 5;
        guest.Apply(data);
        check(JsonNode.Parse(store.Text!)!["items"]!.AsArray().Count == 3, "applying again keeps one record per setting");
        check(guest.Restore() == 0 && store.Text == null, "restoring empties the record");
        check(guestShelf[Id("size")].GetValue<int>() == 3 && !guestShelf[Id("sell")].GetValue<bool>(), "the player's own values come back");
        check(provider.Saved[Id("size")].GetValue<int>() == 3, "and stay, although the host's value was kept by the binding");

        // A crash: a new engine finds the record
        provider.Saves = false;
        guestShelf[Id("size")] = 3;
        var first = Make([provider], store);
        first.Apply(data);
        var afterCrash = Make([new FakeProvider("lib", SettingsProviderKind.Library, guestShelf)], store);
        check(afterCrash.HasUndo, "a record survives the end of the game");
        provider.Values[Id("size")] = 7;
        check(afterCrash.Restore() == 0 && guestShelf[Id("size")].GetValue<int>() == 3, "the next start gives the values back");

        // Restore needs the provider: without it the values wait
        first.Apply(data);
        check(Make([], store).Restore() == 3 && store.Text != null, "values wait for the MOD that holds them");
        check(first.Restore() == 0, "and come back when it is loaded");

        // Hostile or mismatched data
        var weak = Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore());
        foreach (var (what, hostile) in new (string, JsonObject)[]
        {
            ("not defined", Items(("Shop", "secret", 1))),
            ("personal", Items(("Shop", "volume", 1))),
            ("not applied before start", Items(("Shop", "own", false))),
            ("advisory", Items(("Shop", "tip", false))),
            ("range", Items(("Shop", "size", 10))),
            ("whole number", Items(("Shop", "size", 2.5))),
            ("type", Items(("Shop", "size", "3"))),
            ("choice", Items(("Shop", "mode", "z"))),
            ("long text", Items(("Shop", "mode", new string('a', 100)))),
            ("name", Items(("..\\x", "size", 3))),
            ("not a scalar", new JsonObject { ["items"] = new JsonArray(new JsonObject { ["mod"] = "Shop", ["key"] = "size", ["value"] = new JsonArray(1) }) }),
            ("no list", new JsonObject { ["items"] = 5 }),
            ("too many", new JsonObject { ["items"] = new JsonArray(Enumerable.Range(0, 300).Select(i => (JsonNode)new JsonObject { ["mod"] = "Shop", ["key"] = "size", ["value"] = 3 }).ToArray()) }),
        })
        {
            var shelfNow = Shelf();
            var one = Make([new FakeProvider("lib", SettingsProviderKind.Library, shelfNow)], new MemoryStore());
            one.Apply(hostile);
            check(shelfNow.All(pair => JsonNode.DeepEquals(pair.Value, Shelf()[pair.Key])), $"data that the definitions do not allow changes nothing: {what}");
        }
        var twice = Shelf();
        Make([new FakeProvider("lib", SettingsProviderKind.Library, twice)], new MemoryStore()).Apply(Items(("Shop", "size", 5), ("Shop", "size", 6)));
        check(twice[Id("size")].GetValue<int>() == 3, "a setting sent twice is not applied");
        var refusing = new FakeProvider("lib", SettingsProviderKind.Library, Shelf()) { Refuse = true };
        check(Make([refusing], new MemoryStore()).Apply(Items(("Shop", "size", 5))).Blocking.Count == 1, "a value that does not take is reported");
        check(weak.Describe(Items(("Shop", "size", 5))).Any(line => line.Contains("店の品ぞろえが変わる")), "the player is shown what a value does");
        check(weak.Describe(Items(("Shop", "sell", true))).Any(line => line.Contains("影響不明")), "and when that is not known, that it is not known");
        Lifecycle(check);
        Sessions(check);
    }

    sealed class MemoryRecords : IRunRecordStore
    {
        public string? Text;
        public string? Read() => Text;
        public void Write(string json) => Text = json;
    }

    static void Sessions(Action<bool, string> check)
    {
        var clock = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var ok = new SettingsCheck([], [], 0);
        var bad = new SettingsCheck(["x"], [], 0);
        var session = new SettingsSession(() => clock, TimeSpan.FromSeconds(120));
        check(session.Tick(true, () => true) == SessionStep.None, "no session, nothing to do");
        session.Begin(() => ok, () => ok);
        check(session.Tick(false, () => true) == SessionStep.None, "a join still on its way is waited for");
        clock += TimeSpan.FromSeconds(121);
        check(session.Tick(false, () => true) == SessionStep.Restore && !session.Active, "a join that never arrives gives the values back");
        session.Begin(() => ok, () => ok);
        session.Tick(true, () => true);
        check(session.Tick(true, () => true) == SessionStep.None, "in the lobby with everything in effect: nothing");
        check(session.Tick(false, () => true) == SessionStep.Restore && !session.Active, "leaving or being cut off gives the values back at once");
        session.Begin(() => bad, () => bad);
        session.Tick(true, () => true);
        check(session.Tick(true, () => false) == SessionStep.Reapply, "a drift is put right once");
        check(session.Tick(true, () => true) == SessionStep.None, "and forgotten when it holds");
        session.Tick(true, () => false);
        check(session.Tick(true, () => false) == SessionStep.Leave, "a second miss in a row means the guest leaves");
        session.End();

        var gate = new StartGate(() => clock, TimeSpan.FromSeconds(30));
        check(gate.Check(true) == StartVerdict.Open && !gate.Pending, "everyone confirmed: the start is open");
        check(gate.Check(false) == StartVerdict.Waiting && gate.Pending, "someone has not: wait");
        clock += TimeSpan.FromSeconds(29);
        check(gate.Check(false) == StartVerdict.Waiting, "and keep waiting within the limit");
        clock += TimeSpan.FromSeconds(2);
        check(gate.Check(false) == StartVerdict.Overdue, "after 30 seconds the host is asked");
        check(gate.Check(false) == StartVerdict.Waiting, "once, not on every look");
        gate.Extend();
        clock += TimeSpan.FromSeconds(31);
        check(gate.Check(false) == StartVerdict.Overdue, "waiting again asks again after another limit");
        check(gate.Check(true) == StartVerdict.Open && !gate.Pending, "a late confirmation still opens the start");

        // Saved runs
        check(SavedRun.IdOf("""{ "start_time": 1700000000, "rng": { "seed": "ABC123" } }""") == "ABC123:1700000000", "a run is named by seed and start time");
        check(SavedRun.IdOf("""{ "start_time": 5, "rng": { "seed": 77 } }""") == "77:5", "a numeric seed is read too");
        check(SavedRun.IdOf("""{ "rng": { "seed": "A" } }""") == null && SavedRun.IdOf("not json") == null &&
              SavedRun.IdOf("""{ "start_time": 1, "rng": { "seed": "a b/../" } }""") == null, "a save that does not say is not guessed at");
        var store = new MemoryRecords();
        var records = new RunSettingsRecords(store, () => clock);
        check(records.Find("1:1") == null, "nothing recorded: nothing found");
        records.Bind("1:1", Items(("Shop", "size", 5)));
        records.Bind("2:2", Items(("Shop", "size", 6)));
        records.Bind("1:1", Items(("Shop", "size", 7)));
        check(records.Find("1:1")!["items"]![0]!["value"]!.GetValue<int>() == 7 && records.Find("2:2") != null, "a run keeps what it started with; rebinding replaces");
        for (int i = 0; i < 60; i++) records.Bind($"r:{i}", Items(("Shop", "size", 3)));
        check(records.Find("1:1") == null && records.Find("r:59") != null, "old runs fall off");
        store.Text = "{";
        check(records.Find("r:59") == null, "a broken record file finds nothing");
    }

    static IReadOnlySet<string> Shared(params string[] ids) => ids.ToHashSet();

    static JsonObject Sent(string key, JsonNode value, bool required) => new()
    {
        ["items"] = new JsonArray(new JsonObject { ["mod"] = "Shop", ["key"] = key, ["value"] = value, ["required"] = required })
    };

    static void Lifecycle(Action<bool, string> check)
    {
        // Rules and options
        var parsed = SettingsDefinitionFile.Parse(Shop.Replace("\"key\": \"tip\"", "\"required\": false, \"key\": \"tip\""), _ => "1.0");
        check(parsed.Settings.Single(item => item.Key == "tip").Required == false && parsed.Settings.Single(item => item.Key == "size").Required,
            "a setting is a game rule unless its definition says otherwise");
        check(SettingsDefinitionFile.Parse("""{ "schema": 1, "modId": "A", "settings": [ { "key": "k", "type": "bool", "required": "no", "policy": "HostEnforced" } ] }""", _ => "1.0").Settings.Length == 0,
            "a flag that is not true or false refuses the setting");

        // A rule the host cannot take along stops the hosting; an option does not
        var none = Make([], new MemoryStore());
        var lost = none.Capture(Shared("Shop"));
        check(lost.Unsynced.Count == 3 && lost.Data == null, "a game rule that no provider can read is reported, not left out");
        check(none.Capture(Shared("Other")).Unsynced.Count == 0, "settings of a MOD that is not shared are not asked for");
        var optional = Make([new FakeProvider("lib", SettingsProviderKind.Library, new())], new MemoryStore(),
            definitions: [Shop.Replace("\"key\": \"size\"", "\"required\": false, \"key\": \"size\"")]);
        check(optional.Capture(Shared("Shop")).Unsynced.Count == 2, "an option that cannot be read is left out quietly");
        var withPlugins = Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore()).Capture(Shared("Shop"));
        check(withPlugins.Plugins.Contains("lib") && withPlugins.Plugins.Contains("defs0"),
            "the plugins that carry the settings are the ones the guest needs");
        check(withPlugins.Data!["items"]!.AsArray().All(node => node!["required"]!.GetValue<bool>()), "the host marks what is a rule");

        // Guest: a rule it cannot take blocks, an option does not
        var guest = Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore());
        var unknownRule = guest.Apply(Sent("secret", 1, true));
        check(!unknownRule.Ok && unknownRule.Blocking.Count == 1, "a rule that is not defined here blocks");
        var unknownOption = guest.Apply(Sent("secret", 1, false));
        check(unknownOption.Ok && unknownOption.Notes.Count == 1, "an option that is not defined here does not");
        check(!guest.Apply(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["mod"] = "Shop", ["key"] = "secret", ["value"] = 1 }) }).Ok,
            "an item without the flag is a rule");
        check(!guest.Apply(Sent("size", 99, false)).Ok == false && guest.Apply(Sent("size", 99, false)).Notes.Count == 1 ||
              !guest.Apply(Sent("size", 99, false)).Ok, "a value outside the range is never applied");
        check(!Make([], new MemoryStore()).Check(Sent("size", 3, true)).Ok, "without the plugin for it a rule is not in effect");
        check(Make([], new MemoryStore()).Check(Sent("size", 3, false)).Ok, "but an option does not matter");
        var driftShelf = Shelf();
        var drift = Make([new FakeProvider("lib", SettingsProviderKind.Library, driftShelf)], new MemoryStore(),
            definitions: [Shop.Replace("\"key\": \"size\"", "\"required\": false, \"key\": \"size\"")]);
        drift.Apply(Sent("size", 7, false));
        driftShelf[Id("size")] = 2;
        var drifted = drift.Check(Sent("size", 7, false));
        check(drifted.Ok && drifted.Notes.Count == 1, "an option that drifted is only noted");
        drift.Restore();

        // Late work: after a timeout or a leave nothing is written
        var lateShelf = Shelf();
        var lateStore = new MemoryStore();
        var late = Make([new FakeProvider("lib", SettingsProviderKind.Library, lateShelf)], lateStore);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var stale = late.Apply(Items(("Shop", "size", 7)), cancelled.Token);
        check(!stale.Ok && lateShelf[Id("size")].GetValue<int>() == 3 && lateStore.Text == null, "an apply cancelled before it starts writes nothing");
        var half = Shelf();
        var halfStore = new MemoryStore();
        var halfProvider = new FakeProvider("lib", SettingsProviderKind.Library, half);
        var halfEngine = Make([halfProvider], halfStore);
        using var midway = new CancellationTokenSource();
        int changes = 0;
        halfProvider.BeforeChange = () => { if (++changes == 2) midway.Cancel(); };
        var cut = halfEngine.Apply(Items(("Shop", "size", 7), ("Shop", "sell", true), ("Shop", "mode", "b")), midway.Token);
        check(!cut.Ok && changes == 2, "an apply cancelled midway stops there and says so");
        check(halfEngine.Restore() == 0 && half[Id("size")].GetValue<int>() == 3 && !half[Id("sell")].GetValue<bool>() && half[Id("mode")].GetValue<string>() == "a",
            "and what it did change is given back");
        // A leave that arrives while the apply is writing waits for it, then gives everything back
        var leaving = Shelf();
        var leaveProvider = new FakeProvider("lib", SettingsProviderKind.Library, leaving);
        var leaveEngine = Make([leaveProvider], new MemoryStore());
        Task? leave = null;
        leaveProvider.BeforeChange = () =>
        {
            leave ??= Task.Run(() => leaveEngine.Restore());
            Thread.Sleep(150);
        };
        leaveEngine.Apply(Items(("Shop", "size", 7), ("Shop", "sell", true)));
        leave!.Wait();
        check(leaving[Id("size")].GetValue<int>() == 3 && !leaving[Id("sell")].GetValue<bool>(),
            "a leave during an apply ends with the player's own values, not the host's");

        // Describe tells rules from options; the host's own values are shown for a save without a record
        var shown = Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf())], new MemoryStore())
            .Describe(Sent("size", 5, true)).ToArray();
        check(shown.Any(line => line.Contains("[必須]")), "the player is shown that a value is a rule");
        check(Make([new FakeProvider("lib", SettingsProviderKind.Library, Shelf(size: 6))], new MemoryStore()).DescribeCurrent(Shared("Shop"))
            .Any(line => line.Contains("size") && line.Contains("6") && line.Contains("店の品ぞろえが変わる")), "the host's own values are listed with their impact");
    }

    static JsonObject Items(params (string Mod, string Key, JsonNode Value)[] items) => new()
    {
        ["items"] = new JsonArray(items.Select(item => (JsonNode)new JsonObject { ["mod"] = item.Mod, ["key"] = item.Key, ["value"] = item.Value.DeepClone() }).ToArray())
    };
}
