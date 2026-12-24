using System.Diagnostics;
using System.Text.Json.Nodes;

// Journal tests on a made-up game folder in %TEMP%, including a real process kill at every stop point:
//   dotnet run --project tests/Recovery -- [path of dps-restore.dll]
if (args is ["child", var childRoot, var action, var at]) return Child(childRoot, action, int.Parse(at));

int failures = 0, killed = 0;
var covered = new HashSet<string>();
string temp = Path.Combine(Path.GetTempPath(), "dps-recovery-" + Guid.NewGuid().ToString("N"));

// ---- kills ----
int applyPoints = Count("apply"), restorePoints = Count("restore");
Console.WriteLine($"stop points hit: apply {applyPoints}, restore {restorePoints}");
for (int i = 0; i < applyPoints; i++)
{
    var env = Fresh();
    Kill(env, "apply", i);
    Run(env, "recover", -1);
    Finish(env, $"killed while applying at {i}");
}
for (int i = 0; i < restorePoints; i++)
{
    var env = Fresh();
    Run(env, "apply", -1);
    Kill(env, "restore", i);
    Run(env, "recover", -1);
    Finish(env, $"killed while restoring at {i}");
}
// killed again while recovering
foreach (int i in new[] { 4, applyPoints / 2, applyPoints - 3 })
{
    var probe = Fresh();
    Kill(probe, "apply", i);
    int recoveryPoints = Count("recover", probe);
    for (int j = 0; j < recoveryPoints; j++)
    {
        var env = Fresh();
        Kill(env, "apply", i);
        Kill(env, "recover", j);
        Run(env, "recover", -1);
        Finish(env, $"killed applying at {i}, then recovering at {j}");
    }
}
Check(Journal.Points.All(covered.Contains), "every stop point was killed at: missing " +
    string.Join(", ", Journal.Points.Where(p => !covered.Contains(p))));
Check(covered.All(Journal.Points.Contains), "every stop point is listed in Journal.Points");

// ---- what someone else changed ----
{
    var env = Fresh(); var original = Snapshot(env); Run(env, "apply", -1);
    var config = Json(env.Config); config["b"] = "user"; config["a"] = 99; Save(env.Config, config);
    File.WriteAllText(env.LocalDll, "user's new copy");
    var list = new SettingsFileStore(env.Settings).Read();
    list.Single(m => (string)m!["id"]! == "Untouched")!["is_enabled"] = false;
    list.Add(new JsonObject { ["id"] = "Later", ["is_enabled"] = true, ["source"] = "mods_directory" });
    new SettingsFileStore(env.Settings).Write(list);
    File.WriteAllText(Path.Combine(env.Party, "made-later.cfg"), "x");
    var journal = Active(env)!;
    var before = Snapshot(env);
    var found = journal.Conflicts(Store(env));
    Check(found.Length == 2 && Snapshot(env).SequenceEqual(before), $"preview reports 2 conflicts and changes nothing ({found.Length})");
    var kept = journal.Restore(Store(env), Resolution.Keep);
    Check(kept.Length == 2, $"restore reports what it kept ({kept.Length})");
    Check(File.ReadAllText(env.LocalDll) == "user's new copy", "the user's file is not overwritten");
    Check((int)Json(env.Config)["a"]! == 99 && (string)Json(env.Config)["b"]! == "user", "keys changed by the user are kept");
    var after = new SettingsFileStore(env.Settings).Read();
    Check(!(bool)after.Single(m => (string)m!["id"]! == "Untouched")!["is_enabled"]!, "a MOD the user switched stays switched");
    Check(after.Any(m => (string)m!["id"]! == "Later"), "a MOD installed later stays listed");
    Check(!File.Exists(Path.Combine(env.Party, "made-later.cfg")) &&
          Directory.GetFiles(journal.Folder, "made-later.cfg", SearchOption.AllDirectories).Length == 1, "a new file in the party folder is moved aside, not deleted");
}
{
    var env = Fresh(); var original = Snapshot(env); Run(env, "apply", -1);
    var config = Json(env.Config); config["a"] = 99; Save(env.Config, config);
    File.WriteAllText(env.LocalDll, "user's new copy");
    var journal = Active(env)!;
    journal.Restore(Store(env), Resolution.Replace);
    Check(Snapshot(env).SequenceEqual(original), "Replace puts everything back");
    var copies = Directory.GetFiles(Path.Combine(journal.Folder, "conflict")).Select(File.ReadAllText).ToArray();
    Check(copies.Contains("user's new copy") && copies.Any(c => c.Contains("99")), "and keeps a copy of what it replaced");
}
{
    var env = Fresh(); Run(env, "apply", -1);
    File.WriteAllText(env.SkinChoices, "{\"changed\":\"in game\"}");
    var journal = Active(env)!;
    journal.Restore(Store(env), Resolution.Keep);
    Check(File.ReadAllText(env.SkinChoices).Contains("mine") &&
          Directory.GetFiles(Path.Combine(journal.Folder, "conflict")).Any(f => File.ReadAllText(f).Contains("in game")),
          "a file expected to change is copied aside and put back");
}

