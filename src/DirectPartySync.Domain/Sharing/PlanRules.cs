using System.Text.Json;
using System.Text.Json.Nodes;

namespace DirectPartySync.Domain;

// Names, limits and checks of a plan and its files. No game, Godot or Steam here.
internal static class PlanRules
{
    internal const string Name = "DirectPartySync";
    internal const string InstalledFolder = "DirectPartySync_Party";
    internal const int MaxFiles = 25000;
    internal const int Revision = 3, MaxFeatures = 64, MaxExtensionText = 256 * 1024;
    /// <summary>The key of the core's own extension data (settings of other MODs). It belongs to no plugin.</summary>
    internal const string SettingsExtension = "dps.settings";
    internal const string Metadata = "plan.json";
    internal const long Limit = 2L * 1024 * 1024 * 1024;

    // Files a MOD reads at runtime, besides its DLL, PCK and manifest. Nothing that Windows runs by itself,
    // and no logs or backups.
    private static readonly string[] DataExtensions = [".json", ".jsonc", ".manifest", ".rpak", ".txt", ".lang", ".loc", ".cfg",
        ".preset", ".props", ".xml", ".md", ".html", ".css", ".js", ".svg", ".png", ".jpg", ".jpeg", ".webp", ".ttf", ".otf",
        ".ogg", ".mp3", ".wav"];
    private static readonly string[] AssetExtensions = [".dll", ".pck", .. DataExtensions];

