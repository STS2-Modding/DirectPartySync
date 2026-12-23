using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;

namespace DirectPartySync.Infrastructure;

internal sealed class GameModRepository(Func<ModRegistry> registry) : IGameMods
{
    public ManagedMod[] Catalog()
    {
        var configured = SaveManager.Instance.SettingsSave.ModSettings;
        var current = ModManager.GetLoadedMods().ToArray();
        static bool Parsed(Mod mod) => !string.IsNullOrWhiteSpace(mod.manifest?.id);
        var seen = ModManager.Mods.Where(Parsed).Select(mod => new ManagedMod(mod.manifest!.id!,
            mod.manifest.name ?? mod.manifest.id!, mod.modSource.ToString(), mod.manifest.version ?? "",
            configured?.IsModDisabled(mod) != true, mod.manifest.affectsGameplay, Array.IndexOf(current, mod), mod.path,
            mod.manifest.dependencies?.Select(dep => dep.id).ToArray() ?? [])).ToArray();
        var lookup = seen.GroupBy(item => (item.Id, item.Source)).ToDictionary(group => group.Key,
            group => group.OrderByDescending(item => item.LoadedOrder >= 0).First());
        var ordered = configured?.ModList.Select(entry => (entry.Id, entry.Source.ToString())) ?? [];
        return ordered.Concat(seen.Select(item => (item.Id, item.Source))).Distinct()
            .Where(lookup.ContainsKey).Select(key => lookup[key]).ToArray();
    }

    public void SaveChoices(ModChoice[] values)
    {
        if (GameFiles.CanRestore)
            throw new InvalidOperationException(T("game.error.pinned"));
        var manager = SaveManager.Instance;
        var settings = manager.SettingsSave.ModSettings ?? throw new InvalidOperationException(T("game.error.noModSettings"));
        var previous = settings.ModList;
        var next = new List<SettingsSaveMod>();
        var catalog = Catalog().ToDictionary(item => (item.Id, item.Source));
        foreach (var choice in values)
        {
            if (!Enum.TryParse(choice.Source, out ModSource source) || !catalog.TryGetValue((choice.Id, choice.Source), out var found))
                continue;
            if (choice.Enabled && choice.Pin != null && choice.Pin != found.Version)
                throw new InvalidOperationException(T("game.error.pinMismatch", choice.Id, choice.Pin, found.Version));
            next.Add(new SettingsSaveMod { Id = choice.Id, Source = source, IsEnabled = choice.Enabled });
        }
        var keys = next.Select(item => (item.Id, item.Source)).ToHashSet();
        next.AddRange(previous.Where(item => !keys.Contains((item.Id, item.Source))));
        // Only refuse what this change would break; problems that already exist must not block it.
        var nodes = catalog.Values.Select(mod => new SortNode(mod.Id, mod.Dependencies, [])).ToArray();
        string[] Broken(IEnumerable<SettingsSaveMod> list) => DependencyResolver.BlockedDisables(nodes,
            list.Where(item => item.IsEnabled).Select(item => item.Id),
            list.Where(item => !item.IsEnabled).Select(item => item.Id));
        var current = catalog.Values.Select(mod => new SettingsSaveMod
            { Id = mod.Id, Source = Enum.Parse<ModSource>(mod.Source), IsEnabled = mod.Enabled });
        var broken = Broken(next).Except(Broken(current)).ToArray();
        if (broken.Length > 0)
            throw new InvalidOperationException(T("game.error.stillNeeded", string.Join(", ", broken)));
        BackupManager.Save(new ManagerProfile(previous.Select(item => new ModChoice(item.Id, item.Source.ToString(), item.IsEnabled)).ToArray()));
        try
        {
            settings.ModList = next;
            GameFiles.SaveSettings(manager);
        }
        catch
        {
            settings.ModList = previous;
            throw;
        }
    }

    public string ModsFolder => GameFiles.Mods;

    public InstalledMod[] Installed() => GameFiles.Installed().Select(mod => new InstalledMod(mod.manifest!.id!,
        mod.manifest.name, mod.manifest.version, mod.manifest.description, mod.state == ModLoadState.Loaded,
        mod.manifest.affectsGameplay)).ToArray();

    public bool IsLoaded(string id) => ModManager.GetLoadedMods().Any(mod => mod.manifest?.id == id);

    public LoadedMod[] LoadedWithCode() => ModManager.GetLoadedMods()
        .Where(mod => mod.manifest?.id != null && mod.assemblies.Count > 0) // a code-less dependency stub manages nothing
        .Select(mod => new LoadedMod(mod.manifest!.id!, mod.manifest.name ?? mod.manifest.id!, mod.modSource.ToString())).ToArray();

    public IEnumerable<string> Files(string path) => ModCatalog.Files(path);
    public Inspection Inspect(string root, IEnumerable<string> files) => ModCatalog.Inspect(root, files);

