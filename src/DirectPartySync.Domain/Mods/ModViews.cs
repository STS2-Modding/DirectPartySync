namespace DirectPartySync.Domain;

/// <summary>An installed MOD as the screens show it. DPS itself and subscription tools are never in the list.</summary>
internal sealed record InstalledMod(string Id, string? Name, string? Version, string? Description, bool Loaded, bool Gameplay);

/// <summary>A loaded MOD that has code of its own, for the warning about overlapping managers.</summary>
internal sealed record LoadedMod(string Id, string? Name, string Source);

/// <summary>One MOD of the share screen: what decides whether it is shared, and what is shown about it.</summary>
internal sealed record ScannedMod(ShareCandidate Candidate, string Label, long Bytes, string Note, string Source);
