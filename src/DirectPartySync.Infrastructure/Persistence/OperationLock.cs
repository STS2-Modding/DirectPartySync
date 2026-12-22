namespace DirectPartySync.Infrastructure;

internal sealed partial class Journal
{
    /// <summary>Held while anything is applied or restored, by the game and by the restore tool.</summary>
    public static FileStream Lock(string work)
    {
        Directory.CreateDirectory(work);
        try { return new FileStream(Path.Combine(work, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException(T("lock.error.busy"), error); }
    }
}