    // A data file belongs to the MOD in the nearest folder above it that has a manifest. It is shared only when
    // every MOD there is shared; above all manifests, only when nothing in this folder tree is left out.
    internal static bool IsModData(string root, string file, IReadOnlyDictionary<string, string> all,
        IReadOnlyDictionary<string, string> shared)
    {
        if (!DataExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) || all.ContainsKey(file))
            return false;
        for (string? folder = Path.GetDirectoryName(file); folder != null && (Inside(root, folder) ||
            string.Equals(Path.GetFullPath(folder), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase));
            folder = Path.GetDirectoryName(folder))
        {
            var here = all.Keys.Where(manifest => string.Equals(Path.GetDirectoryName(manifest), folder,
                StringComparison.OrdinalIgnoreCase)).ToArray();
            if (here.Length > 0)
                return here.All(shared.ContainsKey);
        }
        return all.Keys.All(shared.ContainsKey);
    }

    /// <summary>A settings file that may be kept for undoing: &lt;MOD ID&gt;/&lt;name&gt;.json under the user data
    /// folder. With <paramref name="mods"/> the MOD has to be one of them.</summary>
    internal static string PreservedName(string path, IReadOnlyCollection<string>? mods)
    {
        string[] parts = (path ?? "").Split('/');
        if (parts.Length != 2 || !parts[1].EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            parts.Any(part => part.Length is 0 or > 160 || part.StartsWith('.') || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(c => char.IsControl(c) || "<>:\"\\|?*".Contains(c)) || IsDevice(part.Split('.')[0])) ||
            mods != null && !mods.Contains(parts[0], StringComparer.Ordinal))
            throw Coded.Data(new Msg("plan.error.preserveName", path));
        return path!;
    }

    // Skin tools load a cosmetic MOD's DLL only where that skin is selected. For such a MOD, an assembly loaded
    // on one side only is fine when it is exactly a file that was shared. Gameplay MODs must match as loaded.
    internal static bool SameAssemblies(Entry mod, LoadedAssembly[] loaded, Payload[] files, string? root = null)
    {
        var expected = mod.Assemblies ?? [];
        if (expected.SequenceEqual(loaded)) return true;
        if (mod.AffectsGameplay) return false;
        var shared = files.Where(file => file.Path.StartsWith(mod.Folder + "/", StringComparison.Ordinal) &&
                file.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return expected.Except(loaded).Concat(loaded.Except(expected))
            .All(assembly => assembly.Sha256 != null ? shared.Contains(assembly.Sha256) : Rebuilt(mod, assembly, files, root));
    }

    // A skin tool may add a skin's DLL only while that skin is chosen, and load a copy it has adapted in
    // memory, which has no file to compare. For a skin, that stands for the DLL of the same name that was
    // sent; the file itself is checked with all the others. The name inside a DLL can differ from its file's.
    internal static bool Rebuilt(Entry mod, LoadedAssembly assembly, Payload[] files, string? root = null) =>
        !mod.AffectsGameplay && assembly.Sha256 == null && files.Any(file =>
            file.Path.StartsWith(mod.Folder + "/", StringComparison.Ordinal) &&
            file.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(Path.GetFileNameWithoutExtension(file.Path), assembly.Name, StringComparison.OrdinalIgnoreCase) ||
             root != null && string.Equals(NameInside(Path.Combine(root, file.Path)), assembly.Name, StringComparison.Ordinal)));

    // Reads the file's metadata only; nothing is loaded.
    private static string? NameInside(string path)
    {
        try { return System.Reflection.AssemblyName.GetAssemblyName(path).Name; }
        catch (Exception error) when (error is IOException or BadImageFormatException) { return null; }
    }

    internal static bool Inside(string root, string path) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static bool IsAsset(string file) =>
        AssetExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    internal static Plan ReadPlan(Stream json, string? gameBuild)
    {
        var plan = JsonSerializer.Deserialize<Plan>(json) ?? throw Coded.Data(new Msg("plan.error.unreadable"));
        if (gameBuild != null && plan.GameBuild != gameBuild)
            throw Coded.Data(new Msg("plan.error.build", plan.GameBuild, gameBuild));
        if (plan.Mods == null || plan.Mods.Length > MaxFiles || plan.Mods.Any(m => m == null ||
            string.IsNullOrWhiteSpace(m.Id) || m.Id.Equals(Name, StringComparison.OrdinalIgnoreCase)) ||
            plan.Mods.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Mods.Length)
            throw Coded.Data(new Msg("plan.error.mods"));
        if (plan.Files == null || plan.Files.Length >= MaxFiles || plan.Files.Any(file => file == null ||
            file.Path == null || file.Size is < 0 or > Limit || file.Sha256 == null ||
            file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit)) ||
            plan.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Files.Length ||
            plan.Files.Sum(file => file.Size) > Limit)
            throw Coded.Data(new Msg("plan.error.files"));
        foreach (var file in plan.Files)
            CheckName(file.Path);
        if (plan.Gameplay != null && (plan.Gameplay.Count > plan.Mods.Length ||
            plan.Gameplay.Any(pair => pair.Value == null || !plan.Mods.Any(mod => mod.Id == pair.Key && mod.AffectsGameplay))))
            throw Coded.Data(new Msg("plan.error.gameplayTargets"));
        plan = Upgrade(plan);
        var features = plan.Features ?? [];
        if (features.Length > MaxFeatures || features.Any(feature => feature == null || string.IsNullOrWhiteSpace(feature.Plugin) ||
            feature.Feature == null || feature.Reason == null || !plan.Mods.Any(mod => mod.Id == feature.Mod)))
            throw Coded.Data(new Msg("plan.error.features"));
        var shared = plan.Mods.Select(mod => mod.Id).ToArray();
        foreach (var extension in plan.Extensions?.Values ?? Enumerable.Empty<PlanExtension>())
        {
            if (extension?.Preserve is not { } kept) continue;
            if (kept.Length > 16) throw Coded.Data(new Msg("plan.error.extension"));
            foreach (string path in kept) PreservedName(path, shared);
        }
        // Data of a plan made here carries the ID of an announced plugin; a plan of revision 2 has data without features.
        if (plan.Extensions is { } extensions && (extensions.Count > MaxFeatures ||
            extensions.Any(pair => pair.Value?.Data == null || pair.Value.Data.ToJsonString().Length > MaxExtensionText ||
                plan.Revision >= Revision && pair.Key != SettingsExtension && !features.Any(feature => feature.Plugin == pair.Key))))
            throw Coded.Data(new Msg("plan.error.extension"));
        return plan;
    }

    // The CVC state of a plan is the CVC plugin's data.
    private static Plan Upgrade(Plan plan) => plan.Compatibility is not { } cvc ? plan : plan with
    {
        Compatibility = null,
        Extensions = new() { ["dps.cvc"] = new PlanExtension(1, new JsonObject
        {
            ["provider"] = cvc.Provider, ["version"] = cvc.Version,
            ["overrides"] = JsonSerializer.SerializeToNode(cvc.Overrides),
            ["observed"] = JsonSerializer.SerializeToNode(cvc.Observed),
        }) },
    };

    internal static void CheckName(string name)
    {
        string[] parts = name.Split('/');
        if (parts.Length < 2 || !IsAsset(name) || parts.Any(p => p.Length is 0 or > 160 ||
            p.EndsWith('.') || p.EndsWith(' ') || p.Any(c => char.IsControl(c) || "<>:\"\\|?*".Contains(c)) ||
            IsDevice(p.Split('.')[0])))
            throw Coded.Data(new Msg("plan.error.fileName", name));
    }

    private static bool IsDevice(string name)
    {
        string upper = name.TrimEnd().ToUpperInvariant();
        return upper is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT")) &&
             "0123456789¹²³".Contains(upper[3]));
    }

    internal static HashSet<string> OptionalFolders(Plan plan)
    {
        var needed = plan.Mods.SelectMany(mod => mod.Dependencies ?? []).Select(dep => dep.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return plan.Mods.Where(mod => mod.Optional && !mod.AffectsGameplay && !needed.Contains(mod.Id) &&
            plan.Gameplay?.ContainsKey(mod.Id) != true && !string.IsNullOrWhiteSpace(mod.Folder))
            .Select(mod => mod.Folder!).Where(folder => plan.Mods.Count(mod => mod.Folder == folder) == 1).ToHashSet(StringComparer.Ordinal);
    }
}
