using System.Text.Json;
using System.Text.Json.Nodes;

namespace DirectPartySync.Infrastructure;

/// <summary>The MOD list read from and written to settings.save itself, for use while the game is not running.</summary>
internal sealed class SettingsFileStore(string path) : IModListStore
{
    private JsonObject Load() => JsonNode.Parse(File.ReadAllText(path)) as JsonObject ??
        throw new InvalidDataException(T("settingsfile.error.unreadable"));

    public JsonArray Read() => (JsonArray)(Load()["mod_settings"]?["mod_list"] ??
        throw new InvalidDataException(T("settingsfile.error.noMods"))).DeepClone();

    public void Write(JsonArray list)
    {
        var settings = Load();
        settings["mod_settings"]!["mod_list"] = list.DeepClone();
        Journal.WriteAtomic(path, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
