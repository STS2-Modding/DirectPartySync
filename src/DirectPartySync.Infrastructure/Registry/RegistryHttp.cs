using System.Net.Http.Headers;

namespace DirectPartySync.Infrastructure;

/// <summary>Fetches registry.json. Nothing about the player is sent, only a fixed client name. The answer is data: it is
/// read as text, size-limited, and never run or installed.</summary>
internal sealed class RegistryHttp(RegistrySource source) : IRegistryProvider
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);

    public async Task<string> Fetch(CancellationToken stop)
    {
        if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) || !RegistrySource.IsAllowed(uri))
            throw new InvalidOperationException("the registry address is not allowed");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(Limit);
        // A redirect could lead off the allowed hosts, so none is followed.
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Limit };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DirectPartySync", "1"));
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"the registry server answered {(int)response.StatusCode}");
        if (response.Content.Headers.ContentLength > RegistryParser.MaxBytes) throw new InvalidDataException("registry is too large");
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (bytes.Length + read > RegistryParser.MaxBytes) throw new InvalidDataException("registry is too large");
            bytes.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
    }
}
