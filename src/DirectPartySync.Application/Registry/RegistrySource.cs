using System.Text.Json;

namespace DirectPartySync.Application;

/// <summary>Where the registry is fetched from, and whether it is. Read from a file the player can edit. The address has to
/// be https on GitHub Pages or raw.githubusercontent.com; anything else gives the default, so the file cannot send the
/// request somewhere else.</summary>
internal sealed record RegistrySource(bool Enabled, string Url)
{
    internal const string DefaultUrl = "https://sts2-modding.github.io/STS2-ModRegistry/registry.json";
    internal static readonly RegistrySource Default = new(true, DefaultUrl);

    internal static bool IsAllowed(Uri? uri) => uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host.EndsWith(".github.io", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>{ "enabled": true, "url": "https://..." }. A missing file, a broken file or a refused address gives the
    /// default; only an explicit "enabled": false turns fetching off.</summary>
    internal static RegistrySource Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Default;
            bool enabled = !(root.TryGetProperty("enabled", out var flag) && flag.ValueKind == JsonValueKind.False);
            string url = root.TryGetProperty("url", out var address) && address.ValueKind == JsonValueKind.String &&
                address.GetString() is { Length: <= 300 } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) && IsAllowed(uri)
                ? uri.AbsoluteUri : DefaultUrl;
            return new RegistrySource(enabled, url);
        }
        catch (JsonException) { return Default; }
    }
}
