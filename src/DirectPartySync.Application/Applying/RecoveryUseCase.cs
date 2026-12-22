namespace DirectPartySync.Application;

internal static class RecoveryUseCase
{
    /// <summary>Undoes every interrupted sync. Returns how many there were and what was left as the user has it.</summary>
    internal static (int Undone, string[] Kept) Recover<T>(IEnumerable<T> interrupted, Func<T, string[]> restore)
    {
        int undone = 0;
        var kept = new List<string>();
        foreach (var journal in interrupted)
        {
            kept.AddRange(restore(journal));
            undone++;
        }
        return (undone, kept.ToArray());
    }
}
