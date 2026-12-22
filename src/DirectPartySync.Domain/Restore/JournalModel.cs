using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace DirectPartySync.Domain;

/// <summary>Keep: what someone else changed stays as it is. Replace: it is put back, after a copy of the
/// current content is saved in the journal folder.</summary>
internal enum Resolution { Keep, Replace }

internal enum JournalState { Prepared, Applying, Committed, Restoring, Restored }

/// <summary>One change. Progress is never recorded: whether it happened is read from the disk, so doing or
/// undoing it any number of times gives the same result.</summary>
internal sealed record Step
{
    public required string Kind { get; init; }        // move, json, file, modlist
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Hash { get; init; }
    public bool Disposable { get; init; }             // a received file: losing it loses nothing of the user's
    public string? Target { get; init; }              // json, file: the file; modlist: settings.save
    public string? Before { get; init; }              // null: the file did not exist
    public string? After { get; init; }               // file: null means "whatever the session made of it"

    internal static string HashFile(string path)
    {
        using var stream = System.IO.File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static string? ReadText(string path) => System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;

    public static Step Move(string from, string to, bool disposable = false) =>
        new() { Kind = "move", From = from, To = to, Hash = HashFile(from), Disposable = disposable };
    /// <summary>A JSON file of which only the changed keys are compared and put back.</summary>
    public static Step Json(string file, string after) =>
        new() { Kind = "json", Target = file, Before = ReadText(file), After = after };
    /// <summary>A file that is expected to change during the session: the current content is kept, then the old one is put back.</summary>
    public static Step File(string file, string? after) =>
        new() { Kind = "file", Target = file, Before = ReadText(file), After = after };
    public static Step ModList(string settingsFile, JsonArray before, JsonArray after) =>
        new() { Kind = "modlist", Target = settingsFile, Before = before.ToJsonString(), After = after.ToJsonString() };
}

internal sealed record JournalPlan(string Id, string? Previous, string Owned, string[] Roots, Step[] Steps);

internal sealed record JournalStatus(JournalState State, Resolution Resolution);

/// <summary>How the MOD list is put back without losing what the user switched since.</summary>
internal static class ModListMerge
{
    // Three-way: the order and the flags from before, except where the user switched a MOD after the sync.
    internal static JsonArray MergeModList(JsonArray before, JsonArray after, JsonArray current)
    {
        static string Key(JsonNode? m) => $"{((string)m!["id"]!).ToUpperInvariant()}|{(string)m["source"]!}";
        static bool On(JsonNode? m) => (bool)m!["is_enabled"]!;
        var written = after.ToDictionary(Key, On);
        var now = new Dictionary<string, JsonNode?>();
        foreach (var mod in current) now.TryAdd(Key(mod), mod);
        var result = new JsonArray();
        var seen = new HashSet<string>();
        foreach (var mod in before)
        {
            string key = Key(mod);
            var copy = mod!.DeepClone();
            if (now.TryGetValue(key, out var live) && written.TryGetValue(key, out bool set) && On(live) != set)
                copy["is_enabled"] = On(live);
            if (seen.Add(key)) result.Add(copy);
        }
        foreach (var mod in current)
            if (!written.ContainsKey(Key(mod)) && seen.Add(Key(mod)))
                result.Add(mod!.DeepClone());
        return result;
    }
}
