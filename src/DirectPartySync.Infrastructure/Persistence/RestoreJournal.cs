using System.Text.Json;
using System.Text.Json.Nodes;

namespace DirectPartySync.Infrastructure;

// Persistent journal for applying a party's MOD set and undoing it, also after the process died half way.
// Nothing here may reference the game: tools/dps-restore and the crash tests compile these files too.
internal sealed partial class Journal
{
    public const string Pointer = "active-backup.txt", Prefix = "backup-", Incoming = "transfer-";
    private const string PlanFile = "plan.json", StateFile = "state.json", LockFile = "journal.lock";

    /// <summary>Test hook, never set in the shipped MOD: called at every place where a crash has to be survived.</summary>
    internal static Action<string>? Stop;
    internal static readonly string[] Points =
    [
        "temp-written", "plan-written", "applying", "apply-before-step", "apply-after-step", "apply-before-pointer",
        "apply-after-pointer", "committed", "restoring", "restore-after-sweep", "restore-before-step",
        "restore-after-step", "restore-before-pointer", "restore-after-pointer", "restored"
    ];
    private static void Point(string name) => Stop?.Invoke(name);

    public string Folder { get; }
    public JournalPlan Plan { get; }
    public JournalStatus Status { get; private set; }

    private Journal(string folder, JournalPlan plan, JournalStatus status) => (Folder, Plan, Status) = (folder, plan, status);

    // ---- storage ----

    /// <summary>Folders that hold MOD files received before, which double as the download cache: a restore moves a
    /// party's files back to the folder they were received in, and replacing a party moves them to its backup.</summary>
    public static string[] Received(string work) => !Directory.Exists(work) ? [] :
        [.. Directory.GetDirectories(work, Prefix + "*"), .. Directory.GetDirectories(work, Incoming + "*")];

