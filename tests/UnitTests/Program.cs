// Rules that decide what is shared, what a join needs and what a restore puts back.
//   dotnet run --project tests/UnitTests
using System.Text.Json;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

int failed = 0;
void Check(bool passed, string what)
{
    Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
    if (!passed) failed++;
}
static bool Throws<T>(Action action) where T : Exception
{
    try { action(); return false; }
    catch (T) { return true; }
}

string hash = new('A', 64);
Entry Mod(string id, bool gameplay = false, bool optional = false, params string[] needs) =>
    new(id, "1", true, AffectsGameplay: gameplay, Folder: id, Optional: optional,
        Dependencies: needs.Select(need => new Dependency(need, null)).ToArray());
Plan Make(Entry[] mods, params Payload[] files) => new("build", mods, files);
Plan Read(Plan plan, string? build = "build") =>
    PlanRules.ReadPlan(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(plan)), build);

// Plan and file names
foreach (string name in new[] { "a.dll", "m/../a.dll", "m/a.exe", "m/CON.json", "m/com1.txt", "m/a /b.dll", "m//a.dll", "m/a:b.dll" })
    Check(Throws<InvalidDataException>(() => PlanRules.CheckName(name)), $"file name refused: {name}");
PlanRules.CheckName("m/sub/a.dll");
var good = Make([Mod("a", gameplay: true)], new Payload("a/a.dll", 1, hash));
Check(Read(good).Mods.Single().Id == "a", "a valid plan is read back");
Check(Throws<InvalidDataException>(() => Read(good, "other")), "a plan for another game build is refused");
Check(Throws<InvalidDataException>(() => Read(Make([Mod("a"), Mod("A")]))), "duplicate MOD IDs are refused");
Check(Throws<InvalidDataException>(() => Read(Make([Mod(PlanRules.Name)]))), "a plan cannot contain DPS itself");
Check(Throws<InvalidDataException>(() => Read(Make([Mod("a")], new Payload("a/a.dll", 1, "no")))), "a bad hash is refused");

// Optional parts and what counts as already applied
var offered = Make([Mod("core", gameplay: true, needs: "lib"), Mod("lib", optional: true), Mod("look", optional: true)],
    new Payload("core/core.dll", 1, hash), new Payload("lib/lib.dll", 1, hash), new Payload("look/look.pck", 1, hash));
Check(PlanRules.OptionalFolders(offered).SetEquals(["look"]), "only a part nothing needs can be declined");
var declined = offered with { Mods = offered.Mods[..2], Files = offered.Files![..2] };
Check(PlanComparison.Difference(declined, offered) == null, "a declined optional part is not a difference");
Check(PlanComparison.Difference(offered with { Mods = offered.Mods[1..] }, offered) != null, "a missing required MOD is");
Check(JoinEligibility.Required(offered).SetEquals(["core", "lib"]), "required MODs include what gameplay MODs depend on");
var have = new HashSet<string> { "core/core.dll" };
Check(JoinEligibility.Kind(offered, offered.Mods[0], have, new HashSet<string>()) == JoinKind.Have, "all files here: have");
Check(JoinEligibility.Kind(offered, offered.Mods[1], have, new HashSet<string> { "lib" }) == JoinKind.Changed, "installed but different: changed");
Check(JoinEligibility.Kind(offered, offered.Mods[2], have, new HashSet<string>()) == JoinKind.New, "not installed: new");

// Share selection
ShareCandidate[] candidates = [new("game", ShareCategory.Gameplay, ["lib"], Required: true),
    new("lib", ShareCategory.Library, [], Required: false), new("tool", ShareCategory.Personal, [], Required: false)];
var states = ShareSelection.Resolve(candidates, new Dictionary<string, bool> { ["game"] = false });
Check(states["game"] == ShareState.Required && states["lib"] == ShareState.Dependency && states["tool"] == ShareState.Off,
    "a required MOD stays on and brings its dependency");
