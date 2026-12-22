using Godot;

namespace DirectPartySync.Presentation;

// The way back into the lobby after the restart that applied the host's MODs. It runs once per
// request: the attempt is counted before it starts, so a crash cannot repeat it without end.
internal sealed partial class SyncPanel
{
    internal Control Resume { get; } = new() { Name = "DpsResume", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };
    internal const int ResumeAttempts = 3;
    private static readonly string[] ResumeSteps =
        ["resume.step.loading", "resume.step.connecting", "resume.step.verifying", "resume.step.joining", "resume.step.done"];
    private readonly Label[] resumeSteps = new Label[5];
    private Label resumeReason = null!;
    private Button resumeRetry = null!, resumeStop = null!, resumeRestore = null!;
    private CancellationTokenSource? resumeRun;
    private bool resuming;
    private string resumeFailure = "";

    private void BuildResumeScreen()
    {
        var page = Page(Resume, T("resume.title"));
        var box = new VBoxContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
            Alignment = BoxContainer.AlignmentMode.Center, CustomMinimumSize = new Vector2(720, 0)
        };
        box.AddThemeConstantOverride("separation", 14);
        // Its own opaque card: the menu behind stays readable enough to disturb the text.
        var card = new PanelContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
            CustomMinimumSize = new Vector2(1040, 0)
        };
        card.AddThemeStyleboxOverride("panel", GameTheme.Surface(Side with { A = 1 }));
        card.AddChild(box);
        page.AddChild(card);
        for (int i = 0; i < resumeSteps.Length; i++) box.AddChild(resumeSteps[i] = Text(T(ResumeSteps[i]), 28, Off));
        resumeReason = Text("", 20, Bad);
        box.AddChild(resumeReason);
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        footer.AddThemeConstantOverride("separation", 16);
        page.AddChild(footer);
        resumeStop = new Button { Text = T("common.stop"), CustomMinimumSize = new Vector2(220, 60) };
        resumeRestore = new Button { Text = T("resume.restore"), CustomMinimumSize = new Vector2(320, 60) };
        resumeRetry = new Button { Text = T("common.retry"), CustomMinimumSize = new Vector2(260, 64) };
        GameTheme.Cancel(resumeStop);
        GameTheme.Plain(resumeRestore, Quiet);
        GameTheme.Confirm(resumeRetry);
        foreach (var button in new[] { resumeStop, resumeRestore, resumeRetry })
        {
            button.AddThemeFontSizeOverride("font_size", 24);
            footer.AddChild(button);
        }
        resumeStop.Pressed += () =>
        {
            resumeRun?.Cancel();
            operation?.Cancel();
            PartyContext.Trust.StopResuming();
            Resume.Hide();
        };
        resumeRetry.Pressed += () => RunResume();
        resumeRestore.Pressed += () =>
        {
            try
            {
                PartyContext.Trust.StopResuming();
                PartyContext.Files.RestoreOriginal();
                PartyContext.Game.Restart();
            }
            catch (Exception error) { resumeReason.Text = DescribeBase(error); }
        };
    }

    // Called once the main menu is up. A normal start has no pending request and does nothing.
    internal void ResumeAfterRestart()
    {
        if (!PartyContext.Lobby.Ready || PartyContext.Trust.Resume is not { Pending: true } ticket || ticket.Self != PartyContext.Lobby.Self)
            return;
        if (ticket.Attempts >= 1)
        {
            // An earlier automatic attempt never finished (it failed or the game closed): ask, do not loop.
            Resume.Show();
            Failed(T("resume.error.previous"), ticket.Attempts);
            return;
        }
        RunResume();
    }

    private void Stage(int step)
    {
        for (int i = 0; i < resumeSteps.Length; i++)
        {
            resumeSteps[i].Text = (i < step ? "✓ " : i == step ? "▶ " : "　 ") + T(ResumeSteps[i]);
            resumeSteps[i].AddThemeColorOverride("font_color", i < step ? Good : i == step ? Colors.White : Off);
        }
    }

    private void Failed(string reason, int attempts)
    {
        resumeReason.Text = reason;
        resumeRetry.Visible = attempts < ResumeAttempts;
        resumeRestore.Visible = PartyContext.Files.CanRestore;
        resumeStop.Text = T("common.stop");
    }

    private async void RunResume()
    {
        if (resuming || busy || PartyContext.Trust.Resume is not { } ticket) return;
        resuming = true;
        using var run = resumeRun = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        run.CancelAfter(TimeSpan.FromMinutes(2));
        resumeReason.Text = "";
        resumeRetry.Visible = resumeRestore.Visible = false;
        resumeStop.Text = T("common.stop");
        resumeFailure = "";
        Resume.Show();
        Stage(0);
        int attempts = ticket.Attempts + 1;
        try
        {
            PartyContext.Trust.CountAttempt();
            GD.Print($"[DPS Steam] rejoining after restart, attempt {attempts}");
            await Task.Delay(1500, run.Token); // let the menu and the other MODs settle
            Stage(1);
            PartyContext.Lobby.RequestData(ticket.Lobby);
            ulong owner = 0;
            for (int i = 0; i < 40 && owner == 0; i++)
            {
                await Task.Delay(250, run.Token);
                if (PartyContext.Lobby.Advertises(ticket.Lobby))
                    owner = ticket.Host;
            }
            if (owner == 0)
                throw new IOException(T("resume.error.notFound"));
            if (PartyContext.Lobby.Full(ticket.Lobby))
                throw new IOException(T("resume.error.full"));
            bool joined = ResumeRequested != null && await ResumeRequested(ticket.Lobby);
            run.Token.ThrowIfCancellationRequested();
            if (!joined) throw new IOException(resumeFailure.Length > 0 ? resumeFailure : T("resume.error.failed"));
            PartyContext.Trust.StopResuming();
            Stage(4);
            GD.Print("[DPS Steam] rejoined the lobby after restart");
            await Task.Delay(800);
            Resume.Hide();
        }
        catch (OperationCanceledException) { Failed(T("resume.error.timeout"), attempts); }
        catch (Exception error)
        {
            GD.PushWarning($"[DPS Steam] {error}");
            Failed(DescribeBase(error), attempts);
        }
        finally
        {
            resuming = false;
            resumeRun = null;
        }
    }
}
