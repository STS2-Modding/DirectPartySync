using System.Net.Http.Headers;
using System.Text.Json;

namespace DirectPartySync.Infrastructure;

/// <summary>GitHub's "latest release" of this MOD. That endpoint never returns a pre-release or a draft. Nothing about
/// the player is sent: no name, no ID, only a fixed client name.</summary>
internal sealed class GitHubReleases(UpdateSource source) : IReleaseProvider
{
    /// <summary>The settings file next to this MOD's other files; read at every start.</summary>
    internal static UpdateSource Read(string file)
    {
        try { return UpdateSource.Parse(File.Exists(file) ? File.ReadAllText(file) : null); }
        catch (Exception) { return UpdateSource.Default; }
    }

    public async Task<ReleaseInfo?> Latest(CancellationToken stop)
    {
        if (!source.Enabled) return null;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DirectPartySync", "1"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await client.GetAsync(source.ApiUrl, stop);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop));
            var root = json.RootElement;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
            string? tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string page = root.TryGetProperty("html_url", out var u) && u.GetString() is { } url && url.StartsWith("https://github.com/", StringComparison.Ordinal)
                ? url : source.PageUrl;
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            return new ReleaseInfo(tag!, page, notes.Length > 600 ? notes[..600] + "…" : notes);
        }
        catch (Exception) { return null; }
    }
}
