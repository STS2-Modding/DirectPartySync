using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>Where the values to give back are kept between runs of the game.</summary>
internal interface ISettingsUndoStore
{
    string? Read();
    void Write(string json);
    void Delete();
}

/// <summary>Someone else that already carries this setting from host to guests: an independent patch, or the MOD itself.
/// Empty <see cref="Keys"/> means all of the MOD's settings.</summary>
internal sealed record SettingsClaim(string ModId, IReadOnlyList<string> Keys, string Owner)
{
    internal bool Covers(SettingId id) => ModId == id.ModId && (Keys.Count == 0 || Keys.Contains(id.Key));
}

/// <summary>A provider and the plugin that registered it.</summary>
internal sealed record ProviderSource(string Plugin, ISettingsProvider Provider);

/// <summary>Definitions as text, where they came from, and the plugin that holds them (null: a file of the player's).</summary>
internal sealed record DefinitionSource(string Origin, string Json, string? Plugin);

/// <summary>What the host's plan asks and what this player can do about it.</summary>
internal sealed record SettingsCheck(IReadOnlyList<string> Blocking, IReadOnlyList<string> Notes, int Applied)
{
    internal bool Ok => Blocking.Count == 0;
}

/// <summary>What the host takes into the plan, and what it could not.</summary>
internal sealed record SettingsCapture(JsonObject? Data, IReadOnlyList<string> Unsynced, IReadOnlySet<string> Plugins);

