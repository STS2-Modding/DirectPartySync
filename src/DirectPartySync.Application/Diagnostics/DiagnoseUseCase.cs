namespace DirectPartySync.Application;

// What can be told about the installed MODs without changing anything, and a load order suggestion.
internal static class DiagnoseUseCase
{
    internal sealed record Report(string Text, ModChoice[]? Proposed);

    internal static async Task<Report> Run(IGameMods game)
    {
        var catalog = game.Catalog();
        var draft = catalog.Select(mod => new ModChoice(mod.Id, mod.Source, mod.Enabled)).ToList();
        var installed = catalog.GroupBy(item => (item.Id, item.Source)).Select(group => group.First()).ToArray();
        var shared = installed.GroupBy(mod => Path.GetFullPath(mod.Path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        shared.Add(game.ModsFolder);
        var scans = await Task.Run(() => installed.ToDictionary(mod => (mod.Id, mod.Source), mod =>
        {
            bool loose = shared.Contains(Path.GetFullPath(mod.Path));
            var files = loose ? Directory.EnumerateFiles(mod.Path).Where(file =>
                Path.GetFileNameWithoutExtension(file).Equals(mod.Id, StringComparison.OrdinalIgnoreCase)) : game.Files(mod.Path);
            return game.Inspect(mod.Path, files);
        }));
        var inspected = catalog
            .Where(mod => draft.Any(choice => choice.Id == mod.Id && choice.Source == mod.Source && choice.Enabled))
            .GroupBy(mod => mod.Id, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(mod => mod.LoadedOrder >= 0).First())
            .Where(mod => scans.ContainsKey((mod.Id, mod.Source)))
            .ToDictionary(mod => mod.Id, mod => scans[(mod.Id, mod.Source)], StringComparer.Ordinal);

        var lines = new List<string> { T("diag.section.dependencies") };
        var nodes = draft.Where(choice => choice.Enabled)
            .Select(choice => catalog.First(mod => mod.Id == choice.Id && mod.Source == choice.Source))
            .GroupBy(mod => mod.Id, StringComparer.Ordinal).Select(group => group.First())
            .Select(mod => new SortNode(mod.Id, mod.Dependencies, [])).ToArray();
        var problems = DependencyResolver.Problems(nodes, catalog.Select(mod => mod.Id).ToArray());
        lines.AddRange(problems.Length == 0 ? [T("diag.dependencies.none")] : problems.Select(problem => Of(problem)));

        lines.AddRange(["", T("diag.section.duplicates")]);
        var duplicates = draft.Where(row => row.Enabled).GroupBy(row => row.Id, StringComparer.Ordinal)
            .Where(group => group.Select(row => row.Source).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(row => row.Source).Distinct())}").ToArray();
        lines.AddRange(duplicates.Length == 0 ? [T("diag.duplicates.none")] : duplicates);

        var libraries = catalog.Where(mod => mod.LoadedOrder >= 0 && game.IsLibrary(mod)).Select(mod => mod.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var proposal = LoadOrderManager.Propose(catalog, draft.ToArray(), inspected, libraries.Contains);
        var before = draft.Where(row => row.Enabled).Select(row => row.Id).Distinct().ToArray();
        var changed = proposal.Order.Select((id, index) => (id, index, old: Array.IndexOf(before, id)))
            .Where(item => item.old != item.index).Select(item => $"{item.id}: {item.old + 1} → {item.index + 1}").ToArray();
        lines.AddRange(["", T("diag.section.proposal")]);
        lines.AddRange(proposal.HasCycle ? [T("diag.proposal.cycle")] :
            changed.Length == 0 ? [T("diag.proposal.same")] :
            proposal.Warnings.Concat(PckOrderEffects.Describe(inspected, before, proposal.Order)).Select(line => Of(line)).Concat(changed));

        lines.AddRange(["", T("diag.section.conflicts")]);
        lines.AddRange(ConflictDetector.Find(inspected).Take(350).Select(line => Of(line)).DefaultIfEmpty(T("diag.conflicts.none")));
        lines.AddRange(["", T("diag.section.registry")]);
        lines.AddRange(game.RegistryReview().Select(id => T("diag.registry.review", id)).DefaultIfEmpty(T("diag.registry.none")));
        lines.AddRange(["", T("diag.section.loaded")]);
        lines.AddRange(catalog.Where(mod => mod.LoadedOrder >= 0).OrderBy(mod => mod.LoadedOrder)
            .Select(mod => $"{mod.LoadedOrder + 1:D2}  {mod.Id} [{mod.Source}]"));

        var order = proposal.HasCycle || changed.Length == 0 ? null
            : DependencyResolver.ReorderEnabled(draft, row => row.Enabled, row => row.Id, proposal.Order).ToArray();
        return new Report(string.Join("\n", lines), order);
    }

    internal static void Apply(IGameMods game, ModChoice[] order) => game.SaveChoices(order);
}
