using System.Text.Json;
using System.Text.RegularExpressions;

namespace DirectPartySync.Application;

/// <summary>Where releases are looked for, and whether they are. Read from a file the player can edit. Only the
/// repository name is taken from it: the host stays github.com, so the file cannot send the check anywhere else.</summary>
internal sealed record UpdateSource(bool Enabled, string Repository)
{
    internal const string DefaultRepository = "STS2-Modding/DirectPartySync";
    internal static readonly UpdateSource Default = new(true, DefaultRepository);
    private static readonly Regex Name = new(@"^[A-Za-z0-9._-]{1,100}/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);

    internal string ApiUrl => $"https://api.github.com/repos/{Repository}/releases/latest";
    internal string PageUrl => $"https://github.com/{Repository}/releases";

    /// <summary>{ "enabled": true, "repository": "owner/name" }. A missing file, a broken file or a bad name gives the
    /// default; only an explicit "enabled": false turns the check off.</summary>
    internal static UpdateSource Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Default;
            bool enabled = !(root.TryGetProperty("enabled", out var flag) && flag.ValueKind == JsonValueKind.False);
            string repository = root.TryGetProperty("repository", out var name) && name.ValueKind == JsonValueKind.String &&
                name.GetString() is { } text && Name.IsMatch(text) ? text : DefaultRepository;
            return new UpdateSource(enabled, repository);
        }
        catch (JsonException) { return Default; }
    }
}