states = ShareSelection.Resolve(candidates, new Dictionary<string, bool> { ["game"] = false }, unlockRequired: true);
Check(HostSelection.Shared(states).Count == 0 && HostSelection.KeptToHost(candidates, states).SetEquals(["game"]),
    "an unlocked required MOD can be kept to the host");

// Restore
static JsonArray List(params (string Id, bool On)[] mods) => new(mods.Select(mod => (JsonNode)new JsonObject
    { ["id"] = mod.Id, ["source"] = "ModsDirectory", ["is_enabled"] = mod.On }).ToArray());
var merged = ModListMerge.MergeModList(List(("a", true), ("b", false)), List(("b", true), ("a", false), ("party", true)),
    List(("b", true), ("a", true), ("party", true), ("new", true)));
Check(JsonNode.DeepEquals(merged, List(("a", true), ("b", false), ("new", true))),
    "the old list comes back, keeping what the user switched or added since");
string? active = "1";
Check(RestoreUseCase.RestoreOriginal(() => active, () => active = active == "1" ? "2" : null) == 2, "every backup is undone");
Check(Throws<InvalidDataException>(() => RestoreUseCase.RestoreOriginal(() => "same", () => { })), "a cycle of backups stops");
var recovered = RecoveryUseCase.Recover([1, 2], id => id == 2 ? ["kept"] : []);
Check(recovered.Undone == 2 && recovered.Kept.SequenceEqual(["kept"]), "interrupted syncs are all undone");

// Startup that never reached the menu
string marker = Path.Combine(Path.GetTempPath(), "dps-unit-" + Guid.NewGuid().ToString("N"), "startup-pending.json");
try
{
    var startup = new StartupRecoveryUseCase(() => marker, File.WriteAllText);
    startup.Begin();
    Check(!startup.PreviousFailure && File.Exists(marker), "a first start leaves a marker");
    startup.Reached();
    Check(!File.Exists(marker), "reaching the menu removes it");
    File.WriteAllText(marker, JsonSerializer.Serialize(new { ProcessId = int.MaxValue, StartTimeUtc = DateTime.UtcNow, CreatedUtc = DateTime.UtcNow }));
    var next = new StartupRecoveryUseCase(() => marker, File.WriteAllText);
    next.Begin();
    Check(next.PreviousFailure, "a marker of a dead process means the last start failed");
}
finally { Directory.Delete(Path.GetDirectoryName(marker)!, true); }
var safe = StartupRecoveryUseCase.SafeMode([
    new ManagedMod(PlanRules.Name, "DPS", "ModsDirectory", "1", true, false, 0, "", []),
    new ManagedMod("other", "Other", "ModsDirectory", "1", true, true, 1, "", [])]);
Check(safe.Where(choice => choice.Enabled).Select(choice => choice.Id).SequenceEqual([PlanRules.Name]), "safe mode keeps DPS only");

// Plugins
var problems = new List<string>();
var registry = new ExtensionRegistry((what, _) => problems.Add(what));
var api = new ApiRange(PartySync.Version, PartySync.Version);
registry.Register(new Fake("a", api, new Feature(FeatureScope.RequiredWhenActive, true), new Feature(FeatureScope.Local, true)));
registry.Register(new Fake("a", api));
registry.Register(new Fake("old", new ApiRange(new(9, 0), new(9, 0))));
registry.Register(new Fake("broken", api) { Throws = true });
var optional = registry.Register(new Fake("b", api, new Feature(FeatureScope.PeerOptional, true)));
Check(problems.Count == 3 && registry.Capabilities<IFeature>().Length == 3,
    "a duplicate, a wrong API version and a failing plugin are left out, the rest stay");
var announced = FeatureEvaluator.Evaluate(registry, new Host(), (what, _) => problems.Add(what));
Check(announced.Select(item => (item.Plugin, item.Required)).SequenceEqual([("a", true), ("b", false)]),
    "required while active, optional stays optional, local is not announced");
