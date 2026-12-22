namespace DirectPartySync.Application;

/// <summary>The newest stable release of this MOD, from wherever releases are published. Pre-releases and drafts are not offered.</summary>
internal sealed record ReleaseInfo(string Version, string Page, string Notes);

internal interface IReleaseProvider
{
    /// <summary>Null when there is none or it cannot be reached. Never throws: the check must not get in the way of play.</summary>
    Task<ReleaseInfo?> Latest(CancellationToken stop);
}
