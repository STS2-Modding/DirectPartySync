using System.Text.Json.Nodes;

namespace DirectPartySync.Application;

/// <summary>The game's MOD list (id, source, is_enabled). In the game it is written through SaveManager,
/// outside it straight into settings.save.</summary>
internal interface IModListStore
{
    JsonArray Read();
    void Write(JsonArray list);
}