registry.Busy = true;
Check(Throws<InvalidOperationException>(optional.Dispose), "no plugin is removed while applying");
registry.Busy = false;
optional.Dispose();
registry.Closed = true;
registry.Register(new Fake("late", api));
Check(registry.Capabilities<IFeature>().Length == 2 && problems.Count == 4, "removal works; nothing registers after closing");

// What plugins add to sharing
Check(Enum.GetNames<ModCategory>().SequenceEqual(Enum.GetNames<ShareCategory>()), "the public categories are the core's");
var others = new ExtensionRegistry((what, _) => problems.Add(what));
others.Register(new Extra("c", api, new Knows("x", ModCategory.Voice), new PreservedFiles(["local/own.json"])));
var sharing = new PluginSync(others, _ => null, () => ".", (what, _) => problems.Add(what));
ModFacts Facts(string id) => new(id, ".", false, []);
Check(sharing.Category(Facts("x")) == ModCategory.Voice && sharing.Category(Facts("y")) == null,
    "a classifier answers for what it knows and leaves the rest");
var kept = Make([Mod("skins")]) with { Extensions = new() { ["p"] = new PlanExtension(1, new JsonObject(), ["skins/choice.json"]) } };
Check(sharing.Preserved(kept).Order().SequenceEqual(["local/own.json", "skins/choice.json"]),
    "settings are kept for what is declared here and what the host declared");
foreach (string bad in new[] { "other/choice.json", "skins/../choice.json", "skins/choice.txt", "choice.json", "skins/sub/choice.json",
    "C:/choice.json", "skins/CON.json" })
    Check(Throws<InvalidDataException>(() => sharing.Preserved(Make([Mod("skins")]) with
    { Extensions = new() { ["p"] = new PlanExtension(1, new JsonObject(), [bad]) } })), $"a host cannot have this kept: {bad}");

var second = TimeSpan.FromSeconds(1);
var brief = TimeSpan.FromMilliseconds(50);
int changed = 0;
var run = await PluginRunner.Run(scope => { scope.Commit(() => changed++); return ValueTask.CompletedTask; }, second, brief, default);
Check(run.Outcome == RunOutcome.Completed && changed == 1, "an operation commits its change");
run = await PluginRunner.Run(_ => throw new IOException("no"), second, brief, default);
Check(run is { Outcome: RunOutcome.Ended, Error: IOException }, "a failure is caught and can be rolled back");
var release = new TaskCompletionSource();
Exception? late = null;
run = await PluginRunner.Run(async scope =>
{
    await release.Task; // ignores the token
    try { scope.Commit(() => changed++); }
    catch (OperationRevokedException error) { late = error; }
}, brief, brief, default);
Check(run.Outcome == RunOutcome.Stuck, "work that does not end is reported as stuck, not rolled back");
release.SetResult();
for (int i = 0; i < 100 && late == null; i++) await Task.Delay(10);
Check(late != null && changed == 1, "a change after the time limit is refused");
using var cancelled = new CancellationTokenSource(brief);
run = await PluginRunner.Run(async scope => await Task.Delay(second * 10, scope.Token), second * 5, second, cancelled.Token);
Check(run is { Outcome: RunOutcome.Ended, Error: OperationCanceledException }, "cancelling ends the operation");

// A plugin's part of a sync.
var sync = new ExtensionRegistry((what, _) => problems.Add(what));
var contributor = new Contributor();
sync.Register(contributor);
var mods = new Dictionary<IPartyPlugin, (string, string)> { [contributor] = ("plugin.mod", "1") };
var userData = Path.Combine(Path.GetTempPath(), "dps-unit-" + Guid.NewGuid().ToString("N"));
var pluginSync = new PluginSync(sync, plugin => mods[plugin], () => userData, (what, _) => problems.Add(what));
Check(pluginSync.Needed([new("a", "1")]).SequenceEqual(["needed", "plugin.mod"]), "what a plugin needs and the plugin are shared");
var (planFeatures, extensions) = pluginSync.Capture([new("a", "1")]);
Check(planFeatures.Single() is { Plugin: "c", Mod: "plugin.mod", Required: true } && extensions.ContainsKey("c"),
    "an active feature and its data go into the plan");
