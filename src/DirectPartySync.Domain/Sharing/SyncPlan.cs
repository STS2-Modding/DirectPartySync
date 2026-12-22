using System.Text.Json.Nodes;

namespace DirectPartySync.Domain;

internal sealed record Dependency(string Id, string? Minimum);
internal sealed record LoadedAssembly(string Name, string? Sha256);
internal sealed record Entry(string Id, string Version, bool Enabled, string? Name = null, string? Source = null,
    bool AffectsGameplay = true, int ConfiguredOrder = -1, int LoadedOrder = -1, Dependency[]? Dependencies = null,
    string? MinimumGame = null, ulong? WorkshopId = null, string? Folder = null, LoadedAssembly[]? Assemblies = null, bool Optional = false);
internal sealed record Payload(string Path, long Size, string Sha256);
/// <summary>A plugin's feature that is active for this lobby. Mod is the plugin's own MOD ID.</summary>
internal sealed record PlanFeature(string Plugin, string Mod, string Feature, int Major, int Minor, bool Required, string Reason);
internal sealed record PlanExtension(int Schema, JsonObject Data, string[]? Preserve = null);

// Only read from plans of revision 2; it became an extension.
internal sealed record CompatibilityState(string Provider, string Version, Dictionary<string, bool?> Overrides,
    Dictionary<string, string> Observed);
internal sealed record Plan(string GameBuild, Entry[] Mods, Payload[]? Files = null,
    string? Profile = null, Dictionary<string, JsonObject>? Gameplay = null, CompatibilityState? Compatibility = null,
    string? SteamBranch = null, int Revision = 0, PlanFeature[]? Features = null,
    Dictionary<string, PlanExtension>? Extensions = null);

internal sealed record DownloadChoice(bool Approved, IReadOnlySet<string>? DeclinedFolders = null);
