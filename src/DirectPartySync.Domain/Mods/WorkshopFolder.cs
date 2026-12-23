using System.Text.RegularExpressions;

namespace DirectPartySync.Domain;

/// <summary>Steam keeps a subscribed MOD in .../workshop/content/&lt;game&gt;/&lt;item id&gt;/..., so the folder it was read from
/// names the Workshop item.</summary>
internal static class WorkshopFolder
{
    private static readonly Regex Item = new(@"[\\/]workshop[\\/]content[\\/]\d{1,20}[\\/](?<id>\d{1,20})(?=[\\/]|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The Workshop item id of a MOD folder or file, or null when it is not under Steam's Workshop content folder.</summary>
    internal static string? IdOf(string? path) => path != null && Item.Match(path) is { Success: true } hit ? hit.Groups["id"].Value : null;
}