/// <summary>Settings of other MODs that the host's value replaces on the guest, as the definitions allow. The core knows
/// no MOD: definitions come from outside, providers say what exists, and the guest's own definitions decide what is
/// accepted from the host.</summary>
internal sealed class SettingsEngine(
    Func<IReadOnlyList<ProviderSource>> providers,
    Func<IReadOnlyList<DefinitionSource>> definitions,
    Func<IReadOnlyList<SettingsClaim>> claims,
    Func<string, string?> versionOf,
    ISettingsUndoStore store,
    Action<string, Exception?> report)
{
    internal const int MaxItems = 256;

    private readonly object gate = new();
    private int epoch;

    internal sealed record Resolved(SettingDefinition Definition, ISettingsProvider Provider, string ProviderPlugin, IReadOnlySet<string> DefinitionPlugins)
    {
        internal SettingId Id => new(Definition.ModId, Definition.Key);
    }

    internal sealed record Unresolved(SettingDefinition Definition, string Reason)
    {
        internal SettingId Id => new(Definition.ModId, Definition.Key);
    }

    internal sealed record Outcome(IReadOnlyList<Resolved> Settings, IReadOnlyList<Unresolved> Unresolved, IReadOnlyList<string> Notes);

    /// <summary>Whether a definition is one that travels from host to guest before the start.</summary>
    internal static bool Travels(SettingDefinition definition) => definition.Policy == SettingPolicy.HostEnforced &&
        definition.Apply is SettingApply.LobbyImmediate or SettingApply.BeforeRunStart or SettingApply.AfterRestart;

    /// <summary>Who decides each setting, and why a setting is not shared. A provider whose identity of a setting is
    /// uncertain does not list it, so what is not listed is not shared.</summary>
    internal Outcome Resolve()
    {
        var notes = new List<string>();
        var listed = new List<(ProviderSource Source, HashSet<SettingId> Ids)>();
        foreach (var source in providers())
        {
            try { listed.Add((source, source.Provider.Discover().ToHashSet())); }
            catch (Exception error) { report($"{source.Provider.Name}: 設定を列挙できません。", error); }
        }
        var found = new Dictionary<SettingId, SettingDefinition>();
        var plugins = new Dictionary<SettingId, HashSet<string>>();
        var refused = new HashSet<SettingId>();
        foreach (var source in definitions())
        {
            var (settings, problems) = SettingsDefinitionFile.Parse(source.Json, versionOf);
            notes.AddRange(problems.Select(problem => $"{source.Origin}: {problem}"));
            foreach (var setting in settings)
            {
                var id = new SettingId(setting.ModId, setting.Key);
                if (found.TryGetValue(id, out var other) && other != setting)
                {
                    refused.Add(id);
                    notes.Add(T("settings.note.conflict", setting.ModId, setting.Key, source.Origin));
                }
                else found[id] = setting;
                if (source.Plugin != null) (plugins.TryGetValue(id, out var set) ? set : plugins[id] = []).Add(source.Plugin);
            }
        }
        var claimed = claims();
        var result = new List<Resolved>();
        var unresolved = new List<Unresolved>();
        foreach (var (id, definition) in found)
        {
            if (definition.Policy is SettingPolicy.Personal or SettingPolicy.Excluded) continue;
            if (refused.Contains(id)) { unresolved.Add(new Unresolved(definition, T("settings.reason.conflict"))); continue; }
            if (claimed.FirstOrDefault(claim => claim.Covers(id)) is { } owner)
            {
                notes.Add(T("settings.note.claimed", id.ModId, id.Key, owner.Owner));
                continue;
            }
            var owners = listed.Where(item => item.Ids.Contains(id)).ToArray();
            if (owners.Length == 0)
            {
                notes.Add(T("settings.note.noProvider", id.ModId, id.Key));
                unresolved.Add(new Unresolved(definition, T("settings.reason.noProvider")));
                continue;
            }
            int nearest = owners.Min(item => (int)item.Source.Provider.Kind);
            var best = owners.Where(item => (int)item.Source.Provider.Kind == nearest).ToArray();
            if (best.Length > 1)
            {
                notes.Add(T("settings.note.tie", id.ModId, id.Key, string.Join(T("list.separator"), best.Select(item => item.Source.Provider.Name))));
                unresolved.Add(new Unresolved(definition, T("settings.reason.tie")));
                continue;
            }
            result.Add(new Resolved(definition, best[0].Source.Provider, best[0].Source.Plugin, plugins.GetValueOrDefault(id) ?? []));
        }
        return new Outcome(result, unresolved, notes);
    }

    // ---- host

    /// <summary>The data for the plan. A game rule of a shared MOD that cannot be taken in is reported, never skipped.</summary>
    internal SettingsCapture Capture(IReadOnlySet<string> shared)
    {
        var items = new JsonArray();
        var unsynced = new List<string>();
        var needed = new HashSet<string>();
        var outcome = Resolve();
        unsynced.AddRange(outcome.Unresolved.Where(item => Travels(item.Definition) && item.Definition.Required && shared.Contains(item.Id.ModId))
            .Select(item => T("settings.line.reason", item.Id.ModId, item.Id.Key, item.Reason)));
        foreach (var item in outcome.Settings.Where(item => Travels(item.Definition) && shared.Contains(item.Id.ModId))
                     .OrderBy(item => item.Id.ModId).ThenBy(item => item.Id.Key))
        {
            JsonNode? value = null;
            try { value = item.Provider.Read(item.Id); }
            catch (Exception error) { report($"{item.Id.ModId}「{item.Id.Key}」を読めません。", error); }
            if (value == null || !Valid(item.Definition, value))
            {
                if (item.Definition.Required)
                    unsynced.Add(T("settings.line.reason", item.Id.ModId, item.Id.Key, T(value == null ? "settings.reason.unreadable" : "settings.reason.outOfRange")));
                continue;
            }
            items.Add(new JsonObject
            {
                ["mod"] = item.Id.ModId, ["key"] = item.Id.Key, ["value"] = value.DeepClone(), ["required"] = item.Definition.Required
            });
            // Only a game rule makes the guest take in plugins; an option stays one the guest may do without.
            if (!item.Definition.Required) continue;
            needed.Add(item.ProviderPlugin);
            needed.UnionWith(item.DefinitionPlugins);
        }
        if (items.Count > MaxItems) throw new InvalidOperationException(T("settings.error.tooMany"));
        return new SettingsCapture(items.Count == 0 ? null : new JsonObject { ["items"] = items }, unsynced, needed);
    }

    // ---- guest

    private sealed record Item(Resolved Setting, JsonNode Value, bool Required);
    private sealed record Unmet(string Mod, string Key, bool Required, string Reason);

    /// <summary>What from the host is accepted: only settings this player's own definitions allow, with values inside
    /// them. What is not accepted is listed with whether the host called it a rule.</summary>
    private (List<Item> Items, List<Unmet> Unmet) Evaluate(JsonObject data)
    {
        var items = new List<Item>();
        var unmet = new List<Unmet>();
        if (data["items"] is not JsonArray list || list.Count > MaxItems)
        {
            unmet.Add(new Unmet("", "", true, T("settings.reason.listInvalid")));
            return (items, unmet);
        }
        var resolved = Resolve().Settings.ToDictionary(item => item.Id);
        var seen = new HashSet<SettingId>();
        foreach (var node in list)
        {
            string? mod = node?["mod"] is JsonValue m && m.TryGetValue(out string? a) ? a : null;
            string? key = node?["key"] is JsonValue k && k.TryGetValue(out string? b) ? b : null;
            // A flag the host did not set (or set wrongly) is taken as a rule: the safe side.
            bool rule = !(node?["required"] is JsonValue r && r.GetValueKind() == JsonValueKind.False);
            if (!SettingsDefinitionFile.ValidName(mod) || !SettingsDefinitionFile.ValidName(key) || node?["value"] is not { } value)
            {
                unmet.Add(new Unmet("", "", true, T("settings.reason.itemInvalid")));
                continue;
            }
            var id = new SettingId(mod!, key!);
            // Sent twice: which one is meant is not known, so neither is used.
            if (list.Count(other => other?["mod"]?.ToString() == mod && other?["key"]?.ToString() == key) > 1)
            {
                if (seen.Add(id)) unmet.Add(new Unmet(mod!, key!, true, T("settings.reason.duplicate")));
                continue;
            }
            if (!resolved.TryGetValue(id, out var setting) || !Travels(setting.Definition))
            {
                unmet.Add(new Unmet(mod!, key!, rule, T("settings.reason.unknown")));
                continue;
            }
            bool required = rule || setting.Definition.Required;
            if (!Valid(setting.Definition, value))
            {
                unmet.Add(new Unmet(mod!, key!, required, T("settings.reason.rangeHere")));
                continue;
            }
            items.Add(new Item(setting, value.DeepClone(), required));
        }
        return (items, unmet);
    }

    /// <summary>Puts the host's values into effect. The player's own values are written to disk first, so a crash
    /// at any point can still be undone. Nothing is written once <paramref name="stop"/> is cancelled or the settings
    /// have been given back since the call began: a late apply cannot undo a restore.</summary>
    internal SettingsCheck Apply(JsonObject data, CancellationToken stop = default)
    {
        int mine = Volatile.Read(ref epoch);
        var (items, unmet) = Evaluate(data);
        var blocking = unmet.Where(item => item.Required).Select(Say).ToList();
        var notes = unmet.Where(item => !item.Required).Select(Say).ToList();
        int applied = 0;
        lock (gate)
        {
            bool Live() => !stop.IsCancellationRequested && Volatile.Read(ref epoch) == mine;
            if (!Live()) return new SettingsCheck([T("settings.apply.aborted")], notes, 0);
            var undo = ReadUndo();
            foreach (var item in items.ToList())
            {
                if (undo.Any(entry => entry.Id == item.Setting.Id)) continue;
                JsonNode? before = null;
                try { before = item.Setting.Provider.Read(item.Setting.Id); }
                catch (Exception error) { report($"{item.Setting.Id.ModId}「{item.Setting.Id.Key}」を読めません。", error); }
                if (before == null)
                {
                    (item.Required ? blocking : notes).Add(T("settings.note.noBefore", item.Setting.Id.ModId, item.Setting.Id.Key));
                    items.Remove(item);
                    continue;
                }
                undo.Add(new Undo(item.Setting.Provider.Name, item.Setting.Id, before));
            }
            WriteUndo(undo);
            foreach (var item in items)
            {
                if (!Live()) { blocking.Add(T("settings.apply.aborted")); break; }
                JsonNode? effective = null;
                try { effective = item.Setting.Provider.Apply(item.Setting.Id, item.Value); }
                catch (Exception error) { report($"{item.Setting.Id.ModId}「{item.Setting.Id.Key}」を適用できません。", error); }
                if (Same(effective, item.Value)) applied++;
                else (item.Required ? blocking : notes).Add(T("settings.note.afterMismatch", item.Setting.Id.ModId, item.Setting.Id.Key));
            }
        }
        return new SettingsCheck(blocking, notes, applied);

        static string Say(Unmet item) => item.Mod.Length == 0 ? item.Reason : $"{item.Mod}「{item.Key}」: {item.Reason}";
    }

    /// <summary>What is not as the host sent it, rules first. Empty when everything that is a rule is in effect.</summary>
    internal SettingsCheck Check(JsonObject data)
    {
        var (items, unmet) = Evaluate(data);
        var blocking = unmet.Where(item => item.Required).Select(item => item.Mod.Length == 0 ? item.Reason : $"{item.Mod}「{item.Key}」: {item.Reason}").ToList();
        var notes = unmet.Where(item => !item.Required).Select(item => $"{item.Mod}「{item.Key}」: {item.Reason}").ToList();
        int ok = 0;
        foreach (var item in items)
        {
            JsonNode? now = null;
            try { now = item.Setting.Provider.Read(item.Setting.Id); } catch (Exception error) { report("設定を読めません。", error); }
            if (Same(now, item.Value)) { ok++; continue; }
            string line = T("settings.note.mismatch", item.Setting.Id.ModId, item.Setting.Id.Key, Show(item.Value), Show(now));
            (item.Required ? blocking : notes).Add(line);
        }
        return new SettingsCheck(blocking, notes, ok);
    }

    /// <summary>For the screen that asks before joining.</summary>
    internal IEnumerable<string> Describe(JsonObject data)
    {
        var (items, unmet) = Evaluate(data);
        var count = (data["items"] as JsonArray)?.Count ?? 0;
        if (count == 0) yield break;
        yield return T("settings.describe.header", items.Count, count);
        foreach (var item in items.Take(12))
        {
            string impact = item.Setting.Definition.Impact is { } text ? $" — {text}" : " — " + T("settings.impact.unknown");
            yield return T("settings.describe.item", T(item.Required ? "settings.tag.required" : "settings.tag.optional"), item.Setting.Id.ModId, item.Setting.Id.Key, Show(item.Value), impact);
        }
        if (items.Count > 12) yield return T("settings.describe.more", items.Count - 12);
        foreach (var item in unmet.Take(8))
            yield return T("settings.describe.unmet", T(item.Required ? "settings.unmet.required" : "settings.unmet.optional"), item.Mod, item.Key, item.Reason);
    }

    /// <summary>The host's own values for the settings that would be shared, with what they do: shown before a saved
    /// run is hosted without a record of what it started with.</summary>
    internal IEnumerable<string> DescribeCurrent(IReadOnlySet<string> shared)
    {
        foreach (var item in Resolve().Settings.Where(item => Travels(item.Definition) && shared.Contains(item.Id.ModId))
                     .OrderBy(item => item.Id.ModId).ThenBy(item => item.Id.Key))
        {
            JsonNode? value = null;
            try { value = item.Provider.Read(item.Id); } catch (Exception error) { report("設定を読めません。", error); }
            yield return T("settings.current.item", item.Id.ModId, item.Id.Key, Show(value), item.Definition.Impact ?? T("settings.impact.unknown"));
        }
    }

    // ---- undo

    private sealed record Undo(string Provider, SettingId Id, JsonNode Before);

    internal bool HasUndo => ReadUndo().Count > 0;

    /// <summary>Gives the player's own values back. A value whose provider is not loaded now stays in the log for
    /// the next start. Returns how many are still waiting.</summary>
    internal int Restore()
    {
        // Anything still applying stops writing: it began before this and must not undo it.
        Interlocked.Increment(ref epoch);
        lock (gate)
        {
            var undo = ReadUndo();
            var providerList = providers();
            var left = new List<Undo>();
            foreach (var entry in undo)
            {
                var source = providerList.FirstOrDefault(item => item.Provider.Name == entry.Provider);
                try
                {
                    if (source != null && source.Provider.Discover().Contains(entry.Id) && source.Provider.Restore(entry.Id, entry.Before)) continue;
                }
                catch (Exception error) { report($"{entry.Id.ModId}「{entry.Id.Key}」を元に戻せません。", error); }
                left.Add(entry);
            }
            WriteUndo(left);
            return left.Count;
        }
    }

    private List<Undo> ReadUndo()
    {
        string? text = store.Read();
        if (text == null) return [];
        try
        {
            var root = (JsonObject)JsonNode.Parse(text)!;
            var list = new List<Undo>();
            foreach (var node in (JsonArray)root["items"]!)
                list.Add(new Undo((string)node!["provider"]!, new SettingId((string)node["mod"]!, (string)node["key"]!), node["before"]!.DeepClone()));
            return list;
        }
        catch (Exception error) when (error is JsonException or InvalidCastException or NullReferenceException)
        {
            report("設定の元の値の記録を読めません。", error);
            return [];
        }
    }

    private void WriteUndo(List<Undo> entries)
    {
        if (entries.Count == 0) { store.Delete(); return; }
        var items = new JsonArray(entries.Select(entry => (JsonNode)new JsonObject
        {
            ["provider"] = entry.Provider, ["mod"] = entry.Id.ModId, ["key"] = entry.Id.Key, ["before"] = entry.Before.DeepClone()
        }).ToArray());
        store.Write(new JsonObject { ["schema"] = 1, ["items"] = items }.ToJsonString());
    }

    // ---- values

    internal static bool Valid(SettingDefinition definition, JsonNode value)
    {
        if (value is not JsonValue scalar) return false;
        switch (definition.Kind)
        {
            case SettingKind.Bool:
                return scalar.GetValueKind() is JsonValueKind.True or JsonValueKind.False;
            case SettingKind.Int:
            case SettingKind.Number:
                if (!Number(scalar, out double number) || !double.IsFinite(number)) return false;
                if (definition.Kind == SettingKind.Int && number != Math.Floor(number)) return false;
                return (definition.Min == null || number >= definition.Min) && (definition.Max == null || number <= definition.Max);
            default:
                if (scalar.GetValueKind() != JsonValueKind.String || !scalar.TryGetValue(out string? text) || text.Length > 64 ||
                    text.Any(char.IsControl)) return false;
                return definition.Choices.Count == 0 || definition.Choices.Contains(text);
        }
    }

    internal static bool Same(JsonNode? left, JsonNode? right)
    {
        if (left is not JsonValue a || right is not JsonValue b) return false;
        if (a.GetValueKind() == JsonValueKind.Number && b.GetValueKind() == JsonValueKind.Number)
            return Number(a, out double x) && Number(b, out double y) && Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(x));
        return JsonNode.DeepEquals(a, b);
    }

    /// <summary>A number whatever it is held as (a value read from JSON, or an int or a double made in code).</summary>
    internal static bool Number(JsonValue value, out double number)
    {
        number = 0;
        return value.GetValueKind() == JsonValueKind.Number &&
            double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static string Show(JsonNode? value) => value switch
    {
        null => T("settings.value.none"),
        JsonValue v when Number(v, out double d) => d.ToString("R", CultureInfo.InvariantCulture),
        _ => value.ToJsonString()
    };
}

