namespace DirectPartySync.Application;

internal enum SessionStep { None, Reapply, Restore, Leave }

/// <summary>What the guest does with the host's settings from the join until the lobby is gone. Pure: the clock, the
/// lobby and the check come in, so the rules can be tested without a game.</summary>
internal sealed class SettingsSession(Func<DateTime> now, TimeSpan grace)
{
    private DateTime began;
    private bool entered;
    private int drift;

    private Func<SettingsCheck>? check, reapply;
    internal bool Active => check != null;

    /// <summary>The settings are in effect now; the lobby is still to be entered. <paramref name="check"/> reads
    /// whether they still are; <paramref name="reapply"/> puts them in effect again.</summary>
    internal void Begin(Func<SettingsCheck> check, Func<SettingsCheck> reapply)
    {
        this.check = check;
        this.reapply = reapply;
        began = now();
        entered = false;
        drift = 0;
    }

    internal void End() => check = reapply = null;

    internal SettingsCheck Check() => check?.Invoke() ?? new SettingsCheck([], [], 0);
    internal SettingsCheck Reapply() => reapply?.Invoke() ?? new SettingsCheck([], [], 0);

    /// <summary>Called often. <paramref name="healthy"/> is only asked for in the lobby.</summary>
    internal SessionStep Tick(bool inLobby, Func<bool> healthy)
    {
        if (!Active) return SessionStep.None;
        if (!entered)
        {
            if (inLobby) { entered = true; return SessionStep.None; }
            // A join that never arrived (refused, failed, the game was told to wait) gives the values back.
            if (now() - began < grace) return SessionStep.None;
            End();
            return SessionStep.Restore;
        }
        if (!inLobby)
        {
            End();
            return SessionStep.Restore;
        }
        if (healthy()) { drift = 0; return SessionStep.None; }
        // One try to put it right; a second miss in a row means this player is not playing by the host's rules.
        return ++drift == 1 ? SessionStep.Reapply : SessionStep.Leave;
    }
}

internal enum StartVerdict { Open, Waiting, Overdue }

/// <summary>The host's wait for the guests' confirmations before a run starts. After the limit it says so once, and the
/// host chooses: wait again (<see cref="Extend"/>) or not start (<see cref="Reset"/>).</summary>
internal sealed class StartGate(Func<DateTime> now, TimeSpan limit)
{
    private DateTime? since;
    private bool asked;

    internal bool Pending => since != null;

    internal StartVerdict Check(bool everyoneReady)
    {
        if (everyoneReady) { Reset(); return StartVerdict.Open; }
        since ??= now();
        if (asked || now() - since < limit) return StartVerdict.Waiting;
        asked = true;
        return StartVerdict.Overdue;
    }

    internal void Extend() { since = now(); asked = false; }
    internal void Reset() { since = null; asked = false; }
}
