using System.Reflection;
using System.Text.Json;

namespace DirectPartySync.Infrastructure;

/// <summary>The registry's files: the copy embedded in this MOD, the cache of the last fetch (registry-cache.json) and the
/// advice the player hid (registry-ignore.json). The last two live in DPS's own folder next to the game.</summary>
internal sealed class RegistryFiles(string folder) : IRegistryStore
{
    internal const string Embedded = "DirectPartySync.registry.json";
    private const long MaxIgnoreBytes = 256 * 1024;
    private string CachePath => Path.Combine(folder, "registry-cache.json");
    private string IgnorePath => Path.Combine(folder, "registry-ignore.json");

    public string? Bundled()
    {
        using var stream = typeof(RegistryFiles).Assembly.GetManifestResourceStream(Embedded);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public string? Cache() => File.Exists(CachePath) && new FileInfo(CachePath).Length <= RegistryParser.MaxBytes ? File.ReadAllText(CachePath) : null;

    public void SaveCache(string json) => Write(CachePath, json);

    public Dictionary<string, string> Ignored()
    {
        if (!File.Exists(IgnorePath) || new FileInfo(IgnorePath).Length > MaxIgnoreBytes) return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(IgnorePath)) is { } read
                ? new Dictionary<string, string>(read, StringComparer.Ordinal) : [];
        }
        catch (JsonException) { return []; }
    }

    public void SaveIgnored(Dictionary<string, string> ignored) =>
        Write(IgnorePath, JsonSerializer.Serialize(ignored, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>registry-source.json next to update-source.json; a missing or unreadable file gives the default.</summary>
    internal static RegistrySource ReadSource(string file)
    {
        try { return RegistrySource.Parse(File.Exists(file) && new FileInfo(file).Length <= 4096 ? File.ReadAllText(file) : null); }
        catch (Exception) { return RegistrySource.Default; }
    }

    private static void Write(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(temp, contents); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}
