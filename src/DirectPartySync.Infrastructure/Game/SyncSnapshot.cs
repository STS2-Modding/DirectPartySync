using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;

namespace DirectPartySync.Infrastructure;

internal static partial class GameFiles
{
    internal static Mod[] Installed() => ModManager.Mods.Where(m => m.manifest?.id is string id &&
        id != PlanRules.Name && !SubscriptionSyncIds.Contains(id)).ToArray();

    internal static HashSet<string> RequiredGameplay()
    {
        var loaded = ModManager.GetLoadedMods().Where(mod => mod.manifest?.id != null)
            .DistinctBy(mod => mod.manifest!.id).ToDictionary(mod => mod.manifest!.id!);
        var required = loaded.Values.Where(mod => mod.manifest!.affectsGameplay).Select(mod => mod.manifest!.id!).ToHashSet();
        var pending = new Queue<string>(required);
        while (pending.TryDequeue(out string? id))
            foreach (var dependency in loaded[id].manifest!.dependencies ?? [])
                if (loaded.ContainsKey(dependency.id) && required.Add(dependency.id))
                    pending.Enqueue(dependency.id);
        return required;
    }

    internal static string[] Reusable()
    {
        // Backups keep every MOD received before (a restore moves it there), so they double as the
        // download cache. A file is reused only when its size and SHA-256 both match.
        var received = Directory.Exists(Work) ? Directory.GetDirectories(Work, "backup-*") : [];
        return Installed().Select(Root).Append(Mods).Concat(received).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists).SelectMany(SafeFiles.Files).Where(PlanRules.IsAsset)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static (Plan Plan, Dictionary<string, string> Assets) Snapshot(IReadOnlySet<string>? sharedCosmetics = null,
        string? profile = null, IReadOnlySet<string>? hostOnly = null)
    {
        var loaded = ModManager.GetLoadedMods().ToArray();
        var settings = SaveManager.Instance.SettingsSave.ModSettings;
        var required = loaded.Where(mod => mod.manifest is { id: not null } manifest &&
            (manifest.affectsGameplay || sharedCosmetics == null || sharedCosmetics.Contains(manifest.id)) &&
            hostOnly?.Contains(manifest.id) != true).ToList(); // a dependency of a shared MOD still comes back below
        Extension.AddProviders(required, loaded);
        for (int i = 0; i < required.Count; i++)
        {
            var mod = required[i];
            foreach (var dependency in mod.manifest?.dependencies ?? [])
            {
                // Plugins depend on DPS, which every participant has and which is never sent.
                if (dependency.id.Equals(PlanRules.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (SubscriptionSyncIds.Contains(dependency.id))
                    throw new InvalidDataException(T("snapshot.error.depExcluded", mod.manifest?.id, dependency.id));
                var match = loaded.FirstOrDefault(candidate => candidate.manifest?.id == dependency.id) ??
                    throw new InvalidDataException(T("snapshot.error.depNotLoaded", mod.manifest?.id, dependency.id));
                if (!required.Contains(match))
                    required.Add(match);
            }
        }
        var duplicate = required.Where(mod => mod.manifest?.id != null)
            .GroupBy(mod => mod.manifest!.id!, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate != null)
            throw new InvalidDataException(T("snapshot.error.duplicate", duplicate.Key));
        var selected = required
            .Where(m => m.manifest?.id is string id && id != PlanRules.Name && !SubscriptionSyncIds.Contains(id))
            .DistinctBy(m => m.manifest!.id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var sources = ModManager.Mods.Where(m => m.manifest?.id != null).ToArray();
        var roots = selected.Select(Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var included = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < roots.Length; index++)
        {
            string root = roots[index];
            var members = selected.Where(m => string.Equals(Root(m), root, StringComparison.OrdinalIgnoreCase)).ToArray();
            var all = FindLocalManifests(root, string.Equals(root, Mods, StringComparison.OrdinalIgnoreCase));
            var ids = members.Select(m => m.manifest!.id!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var manifests = all.Where(p => ids.Contains(p.Value) &&
                members.Any(m => string.Equals(m.manifest!.id, p.Value, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetFullPath(m.path), Path.GetDirectoryName(p.Key), StringComparison.OrdinalIgnoreCase)))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            if (manifests.Count != ids.Count)
                throw new InvalidDataException(T("snapshot.error.manifest", string.Join(", ", ids)));

            foreach (var mod in members)
            {
                string id = mod.manifest!.id!;
                if ((mod.manifest.hasDll && !File.Exists(Path.Combine(mod.path, id + ".dll"))) ||
                    (mod.manifest.hasPck && !File.Exists(Path.Combine(mod.path, id + ".pck"))))
                    throw new InvalidDataException(T("snapshot.error.files", id));
                int configured = settings?.ModList.FindIndex(item => item.Id == id && item.Source == mod.modSource) ?? -1;
                int actual = Array.IndexOf(loaded, mod);
                bool enabled = settings?.IsModDisabled(mod) != true;
                if (actual >= 0 && !enabled)
                    throw new InvalidDataException(T("snapshot.error.state", id));
                included.Add(id, new Entry(id, mod.manifest.version ?? "", enabled, mod.manifest.name,
                    mod.modSource.ToString(), mod.manifest.affectsGameplay, configured, actual,
                    mod.manifest.dependencies?.Where(d => !d.id.Equals(PlanRules.Name, StringComparison.OrdinalIgnoreCase))
                        .Select(d => new Dependency(d.id, d.minVersion)).ToArray(),
                    mod.manifest.minGameVersion, mod.workshopId, $"mod{index:D4}", AssemblyInventory(mod)));
            }

            IEnumerable<string> files = string.Equals(root, Mods, StringComparison.OrdinalIgnoreCase)
                ? Directory.EnumerateFiles(root).Where(p => ids.Contains(Path.GetFileNameWithoutExtension(p)) || manifests.ContainsKey(p))
                : SafeFiles.Files(root);
            // What the plugins know a shared MOD needs, such as files its own descriptions point to. They are asked
            // about the files of shared MODs only, and may not reach outside those.
            string? Owner(string path) => all.Keys.Where(manifest => PlanRules.Inside(Path.GetDirectoryName(manifest)!, path))
                .OrderByDescending(manifest => Path.GetDirectoryName(manifest)!.Length).FirstOrDefault();
            bool Shared(string path) => Owner(path) is { } owner && manifests.ContainsKey(owner);
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Extension.PackageFiles(root, files.Where(Shared).ToArray()))
            {
                string asset = Path.GetFullPath(path);
                SafeFiles.CheckPath(root, asset);
                if (!Shared(asset) || !File.Exists(asset))
                    throw new InvalidDataException(T("snapshot.error.asset", Path.GetFileName(asset)));
                added.Add(asset);
            }
            var rejected = all.Where(p => !manifests.ContainsKey(p.Key)).ToArray();
            // The loose MODs folder holds other MODs' files side by side, so only folder installs carry data files.
            bool ownFolder = !string.Equals(root, Mods, StringComparison.OrdinalIgnoreCase);
            foreach (var file in files.Where(file => IsSharedFile(file, manifests) || added.Contains(Path.GetFullPath(file)) ||
                ownFolder && PlanRules.IsModData(root, file, all, manifests)))
            {
                if (rejected.Any(p => p.Key == file ||
                    (Path.GetDirectoryName(p.Key) == Path.GetDirectoryName(file) &&
                     p.Value.Equals(Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase))))
                    continue;
                SafeFiles.CheckPath(root, file);
                packages.Add($"mod{index:D4}/{Path.GetRelativePath(root, file).Replace('\\', '/')}", file);
            }
        }

        var ordered = ModManager.Mods.Where(m => selected.Contains(m)).Select(m => included[m.manifest!.id!]).ToArray();
        var needed = ordered.SelectMany(mod => mod.Dependencies ?? []).Select(dependency => dependency.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var optional = ordered.Select(mod => mod with { Optional = IsStandaloneMedia(mod) }).ToArray();
        var (features, extensions) = Extension.CaptureExtensions(ordered);
        // Plugin data may name any of the MODs, so none of them can then be declined.
        if (extensions.Count > 0)
            optional = optional.Select(mod => mod with { Optional = false }).ToArray();
        return (new Plan(Build(), optional, Profile: profile, Gameplay: [],
            SteamBranch: SteamBranch(), Revision: PlanRules.Revision, Features: features, Extensions: extensions), packages);

        bool IsStandaloneMedia(Entry mod)
        {
            if (mod.AffectsGameplay || !mod.Enabled || needed.Contains(mod.Id) ||
                mod.Dependencies is { Length: > 0 } || mod.Assemblies is { Length: > 0 } ||
                ordered.Count(other => other.Folder == mod.Folder) != 1)
                return false;
            var payloads = packages.Where(pair => pair.Key.StartsWith(mod.Folder + "/", StringComparison.Ordinal)).ToArray();
            if (payloads.Any(pair => pair.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) return false;
            var media = payloads.Where(pair => pair.Key.EndsWith(".pck", StringComparison.OrdinalIgnoreCase)).ToArray();
            return media.Length > 0 && media.All(pair =>
                PckFileExtractor.TryReadIndex(pair.Value) is { Count: > 0 } entries &&
                entries.Keys.All(path => Path.GetExtension(path).ToLowerInvariant() is
                    ".png" or ".jpg" or ".webp" or ".ctex" or ".import" or ".ogg" or ".wav" or ".mp3" or ".md5"));
        }
    }

    private static bool IsSharedFile(string file, Dictionary<string, string> manifests)
    {
        if (manifests.ContainsKey(file))
            return true;
        string extension = Path.GetExtension(file);
        if (extension.Equals(".pck", StringComparison.OrdinalIgnoreCase))
            return manifests.Any(pair => Path.GetDirectoryName(pair.Key) == Path.GetDirectoryName(file) &&
                pair.Value.Equals(Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase));
        if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
            !manifests.Any(pair => PlanRules.Inside(Path.GetDirectoryName(pair.Key)!, file)))
            return false;
        return ModFiles.IsManagedLibrary(file);
    }

    private static LoadedAssembly[] AssemblyInventory(Mod mod)
    {
        return mod.assemblies.Select(assembly =>
        {
            string? path = assembly.IsDynamic ? null : assembly.Location;
            string? sha = string.IsNullOrEmpty(path) || !File.Exists(path) ? null : SafeFiles.Hash(path);
            return new LoadedAssembly(assembly.GetName().Name ?? "", sha);
        }).OrderBy(assembly => assembly.Name, StringComparer.Ordinal).ThenBy(assembly => assembly.Sha256, StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<string, string> FindLocalManifests(string root, bool looseOnly)
    {
        if (!looseOnly)
            return ModFiles.FindManifests(root);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(root, "*.json"))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject json && json["id"] is JsonValue value &&
                    value.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id))
                    result.Add(path, id);
            }
            catch (System.Text.Json.JsonException) { }
        }
        return result;
    }

    private static string Root(Mod mod)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.path));
        if (PlanRules.Inside(Mods, path))
        {
            var name = Path.GetRelativePath(Mods, path).Split(Path.DirectorySeparatorChar)[0];
            if (name == PlanRules.InstalledFolder && path != Path.Combine(Mods, name))
                return Path.Combine(Mods, name, Path.GetRelativePath(Path.Combine(Mods, name), path)
                    .Split(Path.DirectorySeparatorChar)[0]);
            return Path.Combine(Mods, name);
        }
        if (mod.workshopId is ulong item)
        {
            for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
                if (dir.Name == item.ToString() && dir.Parent?.Name == "2868840")
                    return dir.FullName;
        }
        return path;
    }
}
