using System.Text.Json.Nodes;
using Godot;

namespace DirectPartySync.Presentation;

/// <summary>The host's settings of other MODs around a lobby: the gate at the join, the checks while in the lobby,
/// the giving back when it ends, and the host's question when a confirmation does not come.</summary>
internal static class SettingsFlow
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static DateTime lastCheck;
    /// <summary>Whether a lobby is joined now; replaced only by tests that have no Steam.</summary>
    internal static Func<bool> InLobby = () => PartyContext.Lobby.InLobby;
    private static bool asking;

    /// <summary>The join gate: puts the settings in effect within the limit. Empty means the guest may report ready;
    /// otherwise the reasons the join must not go on. What was applied is given back when it did not work out.</summary>
    internal static Task<IReadOnlyList<string>> Gate(Plan plan, CancellationToken stop) => !PartyContext.Files.HasSettings(plan)
        ? Task.FromResult<IReadOnlyList<string>>([])
        : Run(token => PartyContext.Files.PrepareSettings(plan, token), () => PartyContext.Files.CheckSettings(plan), stop);

    private static async Task<IReadOnlyList<string>> Run(Func<CancellationToken, SettingsCheck> prepare, Func<SettingsCheck> check, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Limit);
        SettingsCheck result;
        try
        {
            var work = Task.Run(() => prepare(limit.Token));
            result = await work.WaitAsync(Limit + TimeSpan.FromSeconds(5), stop);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            limit.Cancel();
            await Task.Run(PartyContext.Files.RestoreSettings);
            return stop.IsCancellationRequested ? [T("settingsflow.cancelled")] : [T("settingsflow.timeout")];
        }
        // What is applied must also read back as the host sent it: the apply result alone is not taken for it.
        var read = result.Ok ? check() : result;
        if (!read.Ok)
        {
            await Task.Run(PartyContext.Files.RestoreSettings);
            return read.Blocking;
        }
        foreach (string note in read.Notes) GD.Print($"[DPS Settings] {note}");
        PartyContext.Settings.Begin(check, () => prepare(CancellationToken.None));
        lastCheck = DateTime.UtcNow;
        return [];
    }

    /// <summary>Every half second.</summary>
    internal static void Tick()
    {
        RecordRun();
        var session = PartyContext.Settings;
        if (!session.Active) return;
        var step = session.Tick(InLobby(), () =>
        {
            if (DateTime.UtcNow - lastCheck < TimeSpan.FromSeconds(3)) return true;
            lastCheck = DateTime.UtcNow;
            return session.Check().Ok;
        });
        switch (step)
        {
            case SessionStep.Reapply:
                var again = session.Reapply();
                if (!again.Ok) GD.PushWarning("[DPS Settings] 設定が変わったため、もう一度適用しました: " + string.Join(" / ", again.Blocking));
                break;
            case SessionStep.Leave:
                GD.PushWarning("[DPS Settings] ホストの必須設定を保てないため、ロビーから退出します。");
                PartyContext.Lobby.LeaveLobby();
                PartyContext.Files.RestoreSettings();
                session.End();
                break;
            case SessionStep.Restore:
                PartyContext.Files.RestoreSettings();
                GD.Print("[DPS Settings] ロビーを離れたため、元の設定へ戻しました。");
                break;
        }
    }

    // ---- host: a run and its settings

    private static DateTime? started;
    private static JsonObject? startedWith;

    /// <summary>The run is about to begin (every guest confirmed): what it starts with is noted until the save shows up.</summary>
    internal static void RunStarting()
    {
        if (started != null) return;
        try { startedWith = PartyContext.Files.CurrentSettings(); }
        catch (Exception error) { GD.PushWarning($"[DPS Settings] {error.Message}"); }
        started = startedWith == null ? null : DateTime.UtcNow.AddSeconds(-2);
    }

    private static void RecordRun()
    {
        if (started is not { } since || startedWith == null) return;
        if (DateTime.UtcNow - since > TimeSpan.FromMinutes(10)) { started = null; startedWith = null; return; }
        if (PartyContext.Files.RunSavedSince(since) is not { } id) return;
        try { PartyContext.Files.RecordSettings(id, startedWith); GD.Print($"[DPS Settings] ラン {id} の開始時の設定を記録しました。"); }
        catch (Exception error) { GD.PushWarning($"[DPS Settings] 記録できません: {error.Message}"); }
        started = null;
        startedWith = null;
    }

    /// <summary>Hosting a saved run. With a record of what it started with, those values are put back for this session; without
    /// one the host sees their current values and what they do, and nothing is hosted unless they confirm.</summary>
    internal static async Task<bool> ResumeSave()
    {
        try
        {
            var now = PartyContext.Files.CurrentSettings();
            if (now == null) return true;
            string? id = PartyContext.Files.LatestRunId();
            if (id != null && PartyContext.Files.RecordedSettings(id) is { } recorded)
            {
                var refused = await Run(token => PartyContext.Files.PrepareSettingsData(recorded, token),
                    () => PartyContext.Files.CheckSettingsData(recorded), CancellationToken.None);
                if (refused.Count == 0) return true;
                return await GameDialog.Confirm(T("settingsflow.cannotRevert.title"),
                    T("settingsflow.cannotRevert.intro") + "\n" + string.Join("\n", refused.Take(6).Select(line => T("list.bullet", line))) +
                    "\n\n" + T("settingsflow.cannotRevert.warn"), T("settingsflow.cannotRevert.confirm"), CancellationToken.None);
            }
            return await GameDialog.Confirm(T("settingsflow.norecord.title"),
                T("settingsflow.norecord.body") + "\n\n" +
                string.Join("\n", PartyContext.Files.DescribeCurrentSettings().Take(12).Select(line => T("list.bullet", line))) +
                "\n\n" + T("settingsflow.norecord.cancel"), T("settingsflow.norecord.confirm"), CancellationToken.None);
        }
        catch (Exception error)
        {
            GD.PushWarning($"[DPS Settings] {error}");
            return false;
        }
    }

    /// <summary>The host: some confirmation did not come in time. Wait again, or do not start.</summary>
    internal static async void StartOverdue(string[] waiting)
    {
        if (asking) return;
        asking = true;
        try
        {
            bool wait = await GameDialog.Confirm(T("settingsflow.overdue.title"),
                T("settingsflow.overdue.intro") + "\n\n" + string.Join("\n", waiting.Select(line => T("list.bullet", line))) +
                "\n\n" + T("settingsflow.overdue.choose") + "\n" + T("settingsflow.overdue.note"),
                T("settingsflow.overdue.wait"), CancellationToken.None);
            PartyContext.Lobby.AnswerOverdue(wait);
        }
        catch (Exception error) { GD.PushWarning($"[DPS Settings] {error}"); PartyContext.Lobby.AnswerOverdue(false); }
        finally { asking = false; }
    }
}
