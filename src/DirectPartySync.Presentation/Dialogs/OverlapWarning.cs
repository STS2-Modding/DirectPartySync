using Godot;

namespace DirectPartySync.Presentation;

internal static class OverlapWarning
{
    private static bool shown;
    private static readonly (string Id, string Feature)[] Rules =
    [
        ("STS2ModManager", "overlap.feature.sync"),
        ("LoadOrderManager", "overlap.feature.order"),
        ("STS2-LoadOrderManager", "overlap.feature.order")
    ];

    internal static void ShowIfNeeded(Control menu)
    {
        if (shown) return;
        var known = Rules.ToDictionary(rule => rule.Id, rule => rule.Feature, StringComparer.OrdinalIgnoreCase);
        // LoadedWithCode: a code-less dependency stub manages nothing.
        var overlaps = PartyContext.Mods.LoadedWithCode().Where(mod => known.ContainsKey(mod.Id)).ToArray();
        if (overlaps.Length == 0) return;
        shown = true;
        menu.GetTree().CreateTimer(1.4).Timeout += () => Ask(menu, overlaps, known);
    }

    private static async void Ask(Control menu, LoadedMod[] overlaps, Dictionary<string, string> known)
    {
        if (!GodotObject.IsInstanceValid(menu) || !menu.IsInsideTree()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        void Cancel() => timeout.Cancel();
        menu.TreeExiting += Cancel;
        try
        {
            var catalog = PartyContext.Mods.Catalog();
            var ids = overlaps.Select(mod => mod.Id).ToHashSet(StringComparer.Ordinal);
            var dependents = catalog.Where(mod => mod.Enabled && !ids.Contains(mod.Id))
                .SelectMany(mod => mod.Dependencies.Where(ids.Contains).Select(dep => $"{mod.Name} → {dep}"))
                .Distinct().ToArray();
            string rows = string.Join("\n", overlaps.Select(mod =>
                $"{mod.Name?.Replace("[", "").Replace("]", "")}  —  {T(known[mod.Id])}"));
            bool party = PartyContext.Files.CanRestore;
            string body = T("overlap.body.intro", rows) + "\n\n" + T("overlap.body.kept") +
                (dependents.Length > 0 ? "\n" + T("overlap.body.dependents") + "\n" + string.Join("\n", dependents) : "") +
                "\n" + T("overlap.body.skins") +
                (party ? "\n" + T("overlap.body.party") : "");
            if (!await GameDialog.Confirm(T("overlap.title"), body, T("overlap.confirm"), timeout.Token,
                    allowConfirmation: !party && dependents.Length == 0)) return;
            var disable = overlaps.Select(mod => (mod.Id, mod.Source)).ToHashSet();
            var draft = PartyContext.Mods.Catalog().Select(mod => new ModChoice(mod.Id, mod.Source,
                mod.Enabled && !disable.Contains((mod.Id, mod.Source)))).ToArray();
            PartyContext.Mods.SaveChoices(draft);
            PartyContext.Game.Restart();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            GD.PushWarning($"[DPS Manager] {error}");
            try
            {
                await GameDialog.Confirm(T("overlap.failed"), DescribeBase(error), T("common.ok"),
                    timeout.Token, allowConfirmation: false);
            }
            catch (Exception failure) { GD.PushWarning($"[DPS Manager] {failure}"); }
        }
        finally { if (GodotObject.IsInstanceValid(menu)) menu.TreeExiting -= Cancel; }
    }
}
