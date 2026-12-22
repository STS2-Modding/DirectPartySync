using System.Text.Json;

namespace DirectPartySync.Infrastructure;

internal static class ProfileManager
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
    };
    private static string Store => Path.Combine(GameFiles.Work, "manager.json");
    internal static ManagerSettings Load() => File.Exists(Store)
        ? JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(Store), Json) ?? new() : new();

    internal static void Save(ManagerSettings model) => Write(Store, JsonSerializer.Serialize(model, Json));

    internal static void Write(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(temp, contents); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}