    public static string? Active(string work)
    {
        string pointer = Path.Combine(work, Pointer);
        if (!System.IO.File.Exists(pointer)) return null;
        string name = System.IO.File.ReadAllText(pointer);
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) || Path.GetFileName(name) != name)
            throw new InvalidDataException(T("backup.error.ref"));
        return name;
    }

    /// <summary>Null for a backup made before journals existed (it has no plan.json). An unreadable journal throws
    /// and is left where it is.</summary>
    public static Journal? Load(string folder)
    {
        string plan = Path.Combine(folder, PlanFile);
        if (!System.IO.File.Exists(plan)) return null;
        try
        {
            var read = JsonSerializer.Deserialize<JournalPlan>(System.IO.File.ReadAllText(plan))!;
            string state = Path.Combine(folder, StateFile);
            var status = System.IO.File.Exists(state)
                ? JsonSerializer.Deserialize<JournalStatus>(System.IO.File.ReadAllText(state))!
                : new JournalStatus(JournalState.Prepared, Resolution.Keep);
            var journal = new Journal(folder, read, status);
            journal.CheckPaths();
            return journal;
        }
        catch (Exception error) when (error is JsonException or NullReferenceException or ArgumentException)
        { throw new InvalidDataException(T("journal.error.unreadable", folder), error); }
    }

    public static Journal Create(string folder, string owned, string[] roots, IEnumerable<Step> steps)
    {
        Directory.CreateDirectory(folder);
        var plan = new JournalPlan(Path.GetFileName(folder), Active(Path.GetDirectoryName(folder)!), owned, roots, steps.ToArray());
        var journal = new Journal(folder, plan, new JournalStatus(JournalState.Prepared, Resolution.Keep));
        journal.CheckPaths();
        journal.Set(JournalState.Prepared);
        WriteAtomic(Path.Combine(folder, PlanFile), JsonSerializer.Serialize(plan));
        Point("plan-written");
        return journal;
    }

    /// <summary>Journals in the work folder that stopped half way through applying or restoring.</summary>
    public static IEnumerable<Journal> Interrupted(string work)
    {
        if (!Directory.Exists(work)) yield break;
        foreach (string folder in Directory.GetDirectories(work, Prefix + "*"))
        {
            Journal? journal;
            try { journal = Load(folder); }
            catch (InvalidDataException) { continue; }   // stays on disk; the tool lists it
            if (journal?.Status.State is JournalState.Prepared or JournalState.Applying or JournalState.Restoring)
                yield return journal;
        }
    }

    private void Set(JournalState state, Resolution? resolution = null)
    {
        Status = new JournalStatus(state, resolution ?? Status.Resolution);
        WriteAtomic(Path.Combine(Folder, StateFile), JsonSerializer.Serialize(Status));
    }

    internal static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            using var writer = new StreamWriter(stream);
            writer.Write(content);
            writer.Flush();
            stream.Flush(true);
        }
        Point("temp-written");
        System.IO.File.Move(temp, path, true);
    }

    // plan.json is read back from disk by the tool: nothing outside the recorded folders, and no links.
    private void CheckPaths()
    {
        var roots = Plan.Roots.Select(root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))).ToArray();
        foreach (string? path in Plan.Steps.SelectMany(s => new[] { s.From, s.To, s.Target }).Append(Plan.Owned))
        {
            if (path == null) continue;
            string full = Path.GetFullPath(path);
            string? root = roots.FirstOrDefault(r => full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (root == null) throw new InvalidDataException(T("journal.error.outside", path));
            for (string? current = full; current != null && current.Length > root.Length; current = Path.GetDirectoryName(current))
                if ((System.IO.File.Exists(current) || Directory.Exists(current)) &&
                    (System.IO.File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(T("journal.error.link", current));
        }
    }

    // ---- apply ----

    public void Apply(IModListStore mods)
    {
        Set(JournalState.Applying);
        Point("applying");
        foreach (var step in Plan.Steps)
        {
            Point("apply-before-step");
            switch (step.Kind)
            {
                case "move":
                    if (System.IO.File.Exists(step.From) || !System.IO.File.Exists(step.To))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(step.To)!);
                        System.IO.File.Move(step.From!, step.To!);
                    }
                    break;
                case "json":
                case "file":
                    if (step.After != null) WriteAtomic(step.Target!, step.After);
                    break;
                case "modlist":
                    mods.Write((JsonArray)JsonNode.Parse(step.After!)!);
                    break;
                default: throw new InvalidDataException(T("journal.error.unknownStep", step.Kind));
            }
            Point("apply-after-step");
        }
        Prune();                                  // folders of the previous party that are empty now
        Point("apply-before-pointer");
        WriteAtomic(Path.Combine(Path.GetDirectoryName(Folder)!, Pointer), Plan.Id);
        Point("apply-after-pointer");
        Set(JournalState.Committed);
        Point("committed");
    }

    // ---- restore ----

    /// <summary>What restoring would find changed by someone else. Changes nothing.</summary>
    public string? Previous => Plan.Previous;

    public string[] Conflicts(IModListStore mods) => Undo(mods, Resolution.Keep, dryRun: true);

    /// <summary>Undoes this journal, finished or not. Returns what was left as it is (Keep) or saved aside and
    /// replaced (Replace).</summary>
    public string[] Restore(IModListStore mods, Resolution resolution)
    {
        if (Status.State == JournalState.Restored) return [];
        Set(JournalState.Restoring, resolution);
        Point("restoring");
        var changed = Undo(mods, resolution, dryRun: false);
        string work = Path.GetDirectoryName(Folder)!;
        Point("restore-before-pointer");
        if (Active(work) == Plan.Id)
        {
            if (Plan.Previous == null) System.IO.File.Delete(Path.Combine(work, Pointer));
            else WriteAtomic(Path.Combine(work, Pointer), Plan.Previous);
        }
        Point("restore-after-pointer");
        Set(JournalState.Restored);
        Point("restored");
        return changed;
    }

    private string[] Undo(IModListStore mods, Resolution resolution, bool dryRun)
    {
        var changed = new List<string>();
        if (!dryRun)
        {
            Sweep();
            Point("restore-after-sweep");
        }
        for (int index = Plan.Steps.Length - 1; index >= 0; index--)
        {
            var step = Plan.Steps[index];
            if (!dryRun) Point("restore-before-step");
            switch (step.Kind)
            {
                case "move": UndoMove(index, resolution, dryRun, changed); break;
                case "json": UndoJson(step, resolution, dryRun, changed); break;
                case "file": UndoFile(step, dryRun, changed); break;
                case "modlist": if (!dryRun) UndoModList(step, mods); break;
                default: throw new InvalidDataException(T("journal.error.unknownStep", step.Kind));
            }
            if (!dryRun) Point("restore-after-step");
        }
        if (!dryRun) Prune();
        return changed.ToArray();
    }

    private static bool Has(string path, string hash) => System.IO.File.Exists(path) && Step.HashFile(path) == hash;

    // Files that appeared in the installed party folder after it was written (MOD settings and the like) are moved
    // aside, so that the folder can get its old content back.
    private void Sweep()
    {
        if (!Directory.Exists(Plan.Owned)) return;
        var known = Plan.Steps.SelectMany(s => new[] { s.From, s.To }).Where(p => p != null)
            .Select(p => Path.GetFullPath(p!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(Plan.Owned, "*", SearchOption.AllDirectories))
        {
            if (known.Contains(Path.GetFullPath(file))) continue;
            MoveAside(file, Path.Combine(Folder, "extra", Path.GetRelativePath(Plan.Owned, file)));
        }
    }

    private void UndoMove(int index, Resolution resolution, bool dryRun, List<string> changed)
    {
        var step = Plan.Steps[index];
        string from = step.From!, to = step.To!;
        if (Has(from, step.Hash!)) return;                 // never moved, or already back
        bool occupied = System.IO.File.Exists(from), held = System.IO.File.Exists(to);
        if (!occupied && held)
        {
            // Two steps can use one path (old and new party file): an earlier one may already have put its original back.
            var original = Plan.Steps.Take(index).FirstOrDefault(s => s.Kind == "move" &&
                string.Equals(s.From, to, StringComparison.OrdinalIgnoreCase));
            if (original != null && !System.IO.File.Exists(original.To) && Has(to, original.Hash!)) return;
            if (dryRun) return;
            Directory.CreateDirectory(Path.GetDirectoryName(from)!);
            System.IO.File.Move(to, from);
        }
        else if (occupied && held)
        {
            // In a preview the later steps are not undone yet: one of them may be what occupies the path.
            if (dryRun && Plan.Steps.Skip(index + 1).Any(s => s.Kind == "move" && !System.IO.File.Exists(s.From) &&
                string.Equals(s.To, from, StringComparison.OrdinalIgnoreCase))) return;
            changed.Add(from);
            if (dryRun || resolution == Resolution.Keep) return;
            SaveCopy(from);
            System.IO.File.Move(to, from, true);
        }
        else if (!step.Disposable)
        {
            changed.Add(from);
            if (!dryRun && resolution != Resolution.Keep)
                throw new FileNotFoundException(T("journal.error.missingAside", Folder), to);
        }
    }

    private void UndoJson(Step step, Resolution resolution, bool dryRun, List<string> changed)
    {
        string? current = Step.ReadText(step.Target!);
        if (current == step.Before) return;
        if (current == step.After) { if (!dryRun) Write(step.Target!, step.Before); return; }

        // Someone changed the file since: only the keys written here are compared.
        var now = Parse(current);
        var mine = Parse(step.After);
        var before = Parse(step.Before);
        bool edited = false, conflict = false;
        Visit(before, mine, now);
        if (conflict) changed.Add(step.Target!);
        if (dryRun || !edited) return;
        if (conflict && resolution == Resolution.Replace && current != null) SaveCopy(step.Target!);
        Write(step.Target!, step.Before == null && now.Count == 0 ? null : now.ToJsonString());

        void Visit(JsonObject old, JsonObject written, JsonObject present)
        {
            foreach (string key in old.Select(p => p.Key).Union(written.Select(p => p.Key)).ToArray())
            {
                JsonNode? a = old[key], b = written[key];
                if (JsonNode.DeepEquals(a, b) && old.ContainsKey(key) == written.ContainsKey(key)) continue;
                if (b is JsonObject inner && present[key] is JsonObject there && a is null or JsonObject)
                {
                    Visit(a as JsonObject ?? new JsonObject(), inner, there);
                    if (a is null && there.Count == 0) present.Remove(key);
                    continue;
                }
                bool had = old.ContainsKey(key), has = present.ContainsKey(key);
                if (has == had && JsonNode.DeepEquals(present[key], a)) continue;          // already back
                bool ours = has == written.ContainsKey(key) && JsonNode.DeepEquals(present[key], b);
                if (!ours) conflict = true;
                if (!ours && resolution == Resolution.Keep) continue;
                edited = true;
                if (had) present[key] = a?.DeepClone();
                else present.Remove(key);
            }
        }
    }

    private static JsonObject Parse(string? text) => text == null ? new JsonObject() : JsonNode.Parse(text) as JsonObject ??
        throw new InvalidDataException(T("journal.error.notObject"));

    private void UndoFile(Step step, bool dryRun, List<string> changed)
    {
        string? current = Step.ReadText(step.Target!);
        if (dryRun || current == step.Before) return;
        if (current != null && current != step.After)
        {
            SaveCopy(step.Target!);
            changed.Add(step.Target!);
        }
        Write(step.Target!, step.Before);
    }

    private static void UndoModList(Step step, IModListStore mods)
    {
        var current = mods.Read();
        var merged = ModListMerge.MergeModList((JsonArray)JsonNode.Parse(step.Before!)!, (JsonArray)JsonNode.Parse(step.After!)!, current);
        if (!JsonNode.DeepEquals(current, merged)) mods.Write(merged);
    }

    private static void Write(string path, string? content)
    {
        if (content == null) System.IO.File.Delete(path);
        else WriteAtomic(path, content);
    }

    private void SaveCopy(string path)
    {
        string target = Path.Combine(Folder, "conflict", $"{Guid.NewGuid():N}-{Path.GetFileName(path)}");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        System.IO.File.Copy(path, target);
    }

    private static void MoveAside(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (System.IO.File.Exists(to)) to += "." + Guid.NewGuid().ToString("N");
        System.IO.File.Move(from, to);
    }

    // Folders that restoring emptied (inside the installed party folder only).
    private void Prune()
    {
        if (!Directory.Exists(Plan.Owned)) return;
        foreach (string folder in Directory.GetDirectories(Plan.Owned, "*", SearchOption.AllDirectories)
                     .OrderByDescending(p => p.Length).Append(Plan.Owned))
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
    }
}
