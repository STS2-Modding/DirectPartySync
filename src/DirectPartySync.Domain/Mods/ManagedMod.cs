using System.Text.Json.Nodes;

namespace DirectPartySync.Domain;

internal sealed record ManagedMod(string Id, string Name, string Source, string Version, bool Enabled, bool Gameplay,
    int LoadedOrder, string Path, string[] Dependencies);
internal sealed record ModChoice(string Id, string Source, bool Enabled, string? Pin = null);
internal sealed record Annotation(string Group, string Notes, string Alias = "");
internal sealed record ManagerProfile(ModChoice[] Mods);
internal sealed class ManagerSettings
{
    public Dictionary<string, ManagerProfile> Profiles { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, Annotation> Annotations { get; init; } = new(StringComparer.Ordinal);
    public string? Active { get; set; }
    public bool Grouped { get; set; }
    public HashSet<string> Collapsed { get; init; } = new(StringComparer.Ordinal);
}
