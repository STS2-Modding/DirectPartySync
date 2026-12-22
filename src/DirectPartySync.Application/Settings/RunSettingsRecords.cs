using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DirectPartySync.Application;

internal interface IRunRecordStore
{
    string? Read();
    void Write(string json);
}

/// <summary>Names a saved multiplayer run from its own file, so what the run started with can be found again.</summary>
internal static class SavedRun
{
    internal static string? IdOf(string saveJson)
    {
        try
        {
            if (JsonNode.Parse(saveJson) is not JsonObject root) return null;
            string? seed = Scalar(root["rng"]?["seed"]), start = Scalar(root["start_time"]);
            return seed == null || start == null ? null : $"{seed}:{start}";
        }
        catch (JsonException) { return null; }

        static string? Scalar(JsonNode? node) => node is JsonValue value
            ? value.GetValueKind() switch
            {
                JsonValueKind.Number => value.ToJsonString(),
                JsonValueKind.String => value.TryGetValue(out string? text) && text is { Length: > 0 and <= 40 } &&
                    text.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? text : null,
                _ => null
            }
            : null;
    }
}

/// <summary>What the host's shared settings were when each run started. A saved run is hosted again with those values,
/// not with whatever the host has set since. Old runs fall off the end.</summary>
internal sealed class RunSettingsRecords(IRunRecordStore store, Func<DateTime> now)
{
    internal const int Keep = 50;

    internal void Bind(string runId, JsonObject data)
    {
        var runs = Read().Where(run => run["id"]?.ToString() != runId).ToList();
        runs.Add(new JsonObject { ["id"] = runId, ["at"] = now().ToString("o", CultureInfo.InvariantCulture), ["data"] = data.DeepClone() });
        store.Write(new JsonObject { ["schema"] = 1, ["runs"] = new JsonArray(runs.TakeLast(Keep).Select(run => (JsonNode)run).ToArray()) }.ToJsonString());
    }

    internal JsonObject? Find(string runId) =>
        Read().LastOrDefault(run => run["id"]?.ToString() == runId)?["data"] is JsonObject data ? (JsonObject)data.DeepClone() : null;

    private List<JsonObject> Read()
    {
        try
        {
            if (store.Read() is { } text && JsonNode.Parse(text)?["runs"] is JsonArray runs)
                return runs.OfType<JsonObject>().Select(run => (JsonObject)run.DeepClone()).ToList();
        }
        catch (JsonException) { }
        return [];
    }
}
