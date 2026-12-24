namespace DirectPartySync.Application;

internal static class JoinWait
{
    /// <summary>True once the sync is over; false when the join was stopped first and the sync is still running.</summary>
    internal static async Task<bool> EndsBefore(Task sync, CancellationToken stop)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stop.Register(() => stopped.TrySetResult());
        await Task.WhenAny(sync, stopped.Task);
        return sync.IsCompleted;
    }
}
