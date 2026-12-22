using System.Text.Json;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>Reads definitions: data only. Anything unclear makes the definition unused, never a guess.</summary>
internal static class SettingsDefinitionFile
{
    internal const int MaxSettings = 512, MaxText = 1024 * 1024;

    /// <summary>A MOD ID or a key: 1 to 100 of letters, digits, '.', '_', ':' and '-'. Nothing that can name a path.</summary>
    internal static bool ValidName(string? text) =>
        text is { Length: >= 1 and <= 100 } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

    /// <returns>The settings of the file and what was wrong with it. Nothing at all when the file as a whole is refused.</returns>
    internal static (SettingDefinition[] Settings, string[] Problems) Parse(string json, Func<string, string?> versionOf)
    {
        var problems = new List<string>();
        try
        {
            if (json.Length > MaxText) return Refuse(Loc.T("settings.def.tooLarge"));
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) is not JsonObject root)
                return Refuse(Loc.T("settings.def.notObject"));
            if (Int(root["schema"]) != 1) return Refuse(Loc.T("settings.def.schema"));
            string? modId = root["modId"] is JsonValue id && id.TryGetValue(out string? text) ? text : null;
            if (!ValidName(modId)) return Refuse(Loc.T("settings.def.modId"));
            if (root["versions"] is { } range)
            {
                if (range is not JsonValue value || !value.TryGetValue(out string? expression) ||
                    !VersionRange.TryParse(expression, out var parsed))
                    return Refuse(Loc.T("settings.def.versions"));
                if (!parsed.Matches(versionOf(modId!)))
                    return Refuse(Loc.T("settings.def.otherVersion", modId));
            }
            if (root["settings"] is not JsonArray list || list.Count > MaxSettings) return Refuse(Loc.T("settings.def.settings"));

            var result = new List<SettingDefinition>();
            var seen = new HashSet<string>();
            foreach (var node in list)
            {
                try
                {
                    var definition = One(modId!, node as JsonObject ?? throw new InvalidDataException(Loc.T("settings.def.itemNotObject")));
                    if (!seen.Add(definition.Key)) throw new InvalidDataException(Loc.T("settings.def.keyDuplicate", definition.Key));
                    result.Add(definition);
                }
                catch (Exception error) when (error is InvalidDataException or FormatException or InvalidOperationException)
                {
                    problems.Add($"{modId}: {error.Message}");
                }
            }
            return (result.ToArray(), problems.ToArray());
        }
        catch (JsonException error) { return Refuse(Loc.T("settings.def.unreadable", error.Message)); }

        (SettingDefinition[], string[]) Refuse(string why)
        {
            problems.Add(why);
            return ([], problems.ToArray());
        }
    }

    private static SettingDefinition One(string modId, JsonObject node)
    {
        string key = Text(node["key"]) ?? "";
        if (!ValidName(key)) throw new InvalidDataException(Loc.T("settings.def.keyInvalid", key));
        var kind = Text(node["type"]) switch
        {
            "bool" => SettingKind.Bool, "int" => SettingKind.Int, "number" => SettingKind.Number, "text" => SettingKind.Text,
            var other => throw new InvalidDataException(Loc.T("settings.def.typeUnsupported", key, other))
        };
        var policy = Enum(node["policy"], key, "policy", SettingPolicy.Excluded);
        var apply = Enum(node["apply"], key, "apply", SettingApply.BeforeRunStart);
        double? min = Number(node["min"], key, "min"), max = Number(node["max"], key, "max");
        if (kind is SettingKind.Int or SettingKind.Number && policy == SettingPolicy.HostEnforced && (min == null || max == null))
            throw new InvalidDataException(Loc.T("settings.def.minMax", key));
        if (min > max) throw new InvalidDataException(Loc.T("settings.def.minOverMax", key));
        var choices = new List<string>();
        if (node["choices"] is JsonArray array)
        {
            if (array.Count > 64) throw new InvalidDataException(Loc.T("settings.def.choicesMany", key));
            foreach (var item in array)
                choices.Add(Text(item) is { Length: > 0 and <= 64 } choice ? choice : throw new InvalidDataException(Loc.T("settings.def.choicesInvalid", key)));
        }
        if (kind == SettingKind.Text && policy == SettingPolicy.HostEnforced && choices.Count == 0)
            throw new InvalidDataException(Loc.T("settings.def.choicesNeeded", key));
        string? impact = Text(node["impact"]);
        if (impact is { Length: > 200 }) throw new InvalidDataException(Loc.T("settings.def.impactLong", key));
        bool required = true;
        if (node["required"] is { } flag)
            required = flag is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                ? value.GetValue<bool>() : throw new InvalidDataException(Loc.T("settings.def.requiredBool", key));
        return new SettingDefinition(modId, key, kind, policy, apply) { Min = min, Max = max, Choices = choices, Impact = impact, Required = required };
    }

    private static T Enum<T>(JsonNode? node, string key, string field, T fallback) where T : struct, Enum
    {
        if (node == null) return fallback;
        return Text(node) is { } text && System.Enum.TryParse(text, false, out T value) && System.Enum.IsDefined(value)
            ? value : throw new InvalidDataException(Loc.T("settings.def.fieldInvalid", key, field));
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static double? Number(JsonNode? node, string key, string field)
    {
        if (node == null) return null;
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue(out double number) &&
            double.IsFinite(number)) return number;
        throw new InvalidDataException(Loc.T("settings.def.fieldNumber", key, field));
    }

    private static int? Int(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;
}
