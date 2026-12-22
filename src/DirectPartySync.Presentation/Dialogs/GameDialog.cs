using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

namespace DirectPartySync.Presentation;

internal static class GameDialog
{
    // This mod's own layer sits above the game's modal popups, so it steps aside while one is open.
    private static CanvasLayer? cover;
    internal static void Cover(CanvasLayer layer) => cover = layer;

    /// <summary>Asks what to do with files changed since the sync, if any, then restores. False: cancelled.</summary>
    internal static async Task<bool> Restore(CancellationToken stop)
    {
        var changed = PartyContext.Files.RestoreConflicts();
        var resolution = Resolution.Keep;
        if (changed.Length > 0)
        {
            var replace = new CheckBox { Text = T("restore.replace") };
            string list = string.Join("\n", changed.Take(5).Select(Path.GetFileName)) +
                (changed.Length > 5 ? "\n" + T("common.andMore", changed.Length - 5) : "");
            if (!await Confirm(T("restore.changed.title"), list + "\n\n" + T("restore.changed.body"), T("restore.confirm"), stop, replace)) return false;
            if (replace.ButtonPressed) resolution = Resolution.Replace;
        }
        PartyContext.Files.RestoreOriginal(resolution);
        return true;
    }

    internal static async Task<bool> Confirm(string title, string body, string confirm, CancellationToken stop,
        Control? extra = null, bool allowConfirmation = true, string? cancel = null)
    {
        cancel ??= T("common.cancel");
        var container = NModalContainer.Instance ?? throw new InvalidOperationException(T("dialog.error.unavailable"));
        while (container.OpenModal != null)
            await Task.Delay(125, stop);
        stop.ThrowIfCancellationRequested();
        var popup = NGenericPopup.Create() ?? throw new InvalidOperationException(T("dialog.error.create"));
        container.Add(popup);
        if (!popup.IsNodeReady())
            await container.ToSignal(container.GetTree(), SceneTree.SignalName.ProcessFrame);
        stop.ThrowIfCancellationRequested();
        var vertical = popup.GetNode<NVerticalPopup>("VerticalPopup");
        vertical.SetText(title, body + (extra == null ? "" : "\n\n\n"));
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tables = (Dictionary<string, LocTable>)AccessTools.Field(typeof(LocManager), "_tables").GetValue(LocManager.Instance)!;
        const string table = "direct_party_sync_dialog";
        if (!tables.TryGetValue(table, out var entries))
        {
            entries = new LocTable(table, new Dictionary<string, string>());
            tables.Add(table, entries);
        }
        entries.MergeWith(new Dictionary<string, string> { ["CONFIRM"] = confirm, ["CANCEL"] = cancel });
        if (allowConfirmation)
            vertical.InitYesButton(new LocString(table, "CONFIRM"), _ => completion.TrySetResult(true));
        else vertical.YesButton.Hide();
        vertical.InitNoButton(new LocString(table, "CANCEL"), _ => completion.TrySetResult(false));
        if (extra != null)
        {
            var description = vertical.GetNode<Control>("Description");
            description.AddChild(extra);
            extra.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
            extra.OffsetTop = -46;
            extra.OffsetBottom = 0;
        }
        popup.TreeExiting += () => completion.TrySetResult(false);
        var hidden = cover != null && GodotObject.IsInstanceValid(cover) && cover.Visible ? cover : null;
        if (hidden != null) hidden.Visible = false;
        try { return await completion.Task.WaitAsync(stop); }
        finally
        {
            if (hidden != null && GodotObject.IsInstanceValid(hidden)) hidden.Visible = true;
            if (GodotObject.IsInstanceValid(popup) && container.OpenModal == popup)
                container.Clear();
        }
    }
}