var carrying = Make([Mod("a"), Mod("plugin.mod")]) with { Revision = PlanRules.Revision, Features = planFeatures, Extensions = extensions };
Check(Read(carrying).Extensions!["c"].Schema == 1, "extension data is read back");
Check(JoinEligibility.Required(carrying).Contains("plugin.mod"), "the plugin of a required feature is required");
Check(Throws<InvalidDataException>(() => Read(carrying with { Features = [] })), "data without its feature is refused");
Check(pluginSync.Apply(carrying, ApplyPhase.BeforeRestart, new HashSet<string>()) is { Steps.Length: 1, Plugins: ["c"] },
    "a plugin of the host's version applies before the restart");
var other = carrying with { Mods = [Mod("a"), Mod("plugin.mod") with { Version = "2" }] };
Check(pluginSync.Apply(other, ApplyPhase.BeforeRestart, new HashSet<string>()).Plugins.Length == 0, "another version waits");
Check(pluginSync.Apply(other, ApplyPhase.AfterRestart, new HashSet<string>()).Plugins.Length == 1, "and applies after it");
Check(pluginSync.Apply(other, ApplyPhase.AfterRestart, new HashSet<string> { "c" }).Plugins.Length == 0, "only once");
var pluginFiles = new PluginFiles(userData, ["own.json"], []);
Check(Throws<InvalidDataException>(() => pluginFiles.ReadText(new(FileRoot.ModSettings, "other.json"))),
    "an undeclared file is refused");
Check(Throws<InvalidDataException>(() => new PluginFiles(userData, ["../own.json"], []).ReadText(new(FileRoot.ModSettings, "../own.json"))),
    "a declared path cannot leave the folder");
var old = Read(Make([Mod("a")]) with { Compatibility = new("CrossVersionCompat", "1", new(), new()) });
Check(old.Compatibility == null && old.Extensions!.ContainsKey("dps.cvc"), "a plan of revision 2 is read as the plugin's data");

// Sessions: the rule of the skin sharing (the newest change wins, the host's choices are the start) written with the
// public API only, two players in one lobby.
var room = new Lobby { Owner = 1 };
var idle = new SessionHub(room.As(1), new ExtensionRegistry((_, _) => { }), () => null, (what, _) => problems.Add(what));
idle.Tick();
Check(room.Data.Count == 0, "without a participant the lobby is not touched");
(SessionHub Hub, Picks Player) Join(ulong id, IReadOnlyList<SharedMod>? shares, params (string Group, string Option)[] own)
{
    var plugins = new ExtensionRegistry((what, _) => problems.Add(what));
    var player = new Picks(own);
    plugins.Register(player);
    return (new SessionHub(room.As(id), plugins, () => shares, (what, _) => problems.Add(what)), player);
}
var guest = Join(2, null, ("silent", "guest-skin"));
guest.Hub.Tick();
Check(guest.Player.Session == null, "a guest waits for the host's side");
var hosting = Join(1, [new("skin.mod", "1")], ("silent", "host-skin"));
void Round()
{
    for (int i = 0; i < 2; i++) { hosting.Hub.Tick(); guest.Hub.Tick(); }
}
Round();
Check(guest.Player.Shown["silent"] == "host-skin" && guest.Player.Session!.SharedMods!.Single().Id == "skin.mod",
    "the guest starts from the host's choices and knows what is shared");