// ---- records ----
{
    var env = Fresh();
    string legacy = Path.Combine(env.Work, "backup-legacy"); Directory.CreateDirectory(legacy);
    Check(Journal.Load(legacy) == null, "a backup without a journal is left to the old restore");
    string broken = Path.Combine(env.Work, "backup-broken"); Directory.CreateDirectory(broken);
    File.WriteAllText(Path.Combine(broken, "plan.json"), "{ not json");
    Check(Throws(() => Journal.Load(broken)) && File.Exists(Path.Combine(broken, "plan.json")), "an unreadable journal is reported and kept");
    Check(!Journal.Interrupted(env.Work).Any(), "and does not stop recovery of the others");
    Check(Throws(() => Journal.Create(Path.Combine(env.Work, "backup-outside"), env.Party, [env.Game],
          [Step.File(Path.Combine(env.Root, "elsewhere.txt"), "x")])), "paths outside the recorded folders are refused");
    using (Journal.Lock(env.Work))
        Check(Throws(() => Journal.Lock(env.Work)), "only one apply or restore at a time");
}

// ---- received files after leaving the party ----
{
    var env = Fresh(); Run(env, "apply", -1); Run(env, "restore", -1);
    var kept = Journal.Received(env.Work).SelectMany(f => Directory.GetFiles(f, "*", SearchOption.AllDirectories))
        .Select(File.ReadAllText).ToHashSet();
    Check(kept.Contains("new a") && kept.Contains("new b"), "files received before are found again after a restore");
}

// ---- the tool on its own ----
if (args is [var tool])
{
    var env = Fresh(); var original = Snapshot(env); Run(env, "apply", -1);
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true };
    foreach (string a in new[] { Path.GetFullPath(tool), "--game", env.Game, "restore" }) start.ArgumentList.Add(a);
    using var process = Process.Start(start)!;
    process.StandardOutput.ReadToEnd(); process.WaitForExit();
    Check(process.ExitCode == 0 && Snapshot(env).SequenceEqual(original), $"dps-restore restores without the game (exit {process.ExitCode})");
}
else Console.WriteLine("SKIP dps-restore (no path given)");

Directory.Delete(temp, true);
Console.WriteLine($"{killed} kills; {(failures == 0 ? "PASS" : $"{failures} FAILED")}");
return failures == 0 ? 0 : 1;

void Check(bool ok, string what)
{
    if (!ok) failures++;
    if (!ok || !what.StartsWith("killed")) Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
}

static bool Throws(Action action)
{
    try { action(); return false; }
    catch (Exception error) when (error is IOException or InvalidDataException) { return true; }
}

Env Fresh()
{
    var env = new Env(Path.Combine(temp, Guid.NewGuid().ToString("N")));
    env.Create();
    return env;
}

// After any interruption: nothing is left half done, and restoring gives the original files back.
void Finish(Env env, string what)
{
    var original = Snapshot(Fresh());
    bool halfDone = Journal.Interrupted(env.Work).Any();
    bool applied = Journal.Active(env.Work) != null;
    if (applied) Run(env, "restore", -1);
    Check(!halfDone && Journal.Active(env.Work) == null && Snapshot(env).SequenceEqual(original), what);
    Directory.Delete(env.Root, true);
}

void Kill(Env env, string action, int at)
{
    var (exit, output) = Spawn(env, action, at);
    if (exit == 0) { Check(false, $"{action} was not killed at {at}"); return; }
    killed++;
    covered.Add(output.Trim().Split('\n')[^1].Trim());
}

void Run(Env env, string action, int at)
{
    var (exit, output) = Spawn(env, action, at);
    if (exit != 0) Check(false, $"{action} failed: {output}");
}

(int, string) Spawn(Env env, string action, int at)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet")
        start.ArgumentList.Add(typeof(Env).Assembly.Location);
    foreach (string a in new[] { "child", env.Root, action, at.ToString() }) start.ArgumentList.Add(a);
    using var process = Process.Start(start)!;
    string output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output);
}

// How many stop points an action passes, by running it once on a copy.
int Count(string action, Env? env = null)
{
    env ??= Fresh();
    if (action == "restore") Run(env, "apply", -1);
    var (exit, output) = Spawn(env, action, -2);
    if (exit != 0) throw new InvalidOperationException(output);
    return int.Parse(output.Trim().Split('\n')[^1]);
}

