using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>Judging "revoked" and making a change happen under one lock, so no change can slip past a revocation.</summary>
internal sealed class ApplyScope(IPluginFiles? files = null) : IApplyScope, IDisposable
{
    public IPluginFiles Files => files ?? throw new InvalidOperationException("This operation cannot use files.");
    private readonly object gate = new();
    private readonly CancellationTokenSource cancel = new();
    private bool revoked;

    public CancellationToken Token => cancel.Token;

    public void Commit(Action change)
    {
        lock (gate)
        {
            if (revoked) throw new OperationRevokedException();
            change();
        }
    }

    internal void Revoke()
    {
        lock (gate)
        {
            if (revoked) return;
            revoked = true;
        }
        cancel.Cancel();
    }

    public void Dispose()
    {
        Revoke();
        cancel.Dispose();
    }
}

internal enum RunOutcome
{
    Completed,
    /// <summary>Failed, timed out or cancelled, and known to have ended: it may be rolled back.</summary>
    Ended,
    /// <summary>Still running after the grace time: do not roll back or start anything else; ask for a restart.</summary>
    Stuck,
}

internal static class PluginRunner
{
    /// <summary>Runs one operation of a plugin. It starts on the caller's thread (the game's main thread).</summary>
    internal static async Task<(RunOutcome Outcome, Exception? Error)> Run(Func<IApplyScope, ValueTask> work,
        TimeSpan limit, TimeSpan grace, CancellationToken stop)
    {
        var scope = new ApplyScope();
        Task running;
        try { running = work(scope).AsTask(); }
        catch (Exception error) { running = Task.FromException(error); }

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var expired = Task.Delay(limit, timer.Token);
        if (await Task.WhenAny(running, expired) == running && !stop.IsCancellationRequested)
        {
            timer.Cancel();
            scope.Dispose();
            return running.IsCompletedSuccessfully ? (RunOutcome.Completed, null)
                : (RunOutcome.Ended, running.Exception?.GetBaseException() ?? new OperationCanceledException());
        }

        scope.Revoke();
        Exception why = stop.IsCancellationRequested ? new OperationCanceledException(stop) : new TimeoutException();
        if (await Task.WhenAny(running, Task.Delay(grace, CancellationToken.None)) != running)
        {
            // The scope stays revoked; it is not disposed while the work may still look at its token.
            _ = running.ContinueWith(late => { _ = late.Exception; scope.Dispose(); }, TaskScheduler.Default);
            return (RunOutcome.Stuck, why);
        }
        _ = running.Exception;
        scope.Dispose();
        return (RunOutcome.Ended, why);
    }
}
