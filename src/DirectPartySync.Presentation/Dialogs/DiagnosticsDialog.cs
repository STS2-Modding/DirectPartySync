using Godot;

namespace DirectPartySync.Presentation;

// The windows behind the diagnostics and trusted host buttons.
internal static class Tools
{
    private static SceneTree Tree => (SceneTree)Engine.GetMainLoop();

    internal static void Hosts() => TrustedHostsDialog.Open(Tree.Root);

    private static bool running;

    internal static async void Diagnose()
    {
        if (running) return;
        running = true;
        try
        {
            var report = await DiagnoseUseCase.Run(PartyContext.Mods);
            var dialog = new ConfirmationDialog
            {
                Title = T("diag.title"), MinSize = new Vector2I(1100, 720), Theme = GameTheme.Get(),
                OkButtonText = T("diag.apply"), CancelButtonText = T("common.close")
            };
            var text = new TextEdit { Editable = false, Text = report.Text };
            dialog.AddChild(text);
            foreach (var (button, color) in new[] { (dialog.GetOkButton(), "#1f6f7d"), (dialog.GetCancelButton(), "#24343d") })
            {
                button.CustomMinimumSize = new Vector2(280, 52);
                GameTheme.Plain(button, new Color(color));
            }
            dialog.GetOkButton().Visible = report.Proposed != null;
            dialog.Confirmed += () =>
            {
                try
                {
                    DiagnoseUseCase.Apply(PartyContext.Mods, report.Proposed!);
                    PartyContext.Game.Restart();
                }
                catch (Exception error) { Fail(error); }
            };
            dialog.VisibilityChanged += () => { if (!dialog.Visible) dialog.QueueFree(); };
            Tree.Root.AddChild(dialog);
            dialog.PopupCentered();
        }
        catch (Exception error) { Fail(error); }
        finally { running = false; }
    }

    private static void Fail(Exception error)
    {
        GD.PushWarning($"[DirectPartySync] {error}");
        var dialog = new AcceptDialog
        {
            Title = "Direct Party Sync", DialogText = DescribeBase(error), Theme = GameTheme.Get()
        };
        Tree.Root.AddChild(dialog);
        dialog.PopupCentered();
    }
}
