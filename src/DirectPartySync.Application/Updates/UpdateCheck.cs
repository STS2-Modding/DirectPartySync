namespace DirectPartySync.Application;

/// <summary>Tells whether a newer stable release exists. It never installs anything.</summary>
internal sealed class UpdateCheck(IReleaseProvider releases, string current)
{
    internal async Task<ReleaseInfo?> Newer(CancellationToken stop)
    {
        try
        {
            var latest = await releases.Latest(stop);
            return latest != null && IsNewer(latest.Version, current) ? latest : null;
        }
        catch (Exception) { return null; }
    }

    internal static bool IsNewer(string candidate, string current) =>
        Parse(candidate) is { } a && Parse(current) is { } b && a > b;

    private static Version? Parse(string text)
    {
        text = text.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) text = text[..cut];
        return Version.TryParse(text, out var version) ? version : null;
    }
}