    /// <summary>Whether several of these MODs came from the one Workshop item.</summary>
    private static bool HoldsSeveral(string? item, IEnumerable<ManagedMod> all) => item != null &&
        all.Where(mod => WorkshopFolder.IdOf(mod.Path) == item).Select(mod => mod.Id).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();

    public IEnumerable<string> RegistryReview()
    {
        var all = Catalog().Where(mod => mod.LoadedOrder >= 0).ToArray();
        var listed = registry();
        return all.Where(mod => listed.Match(mod.Id, mod.Version, WorkshopFolder.IdOf(mod.Path),
            HoldsSeveral(WorkshopFolder.IdOf(mod.Path), all)).NeedsReview).Select(mod => mod.Id).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public bool IsLibrary(ManagedMod mod) => ShareSelection.IsLibrary(mod.Id, mod.Version, registry(), WorkshopFolder.IdOf(mod.Path),
        WorkshopFolder.IdOf(mod.Path) is { } item && HoldsSeveral(item, Catalog())) || GameFiles.Extension.Category(
        new Contracts.ModFacts(mod.Id, mod.Path, mod.Gameplay, ModCatalog.Files(mod.Path).ToArray())) == ShareCategory.Library;

    public async Task<ScannedMod[]> ScanShareCandidates()
    {
        var loaded = Catalog().Where(mod => mod.LoadedOrder >= 0 && mod.Id != PlanRules.Name && !GameFiles.Extension.IsPlugin(mod.Id))
            .DistinctBy(mod => mod.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var required = GameFiles.RequiredGameplay();
        // Game data added by a MOD is part of the ID check on joining, so such a MOD cannot be kept back.
        var models = MegaCrit.Sts2.Core.Models.ModelDb.All.Select(model => model.GetType().Assembly).ToHashSet();
        var adding = ModManager.GetLoadedMods().Where(mod => mod.assemblies.Any(models.Contains))
            .Select(mod => mod.manifest!.id!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var descriptions = GameFiles.Installed().DistinctBy(mod => mod.manifest!.id!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(mod => mod.manifest!.id!, mod => mod.manifest!.description?.ReplaceLineEndings(" ") ?? "",
                StringComparer.OrdinalIgnoreCase);
        var needed = loaded.SelectMany(mod => mod.Dependencies).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = registry();
        var inItem = loaded.Select(mod => (Item: WorkshopFolder.IdOf(mod.Path), mod.Id)).Where(mod => mod.Item != null).Distinct()
            .GroupBy(mod => mod.Item!).ToDictionary(group => group.Key, group => group.Count());
        return await Task.Run(() => loaded.Select(mod =>
        {
            var paths = ModCatalog.Files(mod.Path);
            if (mod.Path.Equals(GameFiles.Mods, StringComparison.OrdinalIgnoreCase) ||
                loaded.Count(other => other.Path.Equals(mod.Path, StringComparison.OrdinalIgnoreCase)) > 1)
                paths = paths.Where(path => Path.GetDirectoryName(path) == mod.Path &&
                    Path.GetFileNameWithoutExtension(path).Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
            var files = paths.ToArray();
            var scan = ModCatalog.Inspect(mod.Path, files);
            var given = GameFiles.Extension.Category(new Contracts.ModFacts(mod.Id, mod.Path, mod.Gameplay, files));
            string? workshop = WorkshopFolder.IdOf(mod.Path);
            bool several = workshop != null && inItem.GetValueOrDefault(workshop) > 1;
            var (category, guessed) = ShareSelection.Describe(mod.Id, mod.Gameplay, scan, needed.Contains(mod.Id), given, listed, mod.Version, workshop, several);
            return new ScannedMod(new ShareCandidate(mod.Id, category,
                    mod.Dependencies, required.Contains(mod.Id), adding.Contains(mod.Id),
                    ShareSelection.RegistryPreset(mod.Id, mod.Version, mod.Gameplay, given, listed, workshop, guessed, several)),
                $"{mod.Name} {mod.Version}", files.Where(PlanRules.IsAsset).Sum(path => new FileInfo(path).Length),
                descriptions.GetValueOrDefault(mod.Id, ""),
                mod.Source == "SteamWorkshop" ? "Workshop" : T("share.source.local"));
        }).ToArray());
    }

    public void HideFromGuests(Plan plan, IReadOnlySet<string> keptToHost)
    {
        var sent = plan.Mods.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var withheld = ModManager.GetLoadedMods().Where(mod => mod.manifest is { id: not null, affectsGameplay: true } manifest &&
            keptToHost.Contains(manifest.id) && !sent.Contains(manifest.id)).Select(mod => mod.manifest!).ToArray();
        HostOnly.Hidden.Clear();
        HostOnly.Hidden.UnionWith(withheld.Select(manifest => manifest.id + "-" + manifest.version));
    }

    public void HideNothing() => HostOnly.Hidden.Clear();

    public IEnumerable<string> DescribeCompatibility() => GameFiles.Extension.Describe();
    public IEnumerable<string> ReviewExtensions(Plan plan) => GameFiles.Extension.Review(plan);
}
