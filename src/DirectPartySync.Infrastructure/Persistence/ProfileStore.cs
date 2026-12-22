using System.Text.Json;

namespace DirectPartySync.Infrastructure;

internal static class BackupManager
{
    private static string Folder => Path.Combine(GameFiles.Work, "manager-backups");
    internal static void Save(ManagerProfile profile) => ProfileManager.Write(Path.Combine(Folder,
        $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.json"), JsonSerializer.Serialize(profile, ProfileManager.Json));
    internal static string[] List() => Directory.Exists(Folder)
        ? Directory.GetFiles(Folder, "*.json").OrderByDescending(File.GetLastWriteTimeUtc)
            .ThenByDescending(path => path, StringComparer.Ordinal).ToArray() : [];
    internal static ManagerProfile Read(string path)
    {
        SafeFiles.CheckPath(Folder, path);
        return JsonSerializer.Deserialize<ManagerProfile>(File.ReadAllText(path), ProfileManager.Json)
            ?? throw new InvalidDataException(T("backup.error.invalid"));
    }
}

internal sealed class ShareStore : IShareStore
{
    private static string SelectionFile => Path.Combine(GameFiles.Work, "host-selection.json");
    private static string ProfilesFile => Path.Combine(GameFiles.Work, "profiles.json");
    private static string DefaultFile => Path.Combine(GameFiles.Work, "default-profile.txt");

    public Dictionary<string, bool>? Selection() => File.Exists(SelectionFile)
        ? JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(SelectionFile)) ?? []
        : null;

    public void SaveSelection(Dictionary<string, bool> choices) =>
        ProfileManager.Write(SelectionFile, JsonSerializer.Serialize(choices));

    public Dictionary<string, LocalProfile> Profiles() => File.Exists(ProfilesFile)
        ? JsonSerializer.Deserialize<Dictionary<string, LocalProfile>>(File.ReadAllText(ProfilesFile)) ?? []
        : [];

    public void SaveProfiles(Dictionary<string, LocalProfile> profiles)
    {
        Directory.CreateDirectory(GameFiles.Work);
        File.WriteAllText(ProfilesFile, JsonSerializer.Serialize(profiles));
    }

    public string DefaultProfile() => File.Exists(DefaultFile) ? File.ReadAllText(DefaultFile) : "";

    public void SetDefaultProfile(string name)
    {
        Directory.CreateDirectory(GameFiles.Work);
        File.WriteAllText(DefaultFile, name);
    }
}