static int Child(string root, string action, int at)
{
    var env = new Env(root);
    int hit = 0;
    Journal.Stop = name =>
    {
        if (hit++ != at) return;
        Console.WriteLine(name);
        Console.Out.Flush();
        Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite);
    };
    using var held = Journal.Lock(env.Work);
    if (action == "apply")
        Journal.Create(env.Backup, env.Party, [env.Game, env.User], env.Steps()).Apply(Store(env));
    else if (action == "restore")
        Active(env)!.Restore(Store(env), Resolution.Keep);
    else
        foreach (var journal in Journal.Interrupted(env.Work).ToArray())
            journal.Restore(Store(env), Resolution.Keep);
    if (at == -2) Console.WriteLine(hit);
    return 0;
}

static IModListStore Store(Env env) => new SettingsFileStore(env.Settings);
static Journal? Active(Env env) => Journal.Active(env.Work) is { } name ? Journal.Load(Path.Combine(env.Work, name)) : null;
static JsonObject Json(string path) => (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;
static void Save(string path, JsonNode node) => File.WriteAllText(path, node.ToJsonString());

// Every file the user would notice: all but the journal's own folders. Settings are compared as JSON.
static List<string> Snapshot(Env env) =>
    Directory.GetFiles(env.Root, "*", SearchOption.AllDirectories)
        .Where(f => !f.StartsWith(env.Work + Path.DirectorySeparatorChar) && !f.StartsWith(env.Staged) && !f.EndsWith(".tmp"))
        .Select(f => Path.GetRelativePath(env.Root, f) + "=" +
            (f.EndsWith("settings.save") ? JsonNode.Parse(File.ReadAllText(f))!.ToJsonString() : File.ReadAllText(f)))
        .Order(StringComparer.Ordinal).ToList();

/// <summary>A small game and user folder with one of each kind of change a sync makes.</summary>
sealed record Env(string Root)
{
    public string Game => Path.Combine(Root, "game");
    public string User => Path.Combine(Root, "user");
    public string Mods => Path.Combine(Game, "mods");
    public string Party => Path.Combine(Mods, "DirectPartySyncParty");
    public string Work => Path.Combine(Game, "DirectPartySyncData");
    public string Backup => Path.Combine(Work, "backup-test");
    public string Staged => Path.Combine(Work, Journal.Incoming + "test");
    public string Settings => Path.Combine(User, "settings.save");
    public string Config => Path.Combine(User, "config.json");
    public string Selection => Path.Combine(User, "selection.json");       // does not exist before
    public string SkinChoices => Path.Combine(User, "skins.json");
    public string LocalDll => Path.Combine(Mods, "Local", "Local.dll");

    private static void Put(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string List(params (string Id, bool On)[] mods) => new JsonArray(mods.Select(m => (JsonNode?)new JsonObject
        { ["id"] = m.Id, ["is_enabled"] = m.On, ["source"] = "mods_directory" }).ToArray()).ToJsonString();

    public void Create()
    {
        Put(LocalDll, "local dll");
        Put(Path.Combine(Party, "mod0000", "a.dll"), "old a");
        Put(Path.Combine(Party, "mod0000", "same.json"), "identical");
        Put(Path.Combine(Staged, "mod0000", "a.dll"), "new a");
        Put(Path.Combine(Staged, "mod0000", "same.json"), "identical");
        Put(Path.Combine(Staged, "mod0001", "b.pck"), "new b");
        Put(Settings, "{\"language\":\"jpn\",\"mod_settings\":{\"mods_enabled\":true,\"mod_list\":" +
            List(("Local", true), ("Untouched", true)) + "}}");
        Put(Config, "{\"a\":1,\"b\":\"keep\"}");
        Put(SkinChoices, "{\"mine\":1}");
    }

    public List<Step> Steps()
    {
        var steps = new List<Step> { Step.Move(LocalDll, Path.Combine(Backup, "local", "Local", "Local.dll")) };
        foreach (string file in Directory.GetFiles(Party, "*", SearchOption.AllDirectories))
            steps.Add(Step.Move(file, Path.Combine(Backup, "previous-party", Path.GetRelativePath(Party, file))));
        foreach (string file in Directory.GetFiles(Staged, "*", SearchOption.AllDirectories))
            steps.Add(Step.Move(file, Path.Combine(Party, Path.GetRelativePath(Staged, file)), disposable: true));
        var before = new SettingsFileStore(Settings).Read();
        steps.Add(Step.ModList(Settings, before, (JsonArray)JsonNode.Parse(
            List(("A", true), ("Local", false), ("Untouched", true)))!));
        steps.Add(Step.Json(Config, "{\"a\":2,\"b\":\"keep\"}"));
        steps.Add(Step.Json(Selection, "{\"Overrides\":{\"A\":true}}"));
        steps.Add(Step.File(SkinChoices, "{\"hosts\":1}"));
        return steps;
    }
}
