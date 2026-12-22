namespace DirectPartySync.Domain;

/// <summary>A saved way of choosing what to share (profiles.json).</summary>
internal sealed record LocalProfile(Dictionary<string, bool>? Choices, bool Unlock = false);
