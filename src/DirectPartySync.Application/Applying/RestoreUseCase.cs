namespace DirectPartySync.Application;

// Each party sync keeps its own backup. Undo all of them to reach the environment from
// before the first one; a failure or a crash on the way can be continued later.
internal static class RestoreUseCase
{
    internal static int RestoreOriginal(Func<string?> activeBackup, Action restoreLatest)
    {
        int steps = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (activeBackup() is { } name)
        {
            if (!seen.Add(name))
                throw new InvalidDataException(T("backup.error.cycle"));
            restoreLatest();
            steps++;
        }
        return steps;
    }
}