guest.Player.Pick("silent", "guest-pick");
Round();
Check(hosting.Player.Shown["silent"] == "guest-pick" && guest.Player.Shown["silent"] == "guest-pick", "the newest change wins");
hosting.Player.Pick("defect", new string('x', 20_000));
Round();
Check(guest.Player.Shown["defect"].Length == 20_000, "a value larger than one Steam entry arrives whole");
string head = room.Data.Keys.Single(key => key.Member == 1 && key.Key.EndsWith(".picks.1")).Key;
room.Data[(1, head + ".1")] = "torn";
Check(!guest.Player.Session!.State.TryGet(guest.Player.Session.Peers[0], Picks.Changes, out _), "a torn value is not read");
Check(Throws<InvalidDataException>(() => hosting.Player.Pick("ironclad", new string('x', 70_000))),
    "a value over the channel's limit is not sent");
var was = guest.Player.Session!;
room.Gone.Add(2);
guest.Hub.Tick();
Check(was.Ended.IsCancellationRequested && guest.Player.Shown.Count == 0, "leaving ends the session and puts things back");
Check(Throws<OperationCanceledException>(() => was.State.Publish(Picks.Changes, new())), "nothing is published after it");

SettingsTests.Run(Check);
RegistryTests.Run(Check);

// A sync that takes longer than the join it began in (another MOD limits joining to 30 seconds)
{
    using var join = new CancellationTokenSource();
    var longSync = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var wait = DirectPartySync.Application.JoinWait.EndsBefore(longSync.Task, join.Token);
    Check(!wait.IsCompleted, "join: waits while the sync runs");
    join.Cancel();
    Check(!await wait && !longSync.Task.IsCompleted, "join: its time limit lets go of the sync without ending it");
    longSync.SetResult(true);
    Check(await longSync.Task && await DirectPartySync.Application.JoinWait.EndsBefore(longSync.Task, join.Token), "join: a finished sync counts as finished");
    var broken = Task.FromException<bool>(new IOException("no"));
    Check(await DirectPartySync.Application.JoinWait.EndsBefore(broken, CancellationToken.None), "join: a failed sync is over too; its error is left to the caller");
    _ = broken.Exception;
}

// Protocol compatibility and the update notice
Check(DirectPartySync.Domain.ProtocolCompatibility.Check(3, 3) == DirectPartySync.Domain.ProtocolMatch.Same, "same protocol: compatible");
Check(DirectPartySync.Domain.ProtocolCompatibility.Check(2, 3) == DirectPartySync.Domain.ProtocolMatch.LocalOlder, "older protocol: this side updates");
Check(DirectPartySync.Domain.ProtocolCompatibility.Check(3, 2) == DirectPartySync.Domain.ProtocolMatch.LocalNewer, "newer protocol: the host updates");
Check(DirectPartySync.Domain.ProtocolCompatibility.WhoUpdates(DirectPartySync.Domain.ProtocolMatch.LocalOlder).Key == "update.who.local" && DirectPartySync.Domain.ProtocolCompatibility.WhoUpdates(DirectPartySync.Domain.ProtocolMatch.LocalNewer).Key == "update.who.host", "who updates: the older side is named (this side)");
Check(DirectPartySync.Application.UpdateCheck.IsNewer("v0.3.16", "0.3.15"), "update: a higher version is newer");
Check(!DirectPartySync.Application.UpdateCheck.IsNewer("v0.3.15", "0.3.15"), "update: the same version is not newer");
Check(!DirectPartySync.Application.UpdateCheck.IsNewer("0.3.9", "0.3.15"), "update: versions compare as numbers, not text");
Check(!DirectPartySync.Application.UpdateCheck.IsNewer("latest", "0.3.15"), "update: an unreadable tag is ignored");
Check(DirectPartySync.Application.UpdateCheck.IsNewer("1.0.0-beta1", "0.3.15"), "update: a suffix after the number is dropped");
Check(await new DirectPartySync.Application.UpdateCheck(new Releases(null), "0.3.15").Newer(CancellationToken.None) == null, "update: nothing found, nothing offered");
Check(await new DirectPartySync.Application.UpdateCheck(new Releases(new("v0.4.0", "https://example/page", "")), "0.3.15").Newer(CancellationToken.None) is { Version: "v0.4.0" }, "update: a newer release is offered");
Check(await new DirectPartySync.Application.UpdateCheck(new Releases(new("v0.3.15", "https://example/page", "")), "0.3.15").Newer(CancellationToken.None) == null, "update: the same release is not offered");
Check(await new DirectPartySync.Application.UpdateCheck(new BrokenReleases(), "0.3.15").Newer(CancellationToken.None) == null, "update: a failing check never throws");

