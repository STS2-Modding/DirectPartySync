namespace DirectPartySync.Application;

/// <summary>What changed in the real MOD setup when the saved list was put back to the applied sync.
/// Disabled duplicates and other entries that do not alter what loads are not counted.</summary>
internal sealed record ModListRewrite(string[] Toggled, bool Reordered)
{
    public static readonly ModListRewrite None = new([], false);
    public bool Any => Toggled.Length > 0 || Reordered;
}