/// <summary>Finds what independent patches say they sync themselves: a public type named
/// <c>SettingsSyncManifest</c> with a static <c>ModId</c> and optionally static <c>Keys</c>. The patch references nothing
/// of this MOD.</summary>
internal static class SettingsClaims
{
    internal const string TypeName = "SettingsSyncManifest";

    internal static IReadOnlyList<SettingsClaim> From(IEnumerable<Type> types, Func<Type, string> owner)
    {
        var claims = new List<SettingsClaim>();
        foreach (var type in types.Where(type => type.IsPublic && type.Name == TypeName))
        {
            try
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
                string? mod = type.GetProperty("ModId", flags)?.GetValue(null) as string ?? type.GetField("ModId", flags)?.GetValue(null) as string;
                if (!SettingsDefinitionFile.ValidName(mod)) continue;
                object? keys = type.GetProperty("Keys", flags)?.GetValue(null) ?? type.GetField("Keys", flags)?.GetValue(null);
                var list = (keys as IEnumerable<string>)?.Where(SettingsDefinitionFile.ValidName).Take(512).ToArray() ?? [];
                claims.Add(new SettingsClaim(mod!, list, owner(type)));
            }
            catch (Exception) { /* a manifest that cannot be read claims nothing */ }
        }
        return claims;
    }
}