Check(DirectPartySync.Application.UpdateSource.Parse(null) == DirectPartySync.Application.UpdateSource.Default, "update source: no file gives the default");
Check(DirectPartySync.Application.UpdateSource.Parse("{ broken").Enabled, "update source: a broken file gives the default (on)");
Check(!DirectPartySync.Application.UpdateSource.Parse("{\"enabled\": false}").Enabled, "update source: enabled false turns the check off");
Check(DirectPartySync.Application.UpdateSource.Parse("{\"repository\": \"someone/Other-Repo.1\"}").ApiUrl == "https://api.github.com/repos/someone/Other-Repo.1/releases/latest", "update source: a repository name is taken");
Check(DirectPartySync.Application.UpdateSource.Parse("{\"repository\": \"https://evil.example/x\"}").Repository == DirectPartySync.Application.UpdateSource.DefaultRepository, "update source: a URL is refused, the host stays github.com");
Check(DirectPartySync.Application.UpdateSource.Parse("{\"repository\": \"a/b/../c\"}").Repository == DirectPartySync.Application.UpdateSource.DefaultRepository, "update source: a path is refused");
Check(DirectPartySync.Application.UpdateSource.Parse("[1]").Enabled, "update source: a non-object file gives the default");

Console.WriteLine(failed == 0 ? "PASS" : $"FAIL: {failed}");
return failed == 0 ? 0 : 1;

sealed class Fake(string id, ApiRange api, params IFeature[] features) : IPartyPlugin
{
    public bool Throws;
    public PluginDescriptor Descriptor { get; } = new(id, "1", api, []);
    public void Configure(IPluginBuilder builder)
    {
        if (Throws) throw new InvalidOperationException();
        foreach (var feature in features) builder.Add(feature);
    }
    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
}

sealed class Feature(FeatureScope scope, bool active) : IFeature
{
    public FeatureDescriptor Descriptor { get; } = new("f", new(1, 0), scope);
    public FeatureActivation Evaluate(IHostContext host) => new(active);
}

sealed class Host : IHostContext
{
    public IReadOnlyList<SharedMod> SharedMods => [];
}

sealed class Contributor : IPartyPlugin, IFeature, ISnapshotContributor, IDependencyContributor
{
    public PluginDescriptor Descriptor { get; } = new("c", "1", new(DirectPartySync.Contracts.PartySync.Version,
        DirectPartySync.Contracts.PartySync.Version), []);
    FeatureDescriptor IFeature.Descriptor { get; } = new("f", new(1, 0), FeatureScope.RequiredWhenActive);
    public void Configure(IPluginBuilder builder)
    {
        builder.Add<IFeature>(this);
        builder.Add<ISnapshotContributor>(this);
        builder.Add<IDependencyContributor>(this);
        builder.Add(new SettingsFiles(["own.json"]));
    }
    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
    public FeatureActivation Evaluate(IHostContext host) => new(true);
    public IEnumerable<string> Needs(IReadOnlyList<SharedMod> shared) => ["needed"];
    public ExtensionData? Capture(IHostContext host) => new(1, new() { ["value"] = 1 });
    public ApplyOutcome Apply(ExtensionData data, ApplyPhase phase, IApplyScope scope)
    {
        var writes = scope.Files.Begin("own");
        writes.WriteJson(new(FileRoot.ModSettings, "own.json"), data.Data.ToJsonString());
        scope.Commit(writes.Commit);
        return ApplyOutcome.Done;
    }
    public IReadOnlyList<string> Verify(ExtensionData data) => [];
}

