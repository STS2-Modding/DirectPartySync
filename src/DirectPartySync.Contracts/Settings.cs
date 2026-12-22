using System.Text.Json.Nodes;

namespace DirectPartySync.Contracts;

/// <summary>What happens to a setting when the host shares: forced on the guests, offered as a starting value, left to each
/// player, or never sent. Only a definition that says so makes a setting leave a player's game.</summary>
public enum SettingPolicy { HostEnforced, HostRecommended, Personal, Excluded }

/// <summary>When a value reaches the guest's game. Only the first three are applied by the core; a MOD that hands its own
/// values out at the start of a run, or a value that is only a recommendation, is shown and not applied.</summary>
public enum SettingApply { LobbyImmediate, BeforeRunStart, AfterRestart, AtRunStartByOwner, Advisory }

public enum SettingKind { Bool, Int, Number, Text }

/// <summary>One setting that may be shared. The key is the one the <see cref="ISettingsProvider"/> lists. A definition holds
/// data only: it can name nothing that the provider did not list.</summary>
public sealed record SettingDefinition(string ModId, string Key, SettingKind Kind, SettingPolicy Policy, SettingApply Apply)
{
    public double? Min { get; init; }
    public double? Max { get; init; }
    /// <summary>For <see cref="SettingKind.Text"/>: the values that are accepted. Empty: any text up to 64 characters.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];
    /// <summary>What a different value does, shown to the player before they accept it.</summary>
    public string? Impact { get; init; }
    /// <summary>True (the default) for a game rule: a guest who cannot apply it does not join or start. False for a
    /// setting the party can do without; it is skipped, with a note, when it cannot be applied.</summary>
    public bool Required { get; init; } = true;
}

/// <summary>Definitions as JSON text: <c>{ "schema": 1, "modId": "...", "versions": "&gt;=1.4 &lt;2.0", "settings": [ ... ] }</c>
/// (see the plugin section of the README). The core checks them; a plugin can bundle them as a resource or a string.</summary>
public sealed record SettingsDefinitions(string Json) : ICapability;

public readonly record struct SettingId(string ModId, string Key);

/// <summary>How close a provider is to the MOD whose settings it handles. When two providers list the same setting the
/// nearer one decides; two of the same kind cancel each other and the setting is not shared.</summary>
public enum SettingsProviderKind { Mod = 0, Library = 1 }

/// <summary>Reads and changes the settings of other MODs for the length of a session. Every method runs on the game's main
/// thread. Values are JSON booleans, numbers or strings.</summary>
public interface ISettingsProvider : ICapability
{
    string Name { get; }
    SettingsProviderKind Kind { get; }
    /// <summary>The settings that can be read and changed. A setting whose identity is not certain is left out.</summary>
    IReadOnlyList<SettingId> Discover();
    /// <summary>The value in effect now; null when it cannot be read.</summary>
    JsonNode? Read(SettingId id);
    /// <summary>Makes <paramref name="value"/> the value in effect for this session without keeping it for the next one, and
    /// returns what is in effect afterwards, read again. Null when it did not take.</summary>
    JsonNode? Apply(SettingId id, JsonNode value);
    /// <summary>Gives back the player's own value and keeps it, as if the player had set it.</summary>
    bool Restore(SettingId id, JsonNode before);
}