sealed class Lobby
{
    public ulong Owner;
    public readonly Dictionary<(ulong Member, string Key), string> Data = [];
    public readonly HashSet<ulong> Gone = [];
    private readonly List<ulong> members = [];

    public ILobbyData As(ulong id) => new View(this, id);

    private sealed class View(Lobby lobby, ulong id) : ILobbyData
    {
        public ulong Current
        {
            get
            {
                if (lobby.Gone.Contains(id)) return 0;
                if (!lobby.members.Contains(id)) lobby.members.Add(id);
                return 100;
            }
        }
        public ulong Self => id;
        public ulong Owner => lobby.Owner;
        public ulong[] Members => lobby.members.Order().ToArray();
        public string Name(ulong member) => member.ToString();
        public string Get(ulong member, string key) => lobby.Data.GetValueOrDefault((member, key), "");
        public void Set(string key, string value) => lobby.Data[(id, key)] = value;
    }
}

sealed record Picked(string Option, long Order);

// What a skin sharing plugin does, without the game: publish one's own changes, show the newest of everybody's.
sealed class Picks((string Group, string Option)[] own) : IPartyPlugin, ISessionParticipant
{
    public static readonly Channel<Dictionary<string, Picked>> Changes = new("picks", 1, 0, 64 * 1024);
    private readonly Dictionary<string, Picked> mine = [];
    private readonly Dictionary<ulong, Dictionary<string, Picked>> everybody = [];
    private long clock;
    public ISession? Session;
    public readonly Dictionary<string, string> Shown = [];

    public PluginDescriptor Descriptor { get; } = new("picks", "1", new(DirectPartySync.Contracts.PartySync.Version,
        DirectPartySync.Contracts.PartySync.Version), []);
    public void Configure(IPluginBuilder builder) => builder.Add<ISessionParticipant>(this);
    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;

    public void Joined(ISession session)
    {
        Session = session;
        session.Ended.Register(Shown.Clear);
        session.State.Subscribe(Changes, (peer, changes) =>
        {
            everybody[peer.NetId] = changes;
            clock = Math.Max(clock, changes.Values.Select(change => change.Order).DefaultIfEmpty().Max());
            foreach (var group in everybody.SelectMany(member => member.Value.Select(change => (member.Key, change)))
                         .GroupBy(row => row.change.Key))
                Shown[group.Key] = group.OrderByDescending(row => row.change.Value.Order).ThenByDescending(row => row.Key)
                    .First().change.Value.Option;
        });
        if (!session.Self.IsHost) return;
        foreach (var (group, option) in own) Pick(group, option);
    }

    public void Pick(string group, string option)
    {
        mine[group] = new Picked(option, ++clock);
        Session!.State.Publish(Changes, mine);
    }
}

sealed class Knows(string id, ModCategory category) : IModClassifier
{
    public ModCategory? Classify(ModFacts mod) => mod.Id == id ? category : null;
}

sealed class Extra(string id, ApiRange api, Knows knows, PreservedFiles keeps) : IPartyPlugin
{
    public PluginDescriptor Descriptor { get; } = new(id, "1", api, []);
    public void Configure(IPluginBuilder builder)
    {
        builder.Add<IModClassifier>(knows);
        builder.Add(keeps);
    }
    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
}

sealed class Releases(DirectPartySync.Application.ReleaseInfo? latest) : DirectPartySync.Application.IReleaseProvider
{
    public Task<DirectPartySync.Application.ReleaseInfo?> Latest(CancellationToken stop) => Task.FromResult(latest);
}

sealed class BrokenReleases : DirectPartySync.Application.IReleaseProvider
{
    public Task<DirectPartySync.Application.ReleaseInfo?> Latest(CancellationToken stop) => throw new HttpRequestException("offline");
}
